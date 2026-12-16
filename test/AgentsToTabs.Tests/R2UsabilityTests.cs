using System.Text.RegularExpressions;
using AgentsToTabs.Core;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;
using Xunit;

namespace AgentsToTabs.Tests;

public class R2UsabilityTests
{
    [Fact]
    public void R2_45_OnlyAFullyResumedTabAsksToNavigateAndOnlyOnce()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var done = f.NewMission(a, f.ProjectA.Path);
        var stillHeld = f.NewMission(a, f.ProjectA.Path);
        var free = f.NewMission(a, f.ProjectA.Path);
        f.C.WaitFor(stillHeld, done);
        f.C.WaitFor(free, done);
        f.C.Missions[stillHeld].Holds.Add(HoldKinds.UsageWeekly);
        var suggestions = new List<string>();
        f.C.NavigateSuggestion += (id, _) => suggestions.Add(id);
        Assert.True(f.C.MarkComplete(done, null).Ok);
        Assert.Equal(new[] { free }, suggestions);
        Assert.Contains(f.C.Notices.Values, n => n.MissionId == stillHeld && n.Headline.Contains("stopped waiting"));
    }

    [Fact]
    public void R2_45_NoNavigationWhenNothingActuallyResumes()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var done = f.NewMission(a, f.ProjectA.Path);
        var held = f.NewMission(a, f.ProjectA.Path);
        f.C.WaitFor(held, done);
        f.C.Missions[held].Holds.Add(HoldKinds.Ownership);
        var count = 0;
        f.C.NavigateSuggestion += (_, _) => count++;
        Assert.True(f.C.MarkComplete(done, null).Ok);
        Assert.Equal(0, count);
    }

    [Fact]
    public async Task R2_48_TurboGrantEndsWhenTheStartFails()
    {
        using var f = new CoordinatorFixture((_, _) => throw new InvalidOperationException("start failed"));
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.AcceptRisk("turbo").Ok);
        var set = await f.C.SetMode(m, PermissionMode.Turbo);
        Assert.True(set.Ok, set.Message);
        Assert.True(f.C.Missions[m].TurboLaunchApproved);
        f.C.DetectClaude();
        var started = f.C.StartRun(m, false);
        Assert.False(started.Ok);
        Assert.DoesNotContain("not found", started.Message);
        Assert.Equal(PermissionMode.Project, f.C.Missions[m].Mode);
        Assert.False(f.C.Missions[m].TurboLaunchApproved);
        Assert.Null(f.C.Missions[m].TurboRunId);
    }

    [Fact]
    public void R2_48_DefaultTurboAppliesOnlyToNewSessions()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var old = f.NewMission(a, f.ProjectA.Path);
        Assert.Equal(PermissionMode.Project, new AppSettings().DefaultMode);
        f.C.Settings.DefaultMode = PermissionMode.Turbo;
        f.C.Settings.TurboRiskAccepted = true;
        var created = f.C.NewSession(a, f.ProjectA.Path, Priority.Normal, null, "Fresh", start: false).Id!;
        Assert.Equal(PermissionMode.Turbo, f.C.Missions[created].Mode);
        Assert.True(f.C.Missions[created].TurboLaunchApproved);
        Assert.Equal(PermissionMode.Project, f.C.Missions[old].Mode);
        Assert.False(f.C.Missions[old].TurboLaunchApproved);
    }

    [Fact]
    public void R2_46_EverySettingHasARuntimeConsumer()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var code = string.Join("\n", Directory.GetFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.EndsWith("Models.cs") && !p.Contains(Path.Combine("obj", ""))).Select(File.ReadAllText));
        var web = string.Join("\n", Directory.GetFiles(Path.Combine(root, "web", "src"), "*.ts").Select(File.ReadAllText));
        var unused = typeof(AppSettings).GetProperties().Select(p => p.Name)
            .Where(n => !Regex.IsMatch(code, $@"\b{n}\b") && !Regex.IsMatch(web, $@"\b{char.ToLowerInvariant(n[0])}{n[1..]}\b"))
            .ToList();
        Assert.Empty(unused);
    }
}

public class R2RequestSchemaTests
{
    [Theory]
    [InlineData("saveDraft", "{}", "draftId")]
    [InlineData("saveDraft", "{\"draftId\":\"  \"}", "draftId")]
    [InlineData("waitFor", "{\"missionId\":\"m1\"}", "onMissionId")]
    [InlineData("waitFor", "{\"missionId\":\"m1\",\"onMissionId\":5}", "onMissionId")]
    [InlineData("accounts.switch", "[]", "accountId")]
    public void R2_06_RequestsMissingRequiredIdsAreRefused(string name, string json, string field)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(field, AgentsToTabs.Core.Domain.RequestSchema.Missing(name, doc.RootElement));
    }

    [Fact]
    public void R2_06_CompleteRequestsPassAndUnknownNamesAreLeftToTheGuard()
    {
        using var ok = System.Text.Json.JsonDocument.Parse("{\"missionId\":\"m1\",\"onMissionId\":\"m2\"}");
        Assert.Null(AgentsToTabs.Core.Domain.RequestSchema.Missing("waitFor", ok.RootElement));
        Assert.Null(AgentsToTabs.Core.Domain.RequestSchema.Missing("state", ok.RootElement));
        Assert.True(AgentsToTabs.Core.Domain.RequestSchema.SwitchesAccount("accounts.switch"));
        Assert.False(AgentsToTabs.Core.Domain.RequestSchema.SwitchesAccount("changes"));
    }

    [Fact]
    public void R2_06_EverySchemaNameIsARealBridgeRequest()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var bridge = File.ReadAllText(Path.Combine(root, "src", "AgentsToTabs.App", "Bridge.cs"));
        foreach (var n in AgentsToTabs.Core.Domain.RequestSchema.Names) Assert.Contains($"case \"{n}\"", bridge);
    }
}
