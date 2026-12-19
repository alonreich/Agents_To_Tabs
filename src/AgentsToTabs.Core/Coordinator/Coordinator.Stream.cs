using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

public sealed record PendingAsk(string RequestId, string Tool, string InputJson, string Question, string? SessionRulesJson = null);

public sealed partial class Coordinator
{
    private void AttachStructured(Run run, ITerminal worker)
    {
        if (worker is not IStructuredSession s) return;
        s.ControlRequest += (id, req) => OnControlRequest(run, s, id, req);
        s.Message += msg => OnStreamMessage(run, msg);
    }

    internal static string AskQuestion(string tool, JsonElement input)
    {
        if (tool == "AskUserQuestion" && input.ValueKind == JsonValueKind.Object && input.TryGetProperty("questions", out var qs)
            && qs.ValueKind == JsonValueKind.Array && qs.GetArrayLength() > 0 && Str(qs[0], "question") is { } q)
            return q;
        string? detail = input.ValueKind == JsonValueKind.Object
            ? Str(input, "command") ?? Str(input, "file_path") ?? Str(input, "notebook_path") ?? Str(input, "url") ?? Str(input, "pattern") ?? Str(input, "path")
            : null;
        return detail is null ? $"Allow {tool}?" : $"Allow {tool}: {Trim(Redact(detail), 120)}?";
    }

    private void OnControlRequest(Run run, IStructuredSession s, string requestId, JsonElement req)
    {
        if (run.Provider.NormalizeRequest(requestId, req) is not ApprovalRequested ask)
        {
            s.Respond(requestId, null, "Agents To Tabs does not support this request.");
            return;
        }
        var tool = ask.Tool;
        var input = ask.Input;
        string? deny = null;
        lock (_gate)
        {
            if (!Missions.TryGetValue(run.MissionId, out var m) || !Projects.TryGetValue(run.ProjectId, out var project)) deny = "This session no longer exists.";
            else if (run.StopRequested) deny = "The owner stopped this session.";
            else if (project.OwnerGeneration != run.OwnerGeneration || project.OwnerAccountId != run.AccountId) deny = "Project ownership changed. This session may not write anymore.";
            else
            {
                var question = AskQuestion(tool, input);
                run.PendingAsk = new PendingAsk(requestId, tool, input.ValueKind == JsonValueKind.Undefined ? "{}" : input.GetRawText(), question, SessionRules(req));
                run.PendingQuestion = question;
                SetRunState(run, RunState.AwaitingInput);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "info", Actionable = true, GroupKey = "input-" + m.Id,
                    Headline = $"{m.DisplayName()} needs your input", Sentence = Trim(question, 140), ActionLabel = "Go to tab", Action = "open:" + m.Id,
                }, toast: m.AccountId == ActiveAccountId);
                LogEvent("ask", run.AccountId, run.MissionId, run.RunId, new { tool, requestId });
            }
        }
        if (deny is not null) s.Respond(requestId, new JsonObject { ["behavior"] = "deny", ["message"] = deny });
        Changed();
    }

    internal static string? SessionRules(JsonElement req)
    {
        if (req.ValueKind != JsonValueKind.Object || !req.TryGetProperty("permission_suggestions", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var kept = new JsonArray();
        foreach (var sgg in list.EnumerateArray())
        {
            if (sgg.ValueKind != JsonValueKind.Object || JsonNode.Parse(sgg.GetRawText()) is not JsonObject o) continue;
            var type = Str(sgg, "type");
            if (type == "addRules" && Str(sgg, "behavior") == "allow" && o["rules"] is JsonArray { Count: > 0 }) { }
            else if (type == "addDirectories" && o["directories"] is JsonArray { Count: > 0 }) { }
            else continue;
            o["destination"] = "session";
            kept.Add(o);
        }
        return kept.Count > 0 ? kept.ToJsonString() : null;
    }

    public OpResult AnswerAsk(string missionId, string viewId, long leaseGen, string opId, string requestId, bool allow, JsonElement answers, string? message, bool rememberForSession = false)
    {
        Run? run;
        JsonObject response;
        lock (_gate)
        {
            if (rememberForSession && Missions.TryGetValue(missionId, out var asked) && CapabilityProblem(asked, c => c.SessionScopedAllow, "Allow for this session") is { } noSession)
                return OpResult.Fail(noSession);
            run = RunFor(missionId);
            if (run is null) return OpResult.Fail($"{ProviderCatalog.Info(Missions.GetValueOrDefault(missionId)?.Provider ?? ProviderId.ClaudeCode).AgentName} is not running.");
            if (run.Worker is not IStructuredSession) return OpResult.Fail("This session cannot be answered here.");
            if (run.PendingAsk is not { } ask || ask.RequestId != requestId) return OpResult.Fail("This question was already answered or withdrawn.");
            var gen = Projects[run.ProjectId].OwnerGeneration;
            var err = run.Lease.Validate(new MutationContext(run.RunId, run.AccountId, gen, viewId, leaseGen, opId), gen);
            if (err is not null) return OpResult.Fail(err);
            if (allow && rememberForSession && ask.SessionRulesJson is null) return OpResult.Fail("Claude Code did not offer a rule for this session. Use Allow instead.");
            if (allow)
            {
                var updated = JsonNode.Parse(ask.InputJson) as JsonObject ?? new JsonObject();
                if (answers.ValueKind == JsonValueKind.Object) updated["answers"] = JsonNode.Parse(answers.GetRawText());
                response = new JsonObject { ["behavior"] = "allow", ["updatedInput"] = updated };
                if (rememberForSession) response["updatedPermissions"] = JsonNode.Parse(ask.SessionRulesJson!);
            }
            else response = new JsonObject { ["behavior"] = "deny", ["message"] = string.IsNullOrWhiteSpace(message) ? "The user declined this action." : Trim(message.Trim(), 2000) };
            run.PendingAsk = null;
            run.PendingQuestion = null;
            SetRunState(run, RunState.Busy);
            foreach (var n in Notices.Values.Where(n => n.GroupKey == "input-" + missionId && !n.Resolved)) { n.Resolved = true; SaveNotice(n); }
            LogEvent("ask-answered", run.AccountId, run.MissionId, run.RunId, new { requestId, allow, session = allow && rememberForSession });
        }
        var sent = ((IStructuredSession)run.Worker!).Respond(requestId, response);
        Changed();
        return sent ? OpResult.Success() : OpResult.Fail("Claude Code has ended, so the answer could not be delivered.");
    }

    private void OnStreamMessage(Run run, JsonElement msg)
    {
        var events = run.Provider.Normalize(msg);
        var type = Str(msg, "type");
        var changed = type is "control_cancel_request" or "rate_limit_event" or "result" || type == "system" && Str(msg, "subtype") == "init";
        var turnEnded = false;
        lock (_gate)
        {
            foreach (var ev in events)
            {
                switch (ev)
                {
                    case ApprovalCancelled cancel:
                        if (run.PendingAsk?.RequestId == cancel.RequestId)
                        {
                            run.PendingAsk = null;
                            run.PendingQuestion = null;
                            if (run.State == RunState.AwaitingInput) SetRunState(run, RunState.Busy);
                        }
                        break;
                    case SessionInitialized init:
                        run.StatusObserved = true;
                        run.Model = init.Model;
                        break;
                    case UsageObserved usage:
                        if (run.Provider.Id == ProviderId.Codex) { if (CodexUsage(run.AccountId, usage.Info, Now, "stream") is { } codexUsage) RecordUsage(codexUsage); }
                        else RecordRateLimit(run, usage.Info);
                        break;
                    case TurnEnded end:
                        turnEnded = true;
                        OnStreamResult(run, end);
                        break;
                }
            }
        }
        if (turnEnded && run.Worker is IStructuredSession s) { _ = RefreshContextAsync(run, s); _ = RefreshUsageAsync(run, s); _ = Task.Run(() => SyncTitleFromClaude(run.MissionId)); }
        if (changed) Changed();
    }

    internal async Task RefreshContextAsync(Run run, IStructuredSession s)
    {
        var usage = await s.RequestAsync("get_context_usage", null, TimeSpan.FromSeconds(15));
        if (usage is not { ValueKind: JsonValueKind.Object } u || Num(u, "percentage") is not { } pct) return;
        lock (_gate) RunContext[run.MissionId] = (Math.Clamp(pct, 0, 100), RunContext.GetValueOrDefault(run.MissionId).Cost);
        Changed();
    }

    private readonly Dictionary<string, DateTimeOffset> _usageAsked = new();

    internal async Task RefreshUsageAsync(Run run, IStructuredSession s)
    {
        lock (_gate)
        {
            if (_usageAsked.TryGetValue(run.AccountId, out var at) && Now - at < TimeSpan.FromSeconds(45)) return;
            _usageAsked[run.AccountId] = Now;
        }
        var r = await s.RequestAsync("get_usage", null, TimeSpan.FromSeconds(20));
        if (r is not { ValueKind: JsonValueKind.Object } u) return;
        var obs = UsageFromReply(run.AccountId, u, Now);
        if (obs is null) return;
        lock (_gate) RecordUsage(obs);
        Changed();
    }

    internal static UsageObservation? UsageFromReply(string accountId, JsonElement reply, DateTimeOffset now)
    {
        if (reply.TryGetProperty("rate_limits", out var limits)) reply = limits;
        var five = FindWindow(reply, "five_hour", 0) ?? FindWindow(reply, "fiveHour", 0);
        var week = FindWindow(reply, "seven_day", 0) ?? FindWindow(reply, "sevenDay", 0);
        if (five is null && week is null) return null;
        var obs = new UsageObservation { AccountId = accountId, ObservedAt = now, Source = "get_usage" };
        if (five is { } f) { obs.FiveHourPct = WindowPct(f); obs.FiveHourReset = WindowReset(f); }
        if (week is { } w) { obs.WeeklyPct = WindowPct(w); obs.WeeklyReset = WindowReset(w); }
        return obs.FiveHourPct is null && obs.WeeklyPct is null ? null : obs;
    }

    private static JsonElement? FindWindow(JsonElement e, string name, int depth)
    {
        if (depth > 5) return null;
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty(name, out var hit) && hit.ValueKind == JsonValueKind.Object) return hit;
            foreach (var p in e.EnumerateObject()) if (FindWindow(p.Value, name, depth + 1) is { } x) return x;
        }
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var i in e.EnumerateArray()) if (FindWindow(i, name, depth + 1) is { } x) return x;
        return null;
    }

    private static double? WindowPct(JsonElement w)
    {
        foreach (var k in new[] { "used_percentage", "percent_precise", "percent", "usedPercentage" })
            if (Num(w, k) is { } p) return Math.Clamp(p, 0, 100);
        if (Num(w, "utilization_precise") is { } precise) return Math.Clamp(precise, 0, 100);
        if (Num(w, "utilization") is { } u) return Math.Clamp(u < 1.0 && !w.TryGetProperty("resets_at", out _) ? u * 100 : u, 0, 100);
        return null;
    }

    private static DateTimeOffset? WindowReset(JsonElement w)
    {
        foreach (var k in new[] { "resets_at", "resetsAt" })
        {
            if (!w.TryGetProperty(k, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Number) { var n = v.GetDouble(); return n > 1e12 ? DateTimeOffset.FromUnixTimeMilliseconds((long)n) : DateTimeOffset.FromUnixTimeSeconds((long)n); }
            if (v.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d)) return d;
        }
        return null;
    }

    internal void SyncTitleFromClaude(string missionId)
    {
        string? path;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !Accounts.TryGetValue(m.AccountId, out var acc)) return;
            path = TranscriptFor(m, acc);
        }
        if (path is null || AgentsToTabs.Core.Claude.ExternalSessions.CustomTitle(path) is not { } title) return;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || m.ClaudeTitle == title) return;
            var firstSight = m.ClaudeTitle is null;
            m.ClaudeTitle = title;
            if (m.Title != title && !(firstSight && m.TitleManual))
            {
                m.Title = title.Length > 80 ? title[..80] : title;
                m.TitleManual = true;
            }
            SaveMission(m);
        }
        Changed();
    }

    public async Task<OpResult> SetModel(string missionId, string? model)
    {
        IStructuredSession? live = null;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            if (CapabilityProblem(m, c => c.ModelList, "Choosing a model") is { } noModel) return OpResult.Fail(noModel);
            model = string.IsNullOrWhiteSpace(model) || model == "default" ? null : model.Trim();
            if (model is not null && (model.Length > 100 || !System.Text.RegularExpressions.Regex.IsMatch(model, @"^[A-Za-z0-9._\[\]:-]+$"))) return OpResult.Fail("That is not a model name.");
            m.Model = model;
            SaveMission(m);
            if (RunFor(missionId) is { Worker: IStructuredSession s } run) { live = s; run.Model = model ?? run.Model; }
            LogEvent("model", m.AccountId, m.Id, null, new { model });
        }
        Changed();
        if (live is null) return OpResult.Success(message: "Used from the next start of this session.");
        var r = await live.RequestAsync("set_model", new System.Text.Json.Nodes.JsonObject { ["model"] = model }, TimeSpan.FromSeconds(15));
        return r is null ? OpResult.Fail("Claude Code did not accept the model. It is used from the next start.") : OpResult.Success(message: model is null ? "Using the default model." : $"Using {model}.");
    }

    private void RecordRateLimit(Run run, JsonElement info)
    {
        var kind = Str(info, "rateLimitType");
        var pct = Num(info, "utilization") is { } u ? (u <= 1.0 ? u * 100 : u) : (double?)null;
        var reset = Epoch(info, "resetsAt");
        var obs = new UsageObservation { AccountId = run.AccountId, ObservedAt = Now, Source = "stream", ProviderRefused = Str(info, "status") == "rejected" };
        if (kind == "five_hour") { obs.FiveHourPct = pct; obs.FiveHourReset = reset; }
        else if (kind == "seven_day") { obs.WeeklyPct = pct; obs.WeeklyReset = reset; }
        else if (!obs.ProviderRefused) return;
        RecordUsage(obs);
    }

    private void OnStreamResult(Run run, TurnEnded end)
    {
        run.ResultsSeen++;
        if (end.CostUsd is { } cost) RecordCostLocked(run, cost, Now);
        if (run.ResultsSeen <= run.TurnEndsSeen) return;
        var m = Missions.GetValueOrDefault(run.MissionId);
        if (m is not null && run.OutstandingOpId is { } op && Queue.TryGetValue(op, out var q) && q.State == QueueState.DispatchAttempted && q.RunId == run.RunId)
        {
            QueueMachine.Transition(q, QueueState.Submitted, Actor.Evidence);
            QueueMachine.Transition(q, QueueState.Processing, Actor.Evidence);
            SaveQueue(q);
            if (!m.Started) { m.Started = true; SaveMission(m); }
        }
        var interrupted = run.StopRequested || run.StopUnconfirmed || end.Outcome == TurnOutcome.Interrupted;
        var outcome = interrupted ? "Interrupted" : end.Error is not null || end.Outcome == TurnOutcome.Failed ? "Failed" : "Finished";
        var payload = JsonSerializer.SerializeToElement(new { error = end.Error });
        OnTurnEnd(run, payload, outcome);
    }
}

public sealed partial class Coordinator
{
    public const int HistoryBytes = 3 * 1024 * 1024;

    public List<string> ConversationHistory(string missionId)
    {
        string? path;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !Accounts.TryGetValue(m.AccountId, out var acc)) return [];
            path = TranscriptFor(m, acc);
        }
        return path is null ? [] : ReadHistory(path, HistoryBytes);
    }

    internal string TranscriptPathForTests(string missionId)
    {
        lock (_gate)
        {
            var m = Missions[missionId];
            return Path.Combine(Accounts[m.AccountId].ConfigDir!, "projects", "test-project", m.ConversationId + ".jsonl");
        }
    }

    private static string? TranscriptFor(Mission m, Account acc)
    {
        if (m.Provider == ProviderId.Codex) return null;
        if (m.ExternalTranscript is { } ext && File.Exists(ext)) return ext;
        var root = Path.Combine(acc.ConfigDir ?? AgentsToTabs.Core.Claude.ExternalSessions.DefaultConfigDir(), "projects");
        if (!Directory.Exists(root) || string.IsNullOrWhiteSpace(m.ConversationId) || m.ConversationId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        try
        {
            return new DirectoryInfo(root).EnumerateDirectories().Select(d => Path.Combine(d.FullName, m.ConversationId + ".jsonl")).FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    internal static List<string> ReadHistory(string path, int maxBytes)
    {
        var lines = new List<string>();
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > maxBytes) fs.Seek(-maxBytes, SeekOrigin.End);
            using var reader = new StreamReader(fs, System.Text.Encoding.UTF8);
            if (fs.Position > 0) reader.ReadLine();
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    var type = Str(r, "type");
                    if (type is not ("user" or "assistant" or "system")) continue;
                    if (r.TryGetProperty("isSidechain", out var sc) && sc.ValueKind == JsonValueKind.True) continue;
                    if (r.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True) continue;
                    if (type == "system" && Str(r, "subtype") != "compact_boundary") continue;
                    lines.Add(StreamWorker.SlimImages(line));
                }
                catch (JsonException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return lines;
    }
}
