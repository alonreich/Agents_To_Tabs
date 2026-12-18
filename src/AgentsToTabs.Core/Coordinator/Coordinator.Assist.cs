using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed class Recipe
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Label { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed partial class Coordinator
{
    public const int MaxRecipes = 50, MaxRecipeChars = 4000;

    public static readonly Recipe[] DefaultRecipes =
    [
        new() { Id = "tests", Label = "Run tests and fix", Text = "Run the tests and fix any failures." },
        new() { Id = "review", Label = "Review my changes", Text = "Review the uncommitted changes for bugs and explain what you find." },
        new() { Id = "changelog", Label = "Write changelog", Text = "Write the changelog lines for this change." },
        new() { Id = "explain", Label = "Explain the change", Text = "Explain what you changed, in short." },
    ];

    private T? LoadSealed<T>(string kind, string accountId) where T : class
    {
        var raw = Db.Get<string[]>(kind, accountId)?.FirstOrDefault();
        if (raw is null) return null;
        try { return Json.Deserialize<T>(U(accountId, raw)); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    private void SaveSealed<T>(string kind, string accountId, T value) => Db.Put(kind, accountId, accountId, new[] { P(accountId, Json.Serialize(value)) });

    private void LearnFromSent(string accountId, string text)
    {
        if (!Settings.LearnPhrases) return;
        try
        {
            var book = LoadSealed<PhraseBook>("phrases", accountId) ?? new PhraseBook();
            book.Learn(text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            SaveSealed("phrases", accountId, book);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { LogEvent("phrases-save-failed", accountId, null, null, new { error = e.GetType().Name }); }
    }

    public OpResult Phrases()
    {
        lock (_gate)
        {
            if (!Settings.LearnPhrases || ActiveAccountId is not { } acc) return OpResult.Success(data: Array.Empty<object>());
            var book = LoadSealed<PhraseBook>("phrases", acc) ?? new PhraseBook();
            return OpResult.Success(data: book.Repeated.Select(e => new { text = e.Text, count = e.Count }).ToArray());
        }
    }

    public OpResult ForgetPhrases()
    {
        lock (_gate)
        {
            foreach (var acc in Accounts.Keys) Db.Delete("phrases", acc);
            Changed();
            return OpResult.Success(message: "Learned phrases were forgotten.");
        }
    }

    public OpResult Recipes()
    {
        lock (_gate)
        {
            if (ActiveAccountId is not { } acc) return OpResult.Success(data: DefaultRecipes);
            return OpResult.Success(data: LoadSealed<List<Recipe>>("recipes", acc) ?? [.. DefaultRecipes]);
        }
    }

    public OpResult SaveRecipe(string? label, string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return OpResult.Fail("Type the message first.");
        if (text.Length > MaxRecipeChars) return OpResult.Fail($"A recipe can hold up to {MaxRecipeChars} characters.");
        var name = string.IsNullOrWhiteSpace(label) ? text.Split('\n')[0] : label.Trim();
        if (name.Length > 60) name = name[..57] + "…";
        lock (_gate)
        {
            if (ActiveAccountId is not { } acc) return OpResult.Fail("Add an account first.");
            var list = LoadSealed<List<Recipe>>("recipes", acc) ?? [.. DefaultRecipes];
            if (list.Any(r => r.Text == text)) return OpResult.Fail("This recipe is already saved.");
            if (list.Count >= MaxRecipes) return OpResult.Fail($"Keep up to {MaxRecipes} recipes. Delete one first.");
            var recipe = new Recipe { Label = name, Text = text };
            list.Add(recipe);
            SaveSealed("recipes", acc, list);
            return OpResult.Success(recipe.Id, "Saved as a recipe.");
        }
    }

    public OpResult DeleteRecipe(string id)
    {
        lock (_gate)
        {
            if (ActiveAccountId is not { } acc) return OpResult.Fail("Add an account first.");
            var list = LoadSealed<List<Recipe>>("recipes", acc) ?? [.. DefaultRecipes];
            if (list.RemoveAll(r => r.Id == id) == 0) return OpResult.Fail("That recipe is gone.");
            SaveSealed("recipes", acc, list);
            return OpResult.Success(message: "Recipe deleted.");
        }
    }
}
