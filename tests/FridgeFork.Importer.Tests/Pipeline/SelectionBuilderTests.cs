using FridgeFork.Application.Translation;
using FridgeFork.Importer.Mapping;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;

namespace FridgeFork.Importer.Tests.Pipeline;

public sealed class SelectionBuilderTests
{
    private const string Main = ClassificationVocabulary.Course.Main;
    private const string Starter = ClassificationVocabulary.Course.Starter;
    private const string Dessert = ClassificationVocabulary.Course.Dessert;
    private const string Side = ClassificationVocabulary.Course.Side;

    private sealed class World
    {
        private int _next = 1;

        public List<MappedRecipe> Recipes { get; } = [];

        public Dictionary<string, ClassifiedRecipe> Classified { get; } = new(StringComparer.Ordinal);

        public MappedRecipe Add(string course, string cuisine, IReadOnlyList<string>? products = null)
        {
            var id = _next++;
            var recipe = Make.Recipe(id, products ?? [$"unique-{id}"]);
            Recipes.Add(recipe);
            Classified[recipe.ExternalId] = new ClassifiedRecipe(recipe.ExternalId, course, cuisine, "Easy");
            return recipe;
        }

        public void AddMany(int count, string course, string cuisine)
        {
            for (var i = 0; i < count; i++)
            {
                Add(course, cuisine);
            }
        }

        public SelectionResult Build(
            int count,
            IReadOnlyCollection<string>? keep = null,
            ISet<string>? dead = null,
            bool topUp = false,
            IEnumerable<MappedRecipe>? order = null) =>
            SelectionBuilder.Build(
                Make.Catalogue((order ?? Recipes).ToArray()),
                Classified,
                Recipes.Select(r => r.ExternalId).ToList(),
                count,
                keep ?? [],
                dead ?? new HashSet<string>(),
                topUp);

        public int CountOf(SelectionResult result, string? course = null, string? cuisine = null) =>
            result.File.Keys.Count(k =>
                (course is null || Classified[k].Course == course) && (cuisine is null || Classified[k].Cuisine == cuisine));
    }

    // ---------------------------------------------------------------- Allocate

    [Theory]
    [InlineData(10, new[] { 100, 100 }, new[] { 1.0, 1.0 }, 0, new[] { 5, 5 })]
    [InlineData(10, new[] { 3, 100 }, new[] { 1.0, 1.0 }, 0, new[] { 3, 7 })]
    [InlineData(100, new[] { 3, 4 }, new[] { 1.0, 1.0 }, 0, new[] { 3, 4 })]
    [InlineData(100, new[] { 10000, 100 }, new[] { 100.0, 10.0 }, 0, new[] { 91, 9 })]
    [InlineData(0, new[] { 5, 5 }, new[] { 1.0, 1.0 }, 0, new[] { 0, 0 })]
    [InlineData(10, new[] { 0, 0 }, new[] { 1.0, 1.0 }, 0, new[] { 0, 0 })]
    public void Allocate_SplitsByWeight_NeverAboveCapacity(int total, int[] capacity, double[] weight, int floor, int[] expected)
    {
        SelectionBuilder.Allocate(total, capacity, weight, floor).ShouldBe(expected);
    }

    [Fact]
    public void Allocate_GivesEveryBucketItsFloorAndTheLeftoversToTheHeaviest()
    {
        var alloc = SelectionBuilder.Allocate(10, [100, 100, 100], [1, 1, 1], floor: 2);

        alloc.Sum().ShouldBe(10);
        alloc.ShouldAllBe(a => a >= 2);
        alloc[0].ShouldBeGreaterThanOrEqualTo(alloc[1]);
    }

    [Fact]
    public void Allocate_FloorNeverExceedsABucketsCapacity()
    {
        var alloc = SelectionBuilder.Allocate(20, [2, 100], [1, 1], floor: 5);

        alloc[0].ShouldBe(2);
        alloc.Sum().ShouldBe(20);
    }

    // ---------------------------------------------------------------- Build

    [Fact]
    public void Build_SplitsTheCountByCourseShare_40_30_25_5()
    {
        var world = new World();
        foreach (var course in new[] { Main, Starter, Dessert, Side })
        {
            world.AddMany(300, course, "Bulgarian");
        }

        var result = world.Build(100);

        world.CountOf(result, Main).ShouldBe(40);
        world.CountOf(result, Starter).ShouldBe(30);
        world.CountOf(result, Dessert).ShouldBe(25);
        world.CountOf(result, Side).ShouldBe(5);
        result.File.Keys.Count.ShouldBe(100);
        result.File.Keys.Distinct().Count().ShouldBe(100);
    }

    [Fact]
    public void Build_BalancesCuisinesBySquareRootWeights_NotProportionally()
    {
        var world = new World();
        world.AddMany(900, Main, "Bulgarian");
        world.AddMany(100, Main, "Italian");

        var result = world.Build(40);

        var big = world.CountOf(result, cuisine: "Bulgarian");
        var small = world.CountOf(result, cuisine: "Italian");
        (big + small).ShouldBe(40);
        small.ShouldBeGreaterThan(4); // proportional would give 4
        big.ShouldBeGreaterThan(small);
        big.ShouldBeLessThan(9 * small); // linear weights would be exactly 9:1
    }

    [Fact]
    public void Build_GivesASmallCuisineItsFloorOfFive()
    {
        var world = new World();
        world.AddMany(2000, Main, "Bulgarian");
        world.AddMany(8, Main, "Greek");

        var result = world.Build(100);

        world.CountOf(result, cuisine: "Greek").ShouldBeGreaterThanOrEqualTo(5);
        result.File.Keys.Count.ShouldBe(100);
    }

    [Fact]
    public void Build_WhenACellIsShort_TakesItsWholeCapacityAndFillsTheRestElsewhere()
    {
        var world = new World();
        world.AddMany(10, Main, "Bulgarian");
        world.AddMany(100, Starter, "Bulgarian");

        var result = world.Build(50);

        world.CountOf(result, Main).ShouldBe(10);
        world.CountOf(result, Starter).ShouldBe(40);
        result.File.Keys.Count.ShouldBe(50);
    }

    [Fact]
    public void Build_WhenThePoolIsSmallerThanTheCount_SelectsEverythingOnce()
    {
        var world = new World();
        world.AddMany(7, Main, "Bulgarian");
        world.AddMany(3, Dessert, "French");

        var result = world.Build(100);

        result.File.Keys.Count.ShouldBe(10);
        result.File.Keys.ShouldBe(world.Recipes.Select(r => r.ExternalId), ignoreOrder: true);
    }

    [Fact]
    public void Build_IsDeterministic_RegardlessOfInputOrder()
    {
        var world = new World();
        world.AddMany(60, Main, "Bulgarian");
        world.AddMany(40, Main, "Italian");
        world.AddMany(50, Dessert, "French");

        var first = world.Build(40);
        var second = world.Build(40);
        var shuffled = world.Build(40, order: world.Recipes.OrderByDescending(r => r.SourceId));

        second.File.Keys.ShouldBe(first.File.Keys);
        shuffled.File.Keys.ShouldBe(first.File.Keys);
        second.Report.ShouldBe(first.Report);
    }

    [Fact]
    public void Build_PrefersRecipesThatUseCommonProducts()
    {
        var world = new World();
        for (var i = 0; i < 10; i++)
        {
            world.Add(Main, "Bulgarian", ["salt", "oil"]);
        }

        for (var i = 0; i < 4; i++)
        {
            world.Add(Main, "Bulgarian"); // a product used by nobody else
        }

        var result = world.Build(10);

        result.File.Keys.ShouldBe(world.Recipes.Take(10).Select(r => r.ExternalId), ignoreOrder: true);
    }

    [Fact]
    public void Build_LeavesOutDeadKeysAndUnclassifiedRecipes()
    {
        var world = new World();
        world.AddMany(10, Main, "Bulgarian");
        var dead = world.Recipes[0].ExternalId;
        var unclassified = world.Recipes[1].ExternalId;
        world.Classified.Remove(unclassified);

        var result = world.Build(100, dead: new HashSet<string> { dead });

        result.File.Keys.ShouldNotContain(dead);
        result.File.Keys.ShouldNotContain(unclassified);
        result.File.Keys.Count.ShouldBe(8);
    }

    [Fact]
    public void Build_OrdersTheSelectionBySourceId()
    {
        var world = new World();
        world.AddMany(30, Main, "Bulgarian");

        var result = world.Build(10);

        result.File.Keys.Select(int.Parse).ShouldBe(result.File.Keys.Select(int.Parse).Order());
    }

    [Fact]
    public void Build_ReportHoldsCountsOnly_NoRecipeText()
    {
        var world = new World();
        world.AddMany(20, Main, "Bulgarian");

        var result = world.Build(10);

        result.Report.ShouldContain("Launch selection");
        result.Report.ShouldNotContain("ORIGINAL-TITLE");
        result.Report.ShouldNotContain("ORIGINAL-STEP");
    }

    // ---------------------------------------------------------------- --top-up

    [Fact]
    public void TopUp_KeepsThePreviousSelection_AndAddsToReachTheNewCount()
    {
        var world = new World();
        world.AddMany(100, Main, "Bulgarian");
        world.AddMany(100, Starter, "Italian");
        var previous = world.Build(20);

        var topped = world.Build(40, keep: previous.File.Keys, topUp: true);

        topped.File.Keys.Count.ShouldBe(40);
        previous.File.Keys.ShouldAllBe(k => topped.File.Keys.Contains(k));
    }

    [Fact]
    public void TopUp_KeepsEvenLowRankedPreviousKeys()
    {
        var world = new World();
        for (var i = 0; i < 10; i++)
        {
            world.Add(Main, "Bulgarian", ["salt", "oil"]);
        }

        var lonely = world.Add(Main, "Bulgarian"); // would never win on commonness

        var result = world.Build(10, keep: [lonely.ExternalId], topUp: true);

        result.File.Keys.ShouldContain(lonely.ExternalId);
        result.File.Keys.Count.ShouldBe(10);
    }

    [Fact]
    public void TopUp_ExcludesPermanentlyDeadKeys_EvenIfPreviouslySelected()
    {
        var world = new World();
        world.AddMany(30, Main, "Bulgarian");
        var previous = world.Build(10);
        var dead = previous.File.Keys[0];

        var result = world.Build(10, keep: previous.File.Keys, dead: new HashSet<string> { dead }, topUp: true);

        result.File.Keys.ShouldNotContain(dead);
        result.File.Keys.Count.ShouldBe(10);
        previous.File.Keys.Where(k => k != dead).ShouldAllBe(k => result.File.Keys.Contains(k));
    }

    [Fact]
    public void WithoutTopUp_TheKeepListIsIgnored()
    {
        var world = new World();
        for (var i = 0; i < 10; i++)
        {
            world.Add(Main, "Bulgarian", ["salt", "oil"]);
        }

        var lonely = world.Add(Main, "Bulgarian");

        var result = world.Build(10, keep: [lonely.ExternalId], topUp: false);

        result.File.Keys.ShouldNotContain(lonely.ExternalId);
    }
}
