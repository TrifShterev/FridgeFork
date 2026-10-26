using FridgeFork.Application.Translation;
using static FridgeFork.Application.Tests.Translation.RewriteTestData;

namespace FridgeFork.Application.Tests.Translation;

public sealed class AiBatchPlannerRewriteTests
{
    private static RecipeRewriteSource[] Recipes(int count, int stepCharacters = 10) =>
        Enumerable.Range(0, count).Select(i => Simple($"k{i}", stepCharacters)).ToArray();

    [Fact]
    public void NoRecipes_NoBatches() =>
        AiBatchPlanner.PlanRecipeRewrite([]).ShouldBeEmpty();

    [Theory]
    [InlineData(1, new[] { 1 })]
    [InlineData(20, new[] { 20 })]
    [InlineData(50, new[] { 50 })]
    [InlineData(51, new[] { 26, 25 })]
    [InlineData(100, new[] { 50, 50 })]
    [InlineData(101, new[] { 34, 34, 33 })]
    [InlineData(150, new[] { 50, 50, 50 })]
    [InlineData(151, new[] { 38, 38, 38, 37 })]
    public void Batches_AreBalanced(int count, int[] expectedSizes)
    {
        var batches = AiBatchPlanner.PlanRecipeRewrite(Recipes(count));

        batches.Select(b => b.Count).ShouldBe(expectedSizes);
    }

    [Fact]
    public void EveryRecipeLandsInExactlyOneBatch_InInputOrder()
    {
        var recipes = Recipes(101);

        var batches = AiBatchPlanner.PlanRecipeRewrite(recipes);

        batches.SelectMany(b => b).Select(r => r.Key).ShouldBe(recipes.Select(r => r.Key));
    }

    [Fact]
    public void Batches_RespectTheBatchSizeCap()
    {
        var batches = AiBatchPlanner.PlanRecipeRewrite(Recipes(333));

        batches.ShouldAllBe(b => b.Count <= RewriteLimits.MaxBatchRecipes);
    }

    [Fact]
    public void WithMoreThanTwentyRecipesAndNoCharacterPressure_NoBatchIsBelowTwenty()
    {
        for (var count = 20; count <= 400; count++)
        {
            AiBatchPlanner.PlanRecipeRewrite(Recipes(count)).ShouldAllBe(b => b.Count >= TranslationLimits.MinBatchRecipes, $"count {count}");
        }
    }

    [Fact]
    public void Batches_RespectTheCharacterCap()
    {
        // 10 recipes of 10,000 characters each: at most four fit in 40,000.
        var recipes = Recipes(10, stepCharacters: 9_999);
        recipes.ShouldAllBe(r => RecipeRewriter.CharacterCount(r) == 10_000);

        var batches = AiBatchPlanner.PlanRecipeRewrite(recipes);

        batches.ShouldAllBe(b => b.Sum(RecipeRewriter.CharacterCount) <= RewriteLimits.MaxBatchSourceCharacters);
        batches.Select(b => b.Count).ShouldBe([4, 4, 2]);
        batches.SelectMany(b => b).Select(r => r.Key).ShouldBe(recipes.Select(r => r.Key));
    }

    [Fact]
    public void ARecipeBiggerThanTheCharacterCap_GetsItsOwnBatch()
    {
        var recipes = new[]
        {
            Simple("small-1", 100),
            Simple("huge", RewriteLimits.MaxBatchSourceCharacters + 1_000),
            Simple("small-2", 100),
        };

        var batches = AiBatchPlanner.PlanRecipeRewrite(recipes);

        batches.Select(b => b.Select(r => r.Key).ToArray()).ShouldBe([["small-1"], ["huge"], ["small-2"]]);
    }

    [Fact]
    public void CustomCaps_AreHonoured()
    {
        var batches = AiBatchPlanner.PlanRecipeRewrite(Recipes(10, 99), maxBatchSize: 3, maxBatchCharacters: 250);

        batches.ShouldAllBe(b => b.Count <= 3 && b.Sum(RecipeRewriter.CharacterCount) <= 250);
        batches.Sum(b => b.Count).ShouldBe(10);
    }
}
