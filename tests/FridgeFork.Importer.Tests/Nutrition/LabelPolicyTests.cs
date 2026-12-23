using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>Who may overwrite which dish type or yield group. Pure.</summary>
public sealed class LabelPolicyTests
{
    private static Label<DishType> Of(DishType value, LabelSource source) => Label<DishType>.Of(value, source, LabelConfidence.High);

    [Theory]
    [InlineData(null)]
    [InlineData(DishType.Soup)]
    public void Rules_NeverTouchAnAdminLabel(DishType? rule)
    {
        var admin = Label<DishType>.Of(DishType.Cake, LabelSource.Admin, null);

        LabelPolicy.AfterRules(admin, rule).ShouldBe(admin);
    }

    [Fact]
    public void Rules_ReplaceAnAiLabel_OnlyWhenTheyResolve()
    {
        var ai = Label<DishType>.Of(DishType.Cake, LabelSource.Ai, LabelConfidence.Low);

        LabelPolicy.AfterRules(ai, null).ShouldBe(ai);
        LabelPolicy.AfterRules(ai, DishType.Soup).ShouldBe(Of(DishType.Soup, LabelSource.Rule));
    }

    [Fact]
    public void Rules_ClearARuleLabelTheyNoLongerGive_AndFillAnEmptyOne()
    {
        LabelPolicy.AfterRules<DishType>(Of(DishType.Cake, LabelSource.Rule), null).ShouldBe(Label<DishType>.None);
        LabelPolicy.AfterRules(Label<DishType>.None, DishType.Soup).ShouldBe(Of(DishType.Soup, LabelSource.Rule));
    }

    [Fact]
    public void Import_NeverOverwritesAnAdminLabel()
    {
        var admin = Label<DishType>.Of(DishType.Cake, LabelSource.Admin, null);

        LabelPolicy.AfterImport(admin, Label<DishType>.Of(DishType.Soup, LabelSource.Admin, null)).ShouldBe(admin);
        LabelPolicy.AfterImport(admin, Of(DishType.Soup, LabelSource.Ai)).ShouldBe(admin);
        LabelPolicy.AfterImport(Of(DishType.Soup, LabelSource.Rule), admin).ShouldBe(admin);
    }
}
