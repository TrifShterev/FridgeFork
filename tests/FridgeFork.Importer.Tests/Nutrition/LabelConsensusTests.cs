using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>The pure consensus rules of <c>apply-label-consensus</c> (final-weight plan E2). A null label means "no answer".</summary>
public sealed class LabelConsensusTests
{
    private const LabelConfidence High = LabelConfidence.High;
    private const LabelConfidence Low = LabelConfidence.Low;

    [Theory]
    // same type: High only when both are High
    [InlineData(DishType.Cake, High, DishType.Cake, High, DishType.Cake, High)]
    [InlineData(DishType.Cake, Low, DishType.Cake, High, DishType.Cake, Low)]
    [InlineData(DishType.Cake, High, DishType.Cake, Low, DishType.Cake, Low)]
    [InlineData(DishType.Cake, Low, DishType.Cake, Low, DishType.Cake, Low)]
    // different types: the first model's type, Low
    [InlineData(DishType.Cake, High, DishType.Bread, High, DishType.Cake, Low)]
    // the pinned model has no answer (unknown or failed)
    [InlineData(DishType.Cake, High, null, null, DishType.Cake, Low)]
    // only the pinned model answered
    [InlineData(null, null, DishType.Bread, High, DishType.Bread, Low)]
    public void DishTypeOf_GivesTheAgreedLabel(
        DishType? gemma, LabelConfidence? gemmaConfidence, DishType? gpt, LabelConfidence? gptConfidence, DishType expected, LabelConfidence confidence)
    {
        var target = LabelConsensus.DishTypeOf(gemma, gemmaConfidence, gpt, gptConfidence).Target;

        (target.Value, target.Source, target.Confidence).ShouldBe((expected, LabelSource.Ai, confidence));
    }

    [Fact]
    public void DishTypeOf_NeitherModelAnswered_WritesNothing()
    {
        var target = LabelConsensus.DishTypeOf(null, null, null, null).Target;

        (target.Value, target.Source, target.Confidence).ShouldBe(((DishType?)null, (LabelSource?)null, (LabelConfidence?)null));
    }

    [Fact]
    public void YieldGroupOf_AHighAnswerOfThePinnedModel_IsWritten()
    {
        var target = LabelConsensus.YieldGroupOf(YieldGroup.Rice, High).Target;

        (target.Value, target.Source, target.Confidence).ShouldBe((YieldGroup.Rice, LabelSource.Ai, High));
    }

    [Theory]
    [InlineData(YieldGroup.Rice, Low)]
    [InlineData(YieldGroup.Rice, null)]
    [InlineData(null, High)]
    [InlineData(null, null)]
    public void YieldGroupOf_AnythingElse_WritesNothing(YieldGroup? gpt, LabelConfidence? confidence) =>
        LabelConsensus.YieldGroupOf(gpt, confidence).Target.Value.ShouldBeNull();
}
