using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Microsoft.Data.Sqlite;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    public static readonly TimeSpan DeliveryTimeout = TimeSpan.FromSeconds(25);

    internal double NextOrder(string missionId) =>
        Queue.Values.Where(q => q.MissionId == missionId).Select(q => q.Order).DefaultIfEmpty(0).Max() + 1;

    internal string DraftScope(string accountId) => "draft-" + accountId;

    public OpResult Submit(string viewId, long leaseGen, string text, string? draftId, bool correction = false, IReadOnlyList<string>? attachments = null)
    {
        if (attachments is { Count: > MaxImagesPerMessage }) return OpResult.Fail($"At most {MaxImagesPerMessage} images per message.");
        if (attachments is { Count: > 0 })
        {
            string? mid, acc;
            lock (_gate) { var (_, fv) = FindView(viewId); mid = fv?.MissionId; acc = mid is null ? null : MissionAccount(mid); }
            if (mid is not null && acc is not null && attachments.Any(x => ReadAttachment(x, mid, acc) is null)) return OpResult.Fail("An attached image is no longer available. Remove it and attach it again.");
        }
        if (HasConflictMarkers(text)) return OpResult.Fail("Nothing was sent: the text still has conflict markers (<<<<<<< and >>>>>>>). Resolve them first.");
        lock (_gate)
        {
            var (_, v) = FindView(viewId);
            if (v is null) return OpResult.Fail("Unknown view.");
            var m = Missions[v.MissionId];
            var run = RunFor(m.Id);
            if (run is not null && (!run.Lease.IsController(viewId) || run.Lease.Generation != leaseGen))
                return OpResult.Fail("This view is a live mirror. Take Control first.");
            var typed = !string.IsNullOrWhiteSpace(text);
            if (!typed && attachments is { Count: > 0 }) text = attachments.Count == 1 ? "Here is an image." : $"Here are {attachments.Count} images.";
            if (string.IsNullOrWhiteSpace(text)) return OpResult.Fail("Nothing to send.");
            if (draftId is not null && Queue.Values.FirstOrDefault(q => q.DraftId == draftId) is { } already)
            {
                if (already.MissionId != m.Id) return OpResult.Fail("This draft belongs to another session.");
                return already.TextHash == Hash(text) && (already.Attachments ?? []).SequenceEqual(attachments ?? [])
                    ? OpResult.Success(already.Id, "Already queued · this draft was sent once")
                    : OpResult.Fail("This draft was already sent. Send the changed text or images in a new message.");
            }
            Draft? sourceDraft = null;
            if (draftId is not null)
            {
                if (!Drafts.TryGetValue(draftId, out sourceDraft)) return OpResult.Fail("This draft changed. Nothing was sent. Try again.");
                if (sourceDraft.MissionId != m.Id) return OpResult.Fail("This draft belongs to another session.");
                if (sourceDraft.Kind == "sent") return OpResult.Fail("This draft was already sent.");
                var saved = U(sourceDraft.AccountId, sourceDraft.ProtectedText);
                if (saved.Length > 0 && saved.TrimEnd() != text.TrimEnd()) return OpResult.Fail("The draft was not saved. Nothing was sent. Try again.");
            }
            if (m.Status != MissionStatus.Open) return OpResult.Fail("This session is " + m.Status.ToString().ToLowerInvariant() + ".");
            if (Projects[m.ProjectId].OwnerAccountId != m.AccountId) return OpResult.Fail("Project owned by another account.");
            var item = new QueueItem
            {
                MissionId = m.Id, ProtectedText = Protector.ProtectString(DraftScope(m.AccountId), text.TrimEnd()),
                TextHash = Hash(text), Order = NextOrder(m.Id), Origin = "editor", State = QueueState.Approved,
                Priority = draftId is not null && draftId == m.StopEditDraftId && m.Holds.Contains(HoldKinds.StopEdit),
                PeerRevision = PeerRevision.GetValueOrDefault(m.ProjectId), DraftId = draftId,
                Attachments = attachments is { Count: > 0 } ? [.. attachments] : null,
            };
            if (item.Priority) item.Order = Queue.Values.Where(q => q.MissionId == m.Id).Select(q => q.Order).DefaultIfEmpty(1).Min() - 1;
            try { SaveQueue(item); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                LogEvent("submit-save-failed", m.AccountId, m.Id, null, new { error = e.GetType().Name });
                return OpResult.Fail("The message could not be saved. Nothing was sent. Try again.");
            }
            Queue[item.Id] = item;
            if (typed) LearnFromSent(m.AccountId, text);
            if (sourceDraft is not null) FreezeDraftAfterSend(sourceDraft);
            if (item.Priority) { m.StopEditDraftId = null; SaveMission(m); }
            if (run is null && m.Started == false && !m.Holds.Any()) {  }
            var ahead = Queue.Values.Count(q => q.MissionId == m.Id && q.Id != item.Id && (QueueMachine.IsPending(q.State) || QueueMachine.IsInFlight(q.State)));
            Changed();
            var reason = WaitReason(m, run);
            return OpResult.Success(item.Id, reason is null && ahead == 0 ? "Sending" : $"Queued · {ahead} ahead{(reason is null ? "" : " · " + reason)}");
        }
    }

    internal string? WaitReason(Mission m, Run? run)
    {
        var hold = HoldKinds.DisplayOrder.FirstOrDefault(m.Holds.Contains);
        if (hold is not null) return HoldKinds.Describe(hold);
        if (run is null) return "Session not running";
        if (run.State == RunState.AwaitingInput) return "Claude needs your answer first";
        if (run.State == RunState.Opening) return run.HooksObserved ? "Starting" : "Waiting for Claude Code to be ready";
        if (run.Busy) return "Claude is working";
        if (run.Worker?.TerminalLineDirty == true) return "Unsent text in the terminal";
        if (run.IdentityProblem is not null) return run.IdentityProblem;
        return null;
    }

    private OpResult? PersistQueueChange(QueueItem updated, QueueItem? replacement = null)
    {
        try
        {
            if (replacement is null) SaveQueue(updated);
            else Db.InTransaction(() =>
            {
                SaveQueue(updated);
                SaveQueue(replacement);
            });
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException)
        {
            return OpResult.Fail("The queue change could not be saved. Nothing changed. Try again.");
        }
        if (Queue.TryGetValue(updated.Id, out var current)) CopyInto(current, updated);
        else Queue[updated.Id] = updated;
        if (replacement is not null) Queue[replacement.Id] = replacement;
        return null;
    }

    public OpResult EditQueued(string queueId, string newText)
    {
        lock (_gate)
        {
            if (!Queue.TryGetValue(queueId, out var q)) return OpResult.Fail("Unknown item.");
            if (string.IsNullOrWhiteSpace(newText)) return OpResult.Fail("The message cannot be empty. Cancel it instead if you no longer want to send it.");
            if (HasConflictMarkers(newText)) return OpResult.Fail("Not saved: the text still has conflict markers (<<<<<<< and >>>>>>>). Resolve them first.");
            var acc = MissionAccount(q.MissionId)!;
            var updated = Json.Clone(q);
            try { QueueMachine.Revise(updated, Protector.ProtectString(DraftScope(acc), newText.TrimEnd()), Hash(newText)); }
            catch (InvalidOperationException e) { return OpResult.Fail(e.Message); }
            if (PersistQueueChange(updated) is { } error) return error;
        }
        Changed();
        return OpResult.Success(queueId, "Saved queued change");
    }

    public OpResult CancelQueued(string queueId)
    {
        lock (_gate)
        {
            if (!Queue.TryGetValue(queueId, out var q)) return OpResult.Fail("Unknown item.");
            if (!QueueMachine.CanTransition(q.State, QueueState.Canceled, Actor.User))
                return OpResult.Fail(QueueMachine.IsInFlight(q.State) ? "Already dispatched. Use Stop or Stop & Edit." : "Cannot cancel in this state.");
            var updated = Json.Clone(q);
            QueueMachine.Transition(updated, QueueState.Canceled, Actor.User, "Canceled by you");
            if (PersistQueueChange(updated) is { } error) return error;
            ReleaseDeliveryHoldIfResolved(q.MissionId);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult RestoreQueued(string queueId)
    {
        lock (_gate)
        {
            if (!Queue.TryGetValue(queueId, out var q) || q.State != QueueState.Canceled) return OpResult.Fail("This message can no longer be put back.");
            if (q.FinishedAt is { } at && Now - at > TimeSpan.FromMinutes(10)) return OpResult.Fail("Too late to undo. Copy the text from Session details instead.");
            if (!Missions.TryGetValue(q.MissionId, out var m) || m.Status != MissionStatus.Open) return OpResult.Fail("This session is closed. Reopen it first.");
            if (Queue.Values.Any(x => x.SupersedesId == q.Id && !QueueMachine.IsTerminal(x.State))) return OpResult.Success(message: "Already back in the queue");
            var copy = new QueueItem
            {
                MissionId = q.MissionId, ProtectedText = q.ProtectedText, TextHash = q.TextHash, Order = q.Order, Origin = q.Origin,
                Priority = q.Priority, SupersedesId = q.Id, State = QueueState.Approved,
                Attachments = q.Attachments is { Count: > 0 } ? [.. q.Attachments] : null,
            };
            if (PersistQueueChange(copy) is { } error) return error;
        }
        Changed();
        return OpResult.Success(message: "Back in the queue");
    }

    public OpResult ReorderQueue(string missionId, List<string> ids)
    {
        lock (_gate)
        {
            var n = 1.0;
            foreach (var id in ids)
                if (Queue.TryGetValue(id, out var q) && q.MissionId == missionId && QueueMachine.IsPending(q.State)) { q.Order = n++; SaveQueue(q); }
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult ResolveDelivery(string queueId, string choice)
    {
        lock (_gate)
        {
            if (!Queue.TryGetValue(queueId, out var current) || current.State != QueueState.DeliveryUncertain) return OpResult.Fail("Nothing to resolve.");
            var q = Json.Clone(current);
            QueueItem? copy = null;
            switch (choice)
            {
                case "sent":
                    QueueMachine.Transition(q, QueueState.Submitted, Actor.User);
                    QueueMachine.Transition(q, QueueState.ResultUnknown, Actor.User, "Marked as sent by you · result unknown");
                    break;
                case "discard":
                    QueueMachine.Transition(q, QueueState.Canceled, Actor.User, "Discarded by you");
                    break;
                case "resend":
                    QueueMachine.Transition(q, QueueState.Canceled, Actor.User, "Replaced by a deliberate resend");
                    copy = new QueueItem
                    {
                        MissionId = q.MissionId, ProtectedText = q.ProtectedText, TextHash = q.TextHash, Order = q.Order,
                        Origin = "resend", SupersedesId = q.Id, State = QueueState.Approved,
                        Attachments = q.Attachments is { Count: > 0 } ? [.. q.Attachments] : null,
                    };
                    break;
                default: return OpResult.Fail("Unknown choice.");
            }
            if (PersistQueueChange(q, copy) is { } error) return error;
            ReleaseDeliveryHoldIfResolved(q.MissionId);
        }
        Changed();
        return OpResult.Success();
    }

    private void ReleaseDeliveryHoldIfResolved(string missionId)
    {
        if (!Queue.Values.Any(q => q.MissionId == missionId && q.State == QueueState.DeliveryUncertain))
            Release(missionId, HoldKinds.DeliveryUncertain);
    }

    public string QueueText(QueueItem q) => Protector.UnprotectString(DraftScope(MissionAccount(q.MissionId)!), q.ProtectedText);

    public OpResult Stop(string missionId, bool andEdit)
    {
        Run? run;
        string? draftId = null;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            run = RunFor(missionId);
            Hold(missionId, andEdit ? HoldKinds.StopEdit : HoldKinds.ManualPause);
            if (andEdit && m.StopEditDraftId is { } openCorrection && Drafts.ContainsKey(openCorrection))
                draftId = openCorrection;
            else if (andEdit && run?.OutstandingOpId is { } op && Queue.TryGetValue(op, out var q))
            {
                var original = QueueText(q);
                var d = new Draft
                {
                    MissionId = missionId, AccountId = m.AccountId, Kind = "correction", Label = $"Revision of the stopped request ({q.Created.ToLocalTime():HH:mm})",
                    ProtectedText = Protector.ProtectString(DraftScope(m.AccountId), original), Revision = 1,
                };
                d.ProtectedSavedText = d.ProtectedText;
                SaveDraft(d);
                draftId = d.Id;
                m.StopEditDraftId = d.Id;
                m.StopEditQueueId = q.Id;
                SaveMission(m);
            }
            if (run is not null)
            {
                run.StopRequestedAt = Now;
                run.StopUnconfirmed = true;
                SetRunState(run, RunState.Stopping);
            }
        }
        try { run?.Worker?.Interrupt(); } catch { }
        LogEvent("stop-requested", run?.AccountId, missionId, run?.RunId, new { andEdit });
        Changed();
        return OpResult.Success(draftId, andEdit ? "Stopped. Edit the request and send the revision; the rest of the queue stays paused." : "Stopping · queue paused");
    }

    public OpResult ConfirmStopped(string missionId)
    {
        lock (_gate)
        {
            if (RunFor(missionId) is not { StopUnconfirmed: true } run) return OpResult.Fail("There is no stop waiting for confirmation.");
            if (run.Worker?.TerminalLineDirty == true) return OpResult.Fail("Text is still typed at the Claude prompt. Clear it in the terminal first.");
            run.StopUnconfirmed = false;
            run.PendingQuestion = null;
            if (run.OutstandingOpId is { } op && Queue.TryGetValue(op, out var q) && QueueMachine.IsInFlight(q.State))
            {
                if (q.State == QueueState.DispatchAttempted)
                {
                    QueueMachine.Transition(q, QueueState.DeliveryUncertain, Actor.Recovery, "Stopped by you before Claude confirmed this message");
                    Hold(q.MissionId, HoldKinds.DeliveryUncertain);
                }
                else QueueMachine.Transition(q, QueueState.Interrupted, Actor.User, "Stopped by you");
                SaveQueue(q);
            }
            run.OutstandingOpId = null;
            run.ActivePromptId = null;
            if (run.State == RunState.Stopping) SetRunState(run, RunState.Ready);
            LogEvent("stop-confirmed-by-user", run.AccountId, run.MissionId, run.RunId, new { });
        }
        Changed();
        return OpResult.Success(message: "Marked as stopped by you. The queue stays paused until you resume it.");
    }

    public OpResult ResumeQueue(string missionId)
    {
        lock (_gate)
        {
            Release(missionId, HoldKinds.ManualPause);
            Release(missionId, HoldKinds.Restart);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult ResumeAfterStopEdit(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !m.Holds.Contains(HoldKinds.StopEdit)) return OpResult.Fail("This session is not paused by Stop & Edit.");
            Release(missionId, HoldKinds.StopEdit);
            m.StopEditDraftId = null;
            m.StopEditQueueId = null;
            SaveMission(m);
            LogEvent("stop-edit-resumed", m.AccountId, m.Id, null, new { });
            var other = HoldKinds.DisplayOrder.FirstOrDefault(m.Holds.Contains);
            Changed();
            return OpResult.Success(message: other is null ? "The rest of the queue continues." : "Stop & Edit pause cleared. Still waiting: " + HoldKinds.Describe(other));
        }
    }

    public OpResult CancelCorrection(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !m.Holds.Contains(HoldKinds.StopEdit)) return OpResult.Fail("There is no correction to cancel.");
            if (m.StopEditDraftId is { } id && Drafts.TryGetValue(id, out var d) && d.Kind == "correction")
            {
                d.Kind = "recovered";
                d.Label = "Cancelled correction (kept so you can reuse it)";
                SaveDraft(d);
            }
            Release(missionId, HoldKinds.StopEdit);
            Hold(missionId, HoldKinds.ManualPause);
            m.StopEditDraftId = null;
            m.StopEditQueueId = null;
            SaveMission(m);
            LogEvent("stop-edit-cancelled", m.AccountId, m.Id, null, new { });
        }
        Changed();
        return OpResult.Success(message: "Correction cancelled. Its text is kept as a recovered draft; the queue stays paused until you resume it.");
    }

    public OpResult RetryStart(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.ContainsKey(missionId)) return OpResult.Fail("This session no longer exists.");
            _autoStartAttempts.Remove(missionId);
            Release(missionId, HoldKinds.ManualPause);
        }
        AutoStart(missionId);
        lock (_gate) return RunFor(missionId) is { } r ? OpResult.Success(r.RunId, "Started") : OpResult.Fail(AutoStartProblem(Missions[missionId]) is { } why ? "Not started: " + why + "." : "Not started. See the notice for the reason.");
    }

    public OpResult PauseAll(string accountId)
    {
        lock (_gate)
            foreach (var m in Missions.Values.Where(m => m.AccountId == accountId && m.Status == MissionStatus.Open)) Hold(m.Id, HoldKinds.ManualPause);
        Changed();
        return OpResult.Success();
    }

    public OpResult ResumeEligible(string accountId, IReadOnlyCollection<string>? missionIds = null)
    {
        var n = 0;
        lock (_gate)
        {
            foreach (var m in Missions.Values.Where(m => m.AccountId == accountId && (missionIds is null || missionIds.Contains(m.Id))))
                if (m.Holds.Contains(HoldKinds.Restart)) { Release(m.Id, HoldKinds.Restart); n++; }
        }
        Changed();
        return OpResult.Success(message: n == 0 ? "Nothing was waiting after the restart." : $"{Plural(n, "session", "sessions")} can continue. Sessions you paused stay paused.");
    }

    public OpResult ResumeAll(string accountId)
    {
        lock (_gate)
        {
            foreach (var m in Missions.Values.Where(m => m.AccountId == accountId))
            {
                Release(m.Id, HoldKinds.ManualPause);
                Release(m.Id, HoldKinds.Restart);
            }
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult ClearReviewHold(string missionId)
    {
        lock (_gate)
        {
            if (RestoreReviewPending(missionId)) return OpResult.Fail("A restore in this project was interrupted. Choose Finish or Undo for it first.");
            if (Db.All<TransferRecord>("transfer").Any(t => t.Stage == "review" && (t.Selected.Contains(missionId) || t.LeftBehind.Contains(missionId))))
                return OpResult.Fail("A transfer of this project was interrupted. Review it first.");
            Release(missionId, HoldKinds.Review);
            if (RunFor(missionId) is { } r) r.IdentityProblem = null;
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult WaitFor(string missionId, string onMissionId)
    {
        lock (_gate)
        {
            var err = Dependencies.ValidateLink(Missions, missionId, onMissionId);
            if (err is not null) return OpResult.Fail(err);
            Dependencies.Link(Missions[missionId], Missions[onMissionId]);
            SaveMission(Missions[missionId]);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult RemoveWait(string missionId, string onMissionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            m.DependsOn.RemoveAll(d => d.OnMissionId == onMissionId);
            Dependencies.Reevaluate(m, Missions);
            SaveMission(m);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult MarkComplete(string missionId, string? note, bool overrideActive = false)
    {
        var released = new List<Mission>();
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            if (m.Status == MissionStatus.Completed) return OpResult.Fail("This session is already complete.");
            var run = RunFor(missionId);
            var busy = run is { Busy: true };
            var pending = Queue.Values.Count(q => q.MissionId == missionId && (QueueMachine.IsPending(q.State) || QueueMachine.IsInFlight(q.State)));
            var warn = busy || pending > 0;
            if (warn && !overrideActive)
            {
                var affected = Missions.Values.Where(x => x.Status == MissionStatus.Open && x.DependsOn.Any(d => d.OnMissionId == missionId))
                    .OrderBy(x => x.TabNumber).Select(x => new { missionId = x.Id, tab = x.TabNumber, title = x.DisplayName() }).ToList();
                var what = busy ? "is still working" : $"still has {Plural(pending, "queued prompt", "queued prompts")}";
                var effect = affected.Count == 0 ? "No other tab waits for it." : "Completing it now lets these tabs start: " + string.Join(", ", affected.Select(x => x.title)) + ".";
                return new OpResult(false, $"{m.DisplayName()} {what}. {effect}", null, new { needsOverride = true, affected, busy, pending });
            }
            Dependencies.Complete(m, note ?? (warn ? "Completed by you while activity or queued work remained" : "Completed by you"));
            if (warn) LogEvent("complete-override", m.AccountId, m.Id, run?.RunId, new { busy, pending });
            SaveMission(m);
            foreach (var dep in Missions.Values.Where(x => x.DependsOn.Any(d => d.OnMissionId == missionId)))
            {
                var had = dep.Holds.Contains(HoldKinds.Dependency);
                Dependencies.Reevaluate(dep, Missions, HashProjectFile(dep.ProjectId));
                SaveMission(dep);
                if (had && !dep.Holds.Contains(HoldKinds.Dependency)) released.Add(dep);
            }
            BumpPeers(m.ProjectId);
            foreach (var r in released.OrderBy(r => r.Priority))
            {
                AddNotice(new Notice
                {
                    AccountId = r.AccountId, MissionId = r.Id, Kind = "success", GroupKey = "released-" + r.Id,
                    Headline = r.Holds.Count == 0 ? $"{r.DisplayName()} resumed · {m.DisplayName()} completed" : $"{r.DisplayName()} stopped waiting for {m.DisplayName()}",
                    Sentence = r.Holds.Count == 0 ? "Its queued work can now run." : "Still held: " + HoldKinds.Describe(HoldKinds.DisplayOrder.First(r.Holds.Contains)),
                    ActionLabel = "Go Now", Action = "open:" + r.Id,
                }, toast: false);
            }
        }
        var first = released.Where(r => r.Holds.Count == 0 && r.Status == MissionStatus.Open).OrderBy(r => r.Priority).ThenBy(r => r.TabNumber).FirstOrDefault();
        if (first is not null) try { NavigateSuggestion?.Invoke(first.Id, $"{first.DisplayName()} resumed"); } catch { }
        Changed();
        return OpResult.Success(message: released.Count > 0 ? $"{Plural(released.Count, "waiting tab", "waiting tabs")} released" : null);
    }

    public OpResult Reopen(string missionId)
    {
        string conversationId;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            if (Db.All<PendingSessionDelete>("session-delete").Any(x => x.MissionId == missionId)) return OpResult.Fail("This session is being deleted. Use Undo to keep it.");
            if (m.Status is MissionStatus.Completed or MissionStatus.Archived) { m.Status = MissionStatus.Open; SaveMission(m); }
            conversationId = m.ConversationId;
            foreach (var dep in Missions.Values.Where(x => x.Status == MissionStatus.Open && x.DependsOn.Any(d => d.OnMissionId == missionId)))
            {
                foreach (var link in dep.DependsOn.Where(d => d.OnMissionId == missionId)) link.ConditionRevision = m.CompletionRevision;
                Dependencies.Reevaluate(dep, Missions, HashProjectFile(dep.ProjectId));
                SaveMission(dep);
            }
        }
        if (Settings.HiddenSessionIds.Contains(conversationId)) UpdateSettings(s => s.HiddenSessionIds.Remove(conversationId));
        Changed();
        return OpResult.Success();
    }

    private Func<string, string?> HashProjectFile(string projectId) => rel =>
    {
        var p = Projects[projectId];
        var full = Path.Combine(p.Path, rel);
        return File.Exists(full) ? Storage.BlobStore.Hash(File.ReadAllBytes(full)) : null;
    };

    internal void RecordUsage(UsageObservation obs, bool shared = true)
    {
        if (shared)
            foreach (var sibling in SameIdentity(obs.AccountId))
            {
                var copy = Storage.Json.Clone(obs);
                copy.AccountId = sibling;
                copy.Source = obs.Source + " · same sign-in as another profile";
                RecordUsage(copy, shared: false);
            }
        if (LatestUsage.TryGetValue(obs.AccountId, out var prev) && prev.ObservedAt > obs.ObservedAt) return;
        obs.IdentityRevision = Accounts.GetValueOrDefault(obs.AccountId)?.IdentityRevision ?? 0;
        if (obs.FiveHourPct is not null && obs.WeeklyPct is not null)
        {
            _signedOut.Remove(obs.AccountId);
            _savedUsage.Remove(obs.AccountId);
            _usageProblems.Remove(obs.AccountId);
        }
        if (obs.FiveHourPct is not null) obs.FiveHourSeenAt ??= obs.ObservedAt;
        if (obs.WeeklyPct is not null) obs.WeeklySeenAt ??= obs.ObservedAt;
        if (prev is not null && !obs.ProviderRefused)
        {
            if (obs.FiveHourPct is null && prev.FiveHourReset > Now)
            {
                obs.FiveHourPct = prev.FiveHourPct;
                obs.FiveHourReset ??= prev.FiveHourReset;
                obs.FiveHourSeenAt = prev.FiveHourSeenAt;
            }
            if (obs.WeeklyPct is null && prev.WeeklyReset > Now)
            {
                obs.WeeklyPct = prev.WeeklyPct;
                obs.WeeklyReset ??= prev.WeeklyReset;
                obs.WeeklySeenAt = prev.WeeklySeenAt;
            }
        }
        LatestUsage[obs.AccountId] = obs;
        Db.Exec("INSERT INTO usage_obs(account_id, at, json) VALUES($a,$t,$j)", ("$a", obs.AccountId), ("$t", obs.ObservedAt.ToUnixTimeMilliseconds()), ("$j", Storage.Json.Serialize(obs)));
        EvaluateUsageLocked(obs.AccountId);
    }

    internal void EvaluateUsageLocked(string accountId)
    {
        LatestUsage.TryGetValue(accountId, out var obs);
        var before = UsageDecisions.Count;
        var ev = UsageEvaluator.Evaluate(accountId, obs, Now, Settings, UsageDecisions);
        UsageState[accountId] = ev;
        foreach (var d in UsageDecisions.Skip(before)) SaveDecision(d);
        foreach (var d in ev.Cleared) SaveDecision(d);
        var usageHolds = new[] { HoldKinds.UsageFiveHour, HoldKinds.UsageWeekly, HoldKinds.UsageExhausted };
        if (ProviderBlocks.ContainsKey(accountId))
            foreach (var m in Missions.Values.Where(m => m.AccountId == accountId && m.Status == MissionStatus.Open)) Hold(m.Id, HoldKinds.ProviderRefused);
        if (Accounts.TryGetValue(accountId, out var acct) && acct.IdentityChangedAt is not null)
            foreach (var m in Missions.Values.Where(m => m.AccountId == accountId && m.Status == MissionStatus.Open)) Hold(m.Id, HoldKinds.Billing);
        foreach (var m in Missions.Values.Where(m => m.AccountId == accountId && m.Status == MissionStatus.Open))
        {
            foreach (var h in usageHolds)
            {
                if (ev.Holds.Contains(h)) Hold(m.Id, h);
                else if (m.Holds.Contains(h))
                {
                    Release(m.Id, h);
                    if (!m.AutoResumeOnReset || ev.Cleared.Any(c => !c.AutoResume)) Hold(m.Id, HoldKinds.ManualPause);
                }
            }
        }
        if (before != UsageDecisions.Count && ev.NeedsAnswer.Count > 0)
        {
            AddNotice(new Notice
            {
                AccountId = accountId, Kind = "usage", Actionable = true, GroupKey = "usage-decision-" + string.Join(",", ev.NeedsAnswer.Select(d => d.Key)),
                Headline = "Usage threshold reached · work paused safely",
                Sentence = "Continue to the limit, or prepare a Smart Handover and pause.", ActionLabel = "Decide", Action = "usage-decision",
            });
        }
        if (ev.Cleared.Count > 0)
        {
            AddNotice(new Notice
            {
                AccountId = accountId, Kind = "success", GroupKey = "usage-reset-" + Now.ToString("yyyyMMddHHmm"),
                Headline = "Usage reset confirmed", Sentence = "Eligible paused work resumes in priority order. Other holds remain.",
            });
        }
    }

    public OpResult AnswerUsage(string accountId, string answer, bool autoResume, string? decisionId = null)
    {
        lock (_gate)
        {
            if (!UsageState.TryGetValue(accountId, out var ev) || ev.NeedsAnswer.Count == 0) return OpResult.Fail("No pending usage decision.");
            if (ev.Exhausted && answer == "continue") return OpResult.Fail("The limit is reached. Continue is unavailable until reset.");
            var shown = decisionId is null ? UsageEvaluator.Shown(ev.NeedsAnswer) : ev.NeedsAnswer.FirstOrDefault(d => d.Id == decisionId);
            if (shown is null) return OpResult.Fail("This usage warning changed. Review the new one.");
            UsageEvaluator.Answer([shown], answer == "continue" ? UsageDecisionState.Continue : UsageDecisionState.Handover, autoResume);
            SaveDecision(shown);
            EvaluateUsageLocked(accountId);
            foreach (var sibling in SameIdentity(accountId))
                if (UsageState.TryGetValue(sibling, out var sev) && sev.NeedsAnswer.FirstOrDefault(d => d.Kind == shown.Kind) is { } twin)
                {
                    UsageEvaluator.Answer([twin], answer == "continue" ? UsageDecisionState.Continue : UsageDecisionState.Handover, autoResume);
                    SaveDecision(twin);
                    EvaluateUsageLocked(sibling);
                }
            if (UsageState[accountId].NeedsAnswer.Count == 0)
                foreach (var n in Notices.Values.Where(n => n.AccountId == accountId && n.Action == "usage-decision" && !n.Resolved)) { n.Resolved = true; SaveNotice(n); }
        }
        Changed();
        return OpResult.Success();
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            var dispatch = new List<(Run Run, QueueItem Item, string Text)>();
            var toStart = new List<string>();
            var changed = false;
            lock (_gate)
            {
                foreach (var proj in Projects.Values.Where(x => x.Grants.Count > 0)) PruneGrantsLocked(proj);
                foreach (var r in Runs.Values.Where(r => StillStopping(r) && r.StillStoppingAnnounced != r.StopRequestedAt))
                {
                    r.StillStoppingAnnounced = r.StopRequestedAt;
                    LogEvent("stop-unconfirmed", r.AccountId, r.MissionId, r.RunId, new { });
                    changed = true;
                }
            }
            lock (_gate)
            {
                if (ShuttingDown) return;
                TrimEvidence();
                ExpireProviderBlocksLocked();
                if (RefreshEmailsLocked()) changed = true;
                ScheduleUsageLocked();
                foreach (var accId in Accounts.Keys) EvaluateUsageLocked(accId);

                CheckForSleepLocked();
                foreach (var r in Runs.Values) if (r.Lease.ExpireIfSilent(Now)) changed = true;

                foreach (var q in Queue.Values.Where(q => q.State == QueueState.DispatchAttempted && q.DispatchAttemptAt is { } t && Now - t > DeliveryTimeout).ToList())
                {
                    QueueMachine.Transition(q, QueueState.DeliveryUncertain, Actor.Scheduler);
                    SaveQueue(q);
                    Hold(q.MissionId, HoldKinds.DeliveryUncertain);
                    if (RunFor(q.MissionId) is { } r && r.OutstandingOpId == q.Id) r.OutstandingOpId = null;
                    var m = Missions[q.MissionId];
                    AddNotice(new Notice
                    {
                        AccountId = m.AccountId, MissionId = m.Id, Kind = "unknown", Actionable = true, GroupKey = "delivery-" + q.Id,
                        Headline = $"Check delivery · {m.DisplayName()}", Sentence = "Delivery could not be confirmed. Mark sent, resend or discard.",
                        ActionLabel = "Check delivery", Action = "delivery:" + q.Id,
                    });
                    changed = true;
                }

                foreach (var r in Runs.Values.Where(r => r.State == RunState.Opening && Now - r.StartedAt > TimeSpan.FromSeconds(45) && !r.HooksObserved))
                    r.PendingQuestion ??= "Claude Code has not answered yet. Check the sign-in in Settings › Accounts, or stop and start the session.";

                var candidates = new List<Candidate>();
                foreach (var m in Missions.Values.Where(m => m.Status == MissionStatus.Open))
                {
                    var head = Queue.Values.Where(q => q.MissionId == m.Id && q.State == QueueState.Approved).OrderBy(q => q.Order).FirstOrDefault();
                    if (head is null) continue;
                    var run = RunFor(m.Id);
                    var ready = run is { State: RunState.Ready, OutstandingOpId: null, IdentityProblem: null, IdentityVerified: true, StopUnconfirmed: false }
                                && run.Worker is { TerminalLineDirty: false } && run.OwnerGeneration == Projects[m.ProjectId].OwnerGeneration;
                    var holds = m.Holds.ToList();
                    if (holds.Contains(HoldKinds.StopEdit) && head.Priority) holds.Remove(HoldKinds.StopEdit);
                    candidates.Add(new Candidate(m.Id, m.ProjectId, m.Priority, head.Created, holds, ready));
                    if (run is null && holds.Count == 0 && AutoStartProblem(m) is null) toStart.Add(m.Id);
                }
                var plan = Scheduler.Plan(candidates, Now);
                foreach (var decision in plan)
                {
                    if (decision.NotBefore > Now) continue;
                    if (LastStagger is { } last && Now - last < Scheduler.Stagger) break;
                    var m = Missions[decision.MissionId];
                    var run = RunFor(m.Id)!;
                    var head = Queue.Values.Where(q => q.MissionId == m.Id && q.State == QueueState.Approved).OrderBy(q => q.Order).First();
                    if (Projects[m.ProjectId].OwnerAccountId != m.AccountId) continue;
                    QueueMachine.Transition(head, QueueState.Reserved, Actor.Scheduler);
                    QueueMachine.Transition(head, QueueState.DispatchAttempted, Actor.Scheduler);
                    head.RunId = run.RunId;
                    SaveQueue(head);
                    run.OutstandingOpId = head.Id;
                    dispatch.Add((run, head, QueueText(head)));
                    Scheduler.RecordStart(m.Priority);
                    LastStagger = Now;
                    changed = true;
                }
            }
            foreach (var (run, item, text) in dispatch)
            {
                lock (run.InputLock)
                {
                    string? blocked;
                    lock (_gate)
                    {
                        blocked = FinalDispatchCheckLocked(run, item);
                        if (blocked is not null)
                        {
                            QueueMachine.Transition(item, QueueState.Approved, Actor.Recovery);
                            item.DispatchAttemptAt = null;
                            item.RunId = null;
                            SaveQueue(item);
                            if (run.OutstandingOpId == item.Id) run.OutstandingOpId = null;
                            LogEvent("dispatch-withdrawn", run.AccountId, run.MissionId, run.RunId, new { item = item.Id, blocked });
                        }
                    }
                    if (blocked is not null) continue;
                    try
                    {
                        var images = (item.Attachments ?? []).Select(a => ReadAttachment(a, item.MissionId, run.AccountId)).ToList();
                        if (images.Any(i => i is null))
                        {
                            lock (_gate)
                            {
                                item.State = QueueState.Failed;
                                item.Outcome = "Not sent: an attached image is no longer available. Send the message again with the image attached.";
                                item.FinishedAt = Now;
                                SaveQueue(item);
                                if (run.OutstandingOpId == item.Id) run.OutstandingOpId = null;
                            }
                            continue;
                        }
                        var entered = run.Worker!.SubmitPrompt(text, images!, () => { lock (_gate) return SafeToEnterLocked(run, item); });
                        if (!entered)
                            lock (_gate)
                            {
                                QueueMachine.Transition(item, QueueState.DeliveryUncertain, Actor.Recovery, "Not sent: Claude asked something or the session changed just before sending");
                                item.Outcome = "Held back just before sending because Claude asked something or the session changed. Check the conversation, then choose It was sent, Send again or Discard.";
                                SaveQueue(item);
                                Hold(item.MissionId, HoldKinds.DeliveryUncertain);
                                if (run.OutstandingOpId == item.Id) run.OutstandingOpId = null;
                                LogEvent("dispatch-enter-withheld", run.AccountId, run.MissionId, run.RunId, new { item = item.Id });
                            }
                    }
                    catch (Exception e)
                    {
                        lock (_gate)
                        {
                            item.State = QueueState.DeliveryUncertain;
                            item.Outcome = "Write failed: " + e.Message;
                            SaveQueue(item);
                            Hold(item.MissionId, HoldKinds.DeliveryUncertain);
                            run.OutstandingOpId = null;
                        }
                    }
                }
            }
            int room;
            lock (_gate) room = Math.Max(0, Settings.MaxConcurrentStarts - Runs.Values.Count(r => r.State == RunState.Opening));
            foreach (var missionId in toStart.Distinct().Take(room)) AutoStart(missionId);
            if (changed || dispatch.Count > 0) Changed();
        }
        catch (Exception e)
        {
            try { File.AppendAllText(Path.Combine(Paths.Diagnostics, "tick-errors.log"), $"{DateTimeOffset.Now:O} {e}\n"); } catch { }
        }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
        }
    }

    internal void TickForTests() => Tick();

    private string? FinalDispatchCheckLocked(Run run, QueueItem item)
    {
        if (item.State != QueueState.DispatchAttempted || run.OutstandingOpId != item.Id) return "The send was replaced.";
        if (!Missions.TryGetValue(item.MissionId, out var m) || m.Status != MissionStatus.Open) return "The session closed.";
        var holds = m.Holds.Where(h => !(h == HoldKinds.StopEdit && item.Priority)).ToList();
        if (holds.Count > 0) return "A hold appeared: " + HoldKinds.Describe(holds[0]);
        var p = Projects[m.ProjectId];
        if (p.OwnerAccountId != m.AccountId || run.OwnerGeneration != p.OwnerGeneration) return "Project ownership changed.";
        if (!run.Live || run.State != RunState.Ready || run.StopUnconfirmed) return "Claude is not ready.";
        if (!run.IdentityVerified || run.IdentityProblem is not null) return "The conversation identity is not verified.";
        if (run.Worker is null || run.Worker.TerminalLineDirty) return "There is unsent text in the terminal.";
        return null;
    }

    public static readonly TimeSpan StopConfirmWait = TimeSpan.FromSeconds(6);

    internal bool StillStopping(Run? run) => run is { StopUnconfirmed: true, Live: true, StopRequestedAt: { } at } && Now - at >= StopConfirmWait;

    private bool SafeToEnterLocked(Run run, QueueItem item) =>
        run.Live && !run.StopRequested && run.PendingQuestion is null && run.State == RunState.Ready
        && item.State == QueueState.DispatchAttempted && run.OutstandingOpId == item.Id
        && Missions.TryGetValue(item.MissionId, out var m) && Projects[m.ProjectId].OwnerGeneration == run.OwnerGeneration;

    private readonly Dictionary<string, (int Failures, DateTimeOffset NotBefore)> _autoStartAttempts = new();
    public const int AutoStartMaxFailures = 3;

    internal static TimeSpan AutoStartBackoff(int failures) => TimeSpan.FromMinutes(Math.Min(16, 2 << Math.Max(0, failures - 1)));

    private bool CorrectionFirst(Mission m) =>
        Queue.Values.Where(q => q.MissionId == m.Id && q.State == QueueState.Approved).OrderBy(q => q.Order).FirstOrDefault() is { Priority: true };

    private string? AutoStartProblem(Mission m)
    {
        if (m.Holds.Any(h => !(h == HoldKinds.StopEdit && CorrectionFirst(m)))) return "held";
        if (_autoStartAttempts.TryGetValue(m.Id, out var at) && Now < at.NotBefore) return "waiting to retry";
        if (!Queue.Values.Any(q => q.MissionId == m.Id && q.State == QueueState.Approved)) return "nothing queued";
        var p = Projects[m.ProjectId];
        if (p.OwnerAccountId != m.AccountId || p.TransferState != "None") return "not owner";
        if (m.External && ExternalPossiblyActive(m)) return "possibly open elsewhere";
        return null;
    }

    private void AutoStart(string missionId)
    {
        Mission m;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out m!) || RunFor(missionId) is not null || AutoStartProblem(m) is not null) return;
            var prior = _autoStartAttempts.GetValueOrDefault(missionId);
            _autoStartAttempts[missionId] = (prior.Failures, Now.AddMinutes(1));
            var ws = Workspace(m.AccountId);
            if (ws.Tabs.All(t => t.MissionId != missionId)) { OpenViewLocked(m, ViewRole.Controller, activate: false); SaveWorkspace(ws); }
        }
        var r = StartRun(missionId, resume: m.Started);
        lock (_gate)
        {
            if (r.Ok)
            {
                _autoStartAttempts.Remove(missionId);
                LogEvent("autostart", m.AccountId, m.Id, r.Id, new { });
                return;
            }
            var failures = _autoStartAttempts.GetValueOrDefault(missionId).Failures + 1;
            if (failures < AutoStartMaxFailures)
            {
                var next = Now + AutoStartBackoff(failures);
                _autoStartAttempts[missionId] = (failures, next);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "failure", Actionable = true, GroupKey = "autostart-" + m.Id,
                    Headline = $"{m.DisplayName()} could not start yet",
                    Sentence = $"{r.Message ?? "Unknown error"} Trying again at {TimeZoneInfo.ConvertTime(next, Zone):HH:mm} (attempt {failures + 1} of {AutoStartMaxFailures}).",
                    ActionLabel = "Retry now", Action = "retry-start:" + m.Id,
                }, toast: false);
            }
            else
            {
                _autoStartAttempts.Remove(missionId);
                Hold(missionId, HoldKinds.ManualPause);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "failure", Actionable = true, GroupKey = "autostart-" + m.Id,
                    Headline = $"{m.DisplayName()} has queued work but could not start",
                    Sentence = (r.Message ?? "Unknown error") + $" Tried {AutoStartMaxFailures} times. The queue is paused. Fix the cause, then choose Retry.",
                    ActionLabel = "Retry", Action = "retry-start:" + m.Id,
                });
            }
        }
        Changed();
    }
}
