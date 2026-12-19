using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class AssistTests : IDisposable
{
    private readonly CoordinatorFixture f = new();
    private Coordinator C => f.C;
    private readonly string view;

    public AssistTests()
    {
        f.Clock = DateTimeOffset.UtcNow;
        C.DetectClaude();
        var account = C.AddAccount(AccountKind.Subscription, "Writer").Id!;
        var folder = Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "work")).FullName;
        var project = C.ClaimProject(folder, account).ProjectId!;
        C.Projects[project].MonitoringEnabled = false;
        C.SaveProject(C.Projects[project]);
        f.NewMission(account, folder);
        view = C.Workspace(account).Tabs.Single().ViewId;
    }

    public void Dispose() => f.Dispose();

    private static string[] Texts(OpResult r) => ((System.Collections.IEnumerable)r.Data!).Cast<object>().Select(x => (string)x.GetType().GetProperty("text")!.GetValue(x)!).ToArray();

    [Fact]
    public void PhraseBookKeepsSentencesAndPairsAndSkipsCommandsAndSecrets()
    {
        var book = new PhraseBook();
        book.Learn("Run the tests and fix any failures. Then update the changelog.", 1);
        book.Learn("run the tests and fix any failures.\nThen update the changelog.", 2);
        book.Learn("/model opus please now", 3);
        book.Learn("Use the key abcdefghijklmnopqrstuvwxyz0123456789ABCD now.", 4);
        book.Learn("Ok then.", 5);
        var repeated = book.Repeated.Select(e => e.Text).ToList();
        Assert.Contains("run the tests and fix any failures.", repeated);
        Assert.Contains("Then update the changelog.", repeated);
        Assert.Contains("run the tests and fix any failures. Then update the changelog.", repeated);
        Assert.DoesNotContain(book.Entries, e => e.Text.Contains("model") || e.Text.Contains("abcdefghij") || e.Text == "Ok then.");
    }

    [Fact]
    public void PhraseBookStaysWithinItsLimit()
    {
        var book = new PhraseBook();
        for (var i = 0; i < PhraseBook.MaxEntries + 50; i++) book.Learn($"Please check item number {i} today.", i);
        Assert.Equal(PhraseBook.MaxEntries, book.Entries.Count);
    }

    [Fact]
    public void SentMessagesTeachRepeatedSentencesOnlyWhenLearningIsOn()
    {
        Assert.True(C.Submit(view, 0, "Run the tests and fix any failures.", null).Ok);
        Assert.Empty(Texts(C.Phrases()));
        Assert.True(C.Submit(view, 0, "Please run the tests and fix any failures. Thanks a lot.", null).Ok);
        Assert.True(C.Submit(view, 0, "Run the tests and fix any failures.", null).Ok);
        Assert.Equal(["Run the tests and fix any failures."], Texts(C.Phrases()));
        var raw = C.Db.Get<string[]>("phrases", C.ActiveAccountId!)![0];
        Assert.DoesNotContain("fix any failures", raw);
        C.UpdateSettings(s => s.LearnPhrases = false);
        Assert.Empty(Texts(C.Phrases()));
        Assert.True(C.Submit(view, 0, "Never learn this private sentence here.", null).Ok);
        Assert.True(C.Submit(view, 0, "Never learn this private sentence here.", null).Ok);
        C.UpdateSettings(s => s.LearnPhrases = true);
        Assert.DoesNotContain("Never learn this private sentence here.", Texts(C.Phrases()));
        Assert.True(C.ForgetPhrases().Ok);
        Assert.Empty(Texts(C.Phrases()));
    }

    [Fact]
    public void RecipesStartWithDefaultsAndCanBeSavedAndDeleted()
    {
        var start = (List<Recipe>)C.Recipes().Data!;
        Assert.Equal(Coordinator.DefaultRecipes.Length, start.Count);
        var saved = C.SaveRecipe(null, "Summarize the open questions for me.");
        Assert.True(saved.Ok, saved.Message);
        Assert.False(C.SaveRecipe(null, "Summarize the open questions for me.").Ok);
        Assert.False(C.SaveRecipe(null, "  ").Ok);
        Assert.False(C.SaveRecipe(null, new string('x', Coordinator.MaxRecipeChars + 1)).Ok);
        var list = (List<Recipe>)C.Recipes().Data!;
        Assert.Contains(list, r => r.Id == saved.Id && r.Label == "Summarize the open questions for me.");
        Assert.True(C.DeleteRecipe("tests").Ok);
        Assert.True(C.DeleteRecipe(saved.Id!).Ok);
        Assert.False(C.DeleteRecipe(saved.Id!).Ok);
        Assert.DoesNotContain((List<Recipe>)C.Recipes().Data!, r => r.Id == "tests");
        Assert.DoesNotContain("Summarize", C.Db.Get<string[]>("recipes", C.ActiveAccountId!)![0]);
    }

    [Fact]
    public void AssistSettingsAreOnByDefaultAndResetWithTheirSections()
    {
        Assert.True(new AppSettings().LearnPhrases);
        Assert.True(new AppSettings().GrammarCheck);
        C.UpdateSettings(s => { s.LearnPhrases = false; s.GrammarCheck = false; });
        Assert.True(C.ResetGroup("Appearance").Ok);
        Assert.True(C.Settings.LearnPhrases);
        Assert.False(C.Settings.GrammarCheck);
        Assert.True(C.ResetGroup("Spelling").Ok);
        Assert.True(C.Settings.GrammarCheck);
        Assert.True(Coordinator.Editable("GrammarCheck") && Coordinator.Editable("LearnPhrases"));
    }
}
