using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public class CodexAccountTests
{
    private const string SampleKey = "sk-proj-abcdefghijklmnopqrstuvwxyz0123";

    private static (CoordinatorFixture F, FakeCodex Fake) Ready()
    {
        var fake = new FakeCodex();
        var f = new CoordinatorFixture((_, _) => new FakeTerminal(), codex: fake.Create);
        f.C.ApplyCodexDetection([new CodexInstall(@"C:\Tools\codex.exe", "Test", "0.174.0", null)]);
        return (f, fake);
    }

    [Theory]
    [InlineData("", "Enter the API key.")]
    [InlineData("sk-ant-api03-abcdefghijklmnopqrstuvwxyz", "This is an Anthropic key. A Codex account needs an OpenAI API key.")]
    [InlineData("sk-short", "The key looks incomplete. Copy the whole key from the OpenAI dashboard.")]
    [InlineData(SampleKey, null)]
    public void OpenAiKeysAreCheckedBeforeSaving(string key, string? problem) => Assert.Equal(problem, Coordinator.CodexKeyProblem(key));

    [Fact]
    public void CodexAccountsGetTheirOwnProfileAndBilling()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        Assert.Equal("Codex accounts always sign in fresh inside the app. Choose ChatGPT sign-in or an OpenAI API key.",
            c.AddAccount(AccountKind.ExistingLogin, "Mine", null, ProviderId.Codex).Message);
        Assert.Equal("This is an Anthropic key. A Codex account needs an OpenAI API key.",
            c.AddAccount(AccountKind.ApiKey, "Wrong", "sk-ant-api03-abcdefghijklmnopqrstuvwxyz", ProviderId.Codex).Message);
        var plan = c.GetAccount(c.AddAccount(AccountKind.Subscription, "", null, ProviderId.Codex).Id!)!;
        Assert.Equal((ProviderId.Codex, "Codex", "ChatGPT plan · sign in pending"), (plan.Provider, plan.Alias, plan.BillingKind));
        Assert.Equal(f.Data.Path, Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(plan.ConfigDir))));
        Assert.Equal("codex", Path.GetFileName(plan.ConfigDir));
        Assert.True(Directory.Exists(plan.ConfigDir));
        var api = c.GetAccount(c.AddAccount(AccountKind.ApiKey, "", SampleKey, ProviderId.Codex).Id!)!;
        Assert.Equal(("OpenAI API", "OpenAI API key · billed per use"), (api.Alias, api.BillingKind));
        Assert.DoesNotContain(SampleKey, api.ProtectedApiKey);
        Assert.Equal("This is an Anthropic key. A Codex account needs an OpenAI API key.", c.ReplaceApiKey(api.Id, "sk-ant-api03-abcdefghijklmnopqrstuvwxyz").Message);
        Assert.True(c.ReplaceApiKey(api.Id, SampleKey + "x").Ok);
        Assert.Equal("The key looks incomplete. Copy the whole key from the Anthropic Console.", c.ReplaceApiKey(c.AddAccount(AccountKind.ApiKey, "Claude API", "test-key").Id!, SampleKey).Message);
        using var doc = JsonDocument.Parse(Json.Serialize(c.Snapshot()));
        var acc = doc.RootElement.GetProperty("accounts").EnumerateArray().First(x => x.GetProperty("id").GetString() == plan.Id);
        Assert.Equal(("Codex", "Codex", "not-signed-in"), (acc.GetProperty("provider").GetString(), acc.GetProperty("providerName").GetString(), acc.GetProperty("signIn").GetString()));
    }

    [Fact]
    public async Task SignInStateComesFromCodexThroughTheAccountsPrivateHome()
    {
        var (f, fake) = Ready();
        using var _ = f;
        Environment.SetEnvironmentVariable("OPENAI_AGENTSTOTABS_PROBE", "x");
        Environment.SetEnvironmentVariable("ANTHROPIC_AGENTSTOTABS_PROBE", "x");
        try
        {
            var id = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
            var home = f.C.GetAccount(id)!.ConfigDir!;
            fake.Reply = (m, _) => m == "account/read"
                ? JsonNode.Parse("""{"account":{"type":"chatgpt","email":"user@example.org","planType":"plus"},"userId":"user-1","requiresOpenaiAuth":true}""")
                : new JsonObject();
            var status = await f.C.AuthStatusAsync(id);
            Assert.Equal(new AuthStatus(true, "chatgpt", "user@example.org", null), status);
            var launch = Assert.Single(fake.Launches);
            Assert.Equal(@"C:\Tools\codex.exe", launch.Exe);
            Assert.Equal(["app-server", "--strict-config", "-c", "cli_auth_credentials_store=\"file\""], launch.Args);
            Assert.Equal(home, launch.Cwd);
            Assert.Equal(home, launch.Env["CODEX_HOME"]);
            Assert.DoesNotContain(launch.Env.Keys, k => k.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)
                || k.StartsWith("CLAUDE_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("AGENTSTOTABS_", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(["initialize", "initialized", "account/read"], fake.Methods());
            Assert.Equal("signed-in", f.C.SignInState(f.C.GetAccount(id)!));
            Assert.StartsWith("codex:", f.C.GetAccount(id)!.VerifiedPrincipal);
            Assert.Equal(("user@example.org", "ChatGPT plan"), (f.C.GetAccount(id)!.Email, f.C.GetAccount(id)!.BillingKind));
            Assert.DoesNotContain(LaunchBuilder.CuratedEnvironment().Keys, k => k.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("ANTHROPIC_AGENTSTOTABS_PROBE", LaunchBuilder.CuratedEnvironment().Keys);

            var twin = f.C.AddAccount(AccountKind.Subscription, "Twin", null, ProviderId.Codex).Id!;
            await f.C.AuthStatusAsync(twin);
            Assert.Contains(f.C.Notices.Values, n => n.Headline == "Same account signed in twice" && n.AccountId == twin);

            fake.Reply = (m, _) => m == "account/read" ? JsonNode.Parse("""{"account":null,"requiresOpenaiAuth":true}""") : new JsonObject();
            Assert.False((await f.C.AuthStatusAsync(id)).LoggedIn);
            Assert.Equal("not-signed-in", f.C.SignInState(f.C.GetAccount(id)!));

            fake.Fail = (m, _) => m == "account/read" ? "token sk-proj-secretsecretsecret1234 expired" : null;
            var broken = await f.C.AuthStatusAsync(id);
            Assert.False(broken.LoggedIn);
            Assert.DoesNotContain("secretsecret", broken.Problem);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENAI_AGENTSTOTABS_PROBE", null);
            Environment.SetEnvironmentVariable("ANTHROPIC_AGENTSTOTABS_PROBE", null);
        }
    }

    [Fact]
    public async Task ApiKeysStayInMemoryForCodex()
    {
        var (f, fake) = Ready();
        using var _ = f;
        var id = f.C.AddAccount(AccountKind.ApiKey, "Key", SampleKey, ProviderId.Codex).Id!;
        string? sent = null;
        fake.Reply = (m, p) =>
        {
            if (m == "account/login/start") { sent = p.GetProperty("apiKey").GetString(); return JsonNode.Parse("""{"type":"apiKey"}"""); }
            return m == "account/read" ? JsonNode.Parse("""{"account":{"type":"apiKey"},"requiresOpenaiAuth":true}""") : new JsonObject();
        };
        var status = await f.C.AuthStatusAsync(id);
        Assert.True(status.LoggedIn);
        Assert.Equal(SampleKey, sent);
        Assert.Equal(["app-server", "--strict-config", "-c", "cli_auth_credentials_store=\"ephemeral\""], fake.Launches[0].Args);
        Assert.Equal(["initialize", "initialized", "account/login/start", "account/read"], fake.Methods());
        Assert.False(File.Exists(Path.Combine(f.C.GetAccount(id)!.ConfigDir!, "auth.json")));
        Assert.Equal("This account uses an API key. Change the key in Settings › Accounts instead.", f.C.StartSignIn(id, "chatgpt").Message);
    }

    [Fact]
    public async Task ChatGptSignInOpensTheBrowserAndFinishesFromCodex()
    {
        var (f, fake) = Ready();
        using var _ = f;
        var id = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        var opened = new List<string>();
        var ended = new TaskCompletionSource<(bool, string)>();
        f.C.SignInBrowser += (acc, url) => { lock (opened) opened.Add(acc + " " + url); };
        f.C.SignInEnded += (acc, ok, msg) => { if (acc == id) ended.TrySetResult((ok, msg)); };
        fake.Reply = (m, _) => m switch
        {
            "account/login/start" => JsonNode.Parse("""{"type":"chatgpt","loginId":"login-1","authUrl":"https://auth.openai.com/oauth/authorize?state=x"}"""),
            "account/read" => JsonNode.Parse("""{"account":{"type":"chatgpt","email":"user@example.org","planType":"plus"},"userId":"user-1","requiresOpenaiAuth":true}"""),
            _ => new JsonObject(),
        };
        var r = f.C.StartSignIn(id, "chatgpt");
        Assert.True(r.Ok, r.Message);
        Assert.True(fake.WaitFor(() => opened.Count == 1));
        Assert.Equal(id + " https://auth.openai.com/oauth/authorize?state=x", opened[0]);
        Assert.Equal("https://auth.openai.com/oauth/authorize?state=x", ExternalLinks.Allowed("https://auth.openai.com/oauth/authorize?state=x"));
        Assert.Equal("Codex finishes the sign-in in the browser. Nothing needs to be pasted.", f.C.SignInInput(id, "code").Message);
        var login = fake.Requests.First(q => q.Method == "account/login/start").Params;
        Assert.Equal("chatgpt", login.GetProperty("type").GetString());
        FakeCodex.Push(fake.Launches[0].Conn, "account/login/completed", JsonNode.Parse("""{"loginId":"login-1","success":true}""")!);
        var (ok, message) = await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(ok);
        Assert.Equal("Signed in as user@example.org.", message);
        Assert.Equal(2, fake.Launches.Count);
        Assert.True(fake.Launches[0].Conn.Exited);
        Assert.Empty(f.C.SignInLines(id));
    }

    [Fact]
    public async Task DeviceCodeSignInShowsThePageAndCode()
    {
        var (f, fake) = Ready();
        using var _ = f;
        var id = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        var lines = new List<string>();
        f.C.SignInLine += (acc, line) => { lock (lines) lines.Add(line); };
        fake.Reply = (m, _) => m == "account/login/start"
            ? JsonNode.Parse("""{"type":"chatgptDeviceCode","loginId":"d1","verificationUrl":"https://auth.openai.com/codex/device","userCode":"ABCD-1234"}""")
            : new JsonObject();
        Assert.True(f.C.StartSignIn(id, "device").Ok);
        Assert.True(fake.WaitFor(() => { lock (lines) return lines.Count > 0; }));
        Assert.Equal("Open https://auth.openai.com/codex/device and enter the code ABCD-1234.", lines[0]);
        Assert.Equal("chatgptDeviceCode", fake.Requests.First(q => q.Method == "account/login/start").Params.GetProperty("type").GetString());
        Assert.True(f.C.CancelSignIn(id).Ok);
        Assert.True(fake.WaitFor(() => fake.Methods().Contains("account/login/cancel")));
        await Task.CompletedTask;
    }

    [Fact]
    public void SignInNeedsAReadyCodex()
    {
        using var f = new CoordinatorFixture();
        var id = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        f.C.ApplyCodexDetection([]);
        Assert.Equal(f.C.CodexReadinessFor().Message, f.C.StartSignIn(id, "chatgpt").Message);
        f.C.ApplyCodexDetection([new CodexInstall(@"C:\c\codex.exe", "PATH", "0.180.0", null)]);
        Assert.Equal("unsupported", f.C.CodexReadinessFor().State);
        Assert.Equal(f.C.CodexReadinessFor().Message, f.C.StartSignIn(id, "chatgpt").Message);
        Assert.Equal("Usage for Codex accounts is read while a Codex session runs.", f.C.RefreshAccountUsageAsync(id).GetAwaiter().GetResult().Message);
    }

    [Fact]
    public void ForbiddenCodexOptionsNeverAppearAndAreRefused()
    {
        foreach (var keyInMemory in new[] { true, false })
            Assert.DoesNotContain(CodexAppServer.Arguments(keyInMemory), a => CodexAppServer.ForbiddenArguments.Contains(a) || a.Contains("approval_policy") || a.Contains("sandbox_mode") || a.Contains("danger"));
        foreach (var flag in CodexAppServer.ForbiddenArguments)
            Assert.Throws<InvalidOperationException>(() => CodexConnection.Start(@"C:\nowhere\codex.exe", ["app-server", flag], Path.GetTempPath(), new Dictionary<string, string>(), "t"));
        Assert.Equal("key [redacted] and [redacted]", CodexAppServer.Redact("key sk-proj-abcdef123456 and Bearer abcdefghijklmnop"));
    }

    [Fact]
    public void ProviderBadgeDataAndOpenAiLinksAreAllowed()
    {
        Assert.NotNull(ExternalLinks.Allowed("https://platform.openai.com/api-keys"));
        Assert.NotNull(ExternalLinks.Allowed("https://chatgpt.com/"));
        Assert.Null(ExternalLinks.Allowed("https://openai.com.evil.example/"));
        Assert.Contains("OPENAI_", LaunchBuilder.OtherProviderPrefixes);
        Assert.Contains("ANTHROPIC_", CodexAppServer.HiddenPrefixes);
    }
}
