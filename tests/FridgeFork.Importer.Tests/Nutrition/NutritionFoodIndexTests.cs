using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>The in-memory food index (now in Infrastructure): ranking, usability, the dish rule and the source rules.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class NutritionFoodIndexTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static FoodSearchNames En(string name, params string[] synonyms) =>
        new([], [], [name], synonyms, [], []);

    private async Task<NutritionFoodIndex> IndexAsync(Func<Dictionary<string, NutritionSource>, FoodNutrition[]> foods)
    {
        await using var db = database.CreateDbContext();
        var sources = await SourcesAsync(db, Token);
        db.FoodNutrition.AddRange(foods(sources));
        await db.SaveChangesAsync(Token);
        return await NutritionFoodIndex.LoadAsync(db, Token);
    }

    private static string[] Ids(NutritionFoodIndex index, List<FoodCandidate> ranked) =>
        [.. ranked.Select(c => index.Foods[c.FoodIndex].SourceFoodId)];

    [Fact]
    public async Task Ranking_ExactThenSynonymThenAllTokensThenHead()
    {
        var index = await IndexAsync(s =>
        [
            Food(s["fineli"], "exact", en: "Pepper, red"),
            Food(s["fineli"], "syn", en: "Capsicum"),
            Food(s["fineli"], "tokens", en: "Red pepper, sweet, raw"),
            Food(s["fineli"], "head", en: "Pepper, black"),
        ]);

        var exact = index.Search(En("red pepper", "capsicum"));

        // "Pepper, red" is stemmed/ordered as [pepper red]; "red pepper" is [red pepper]: not an exact key, so AllTokens.
        exact.Select(c => (index.Foods[c.FoodIndex].SourceFoodId, c.Tier)).ShouldBe(
        [
            ("syn", MatchTier.Synonym),
            ("exact", MatchTier.AllTokens),
            ("tokens", MatchTier.AllTokens),
            ("head", MatchTier.Head),
        ]);
        exact[0].BaseScore.ShouldBe(95);
        exact[^1].BaseScore.ShouldBe(45);
    }

    [Fact]
    public async Task ExactName_StemsPluralsAndStripsPlainSegments()
    {
        var index = await IndexAsync(s =>
        [
            Food(s["usda-sr"], "u1", en: "Tomatoes, raw"),
            Food(s["fineli"], "f1", en: "Tomato"),
        ]);

        var ranked = index.Search(En("Tomato"));

        ranked.Select(c => c.Tier).ShouldAllBe(t => t == MatchTier.Exact);
        Ids(index, ranked).ShouldBe(["f1", "u1"]);
        ranked.Select(c => c.BaseScore).ShouldAllBe(score => score == 100);
        ranked[0].Rank.ShouldBeGreaterThan(ranked[1].Rank);
    }

    [Fact]
    public async Task DishRule_ADishIsDroppedWhenAPlainFoodScores_ButKeptWhenItIsAllThereIs()
    {
        var index = await IndexAsync(s =>
        [
            Food(s["fineli"], "plain", en: "Apple"),
            Food(s["fineli"], "pie", en: "Apple pie", dish: true),
            Food(s["fineli"], "stew", en: "Beef stew", dish: true),
        ]);

        Ids(index, index.Search(En("apple"))).ShouldBe(["plain"]);
        Ids(index, index.Search(En("stew"))).ShouldBe(["stew"]);
    }

    [Fact]
    public async Task FlaggedRetiredAndNoEnergyFoods_AreNeverOffered()
    {
        var index = await IndexAsync(s =>
        [
            Food(s["fineli"], "ok", en: "Banana"),
            Food(s["fineli"], "retired", en: "Banana", retired: true),
            Food(s["fineli"], "flagged", en: "Banana", flagged: true),
            Food(s["fineli"], "noenergy", en: "Banana", kcal: null),
        ]);

        index.Foods.Select(f => f.SourceFoodId).ShouldBe(["ok"]);
        Ids(index, index.Search(En("Banana"))).ShouldBe(["ok"]);
    }

    [Fact]
    public async Task ASameSourceTie_IsAmbiguous_ADifferentSourceTie_IsNot()
    {
        var index = await IndexAsync(s =>
        [
            Food(s["fineli"], "m1", en: "Milk"),
            Food(s["fineli"], "m2", en: "Milk"),
            Food(s["fineli"], "b1", en: "Butter"),
            Food(s["usda-sr"], "b2", en: "Butter"),
            Food(s["fineli"], "c1", en: "Cheese"),
        ]);

        index.IsUnambiguousExact(index.Search(En("Milk"))).ShouldBeFalse();
        index.IsUnambiguousExact(index.Search(En("Butter"))).ShouldBeTrue();
        index.IsUnambiguousExact(index.Search(En("Cheese"))).ShouldBeTrue();
        index.IsUnambiguousExact([]).ShouldBeFalse();
    }

    [Fact]
    public async Task ADishCanNeverBeAnUnambiguousExact()
    {
        var index = await IndexAsync(s => [Food(s["fineli"], "d", en: "Lasagne", dish: true)]);

        index.IsUnambiguousExact(index.Search(En("Lasagne"))).ShouldBeFalse();
    }

    [Fact]
    public async Task Bulgarian_MatchesNcphaBulgarianNames_AndNcphaEnglishNamesAreNotIndexed()
    {
        var index = await IndexAsync(s =>
        [
            Food(s["ncpha"], "n1", en: "Milk", bg: "Мляко"),
            Food(s["fineli"], "f1", en: "Milk"),
        ]);

        Ids(index, index.Search(new FoodSearchNames(["Мляко"], [], [], [], [], []))).ShouldBe(["n1"]);
        Ids(index, index.Search(En("Milk"))).ShouldBe(["f1"]);
    }

    [Fact]
    public async Task EmptyNames_GiveNoCandidates_AndMaxIsRespected()
    {
        var index = await IndexAsync(s => [.. Enumerable.Range(1, 12).Select(i => Food(s["fineli"], "x" + i, en: "Nut, type " + i))]);

        index.Search(new FoodSearchNames([], [], [], [], [], [])).ShouldBeEmpty();
        index.Search(En("nut")).Count.ShouldBe(8);
        index.Search(En("nut"), max: 3).Count.ShouldBe(3);
    }

    [Fact]
    public void FoodSearchNames_From_SplitsByLanguage_SkipsBlankNames_KeepsSynonyms()
    {
        var names = FoodSearchNames.From(
        [
            (Language.Bg, "домат", (IReadOnlyList<string>)["чери"]),
            (Language.En, "tomato", ["cherry tomato", " "]),
            (Language.En, " ", ["plum"]),
            (Language.Fi, "tomaatti", []),
        ]);

        names.Bg.ShouldBe(["домат"]);
        names.BgSynonyms.ShouldBe(["чери"]);
        names.En.ShouldBe(["tomato"]);
        names.EnSynonyms.ShouldBe(["cherry tomato", "plum"]);
        names.Fi.ShouldBe(["tomaatti"]);
        names.FiSynonyms.ShouldBeEmpty();
    }
}
