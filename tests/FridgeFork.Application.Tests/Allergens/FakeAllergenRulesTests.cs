using FridgeFork.Application.Translation.Allergens;
using FridgeFork.Infrastructure.Ai.Fake;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>The deterministic keyword rules behind the fake allergen drafter (BG/EN/FI).</summary>
public sealed class FakeAllergenRulesTests
{
    private static string[] Codes(string name, string? en = null) => [.. FakeAllergenRules.Draft("k", name, en).Allergens];

    [Theory]
    [InlineData("мляко", "milk")]
    [InlineData("сирене", "milk")]
    [InlineData("cheese", "milk")]
    [InlineData("butter", "milk")]
    [InlineData("cream", "milk")]
    [InlineData("yogurt", "milk")]
    [InlineData("maito", "milk")]
    [InlineData("juusto", "milk")]
    public void Dairy_IsMilk(string name, string code) => Codes(name).ShouldContain(code);

    [Theory]
    [InlineData("oat milk")]
    [InlineData("soy milk")]
    [InlineData("almond milk")]
    [InlineData("coconut milk")]
    [InlineData("растително мляко")]
    public void PlantMilks_AreNotMilk(string name) => Codes(name).ShouldNotContain("milk");

    [Fact]
    public void PeanutButter_IsPeanuts_NotMilk()
    {
        var codes = Codes("peanut butter");
        codes.ShouldContain("peanuts");
        codes.ShouldNotContain("milk");
    }

    [Theory]
    [InlineData("wheat flour")]
    [InlineData("bread")]
    [InlineData("pasta")]
    [InlineData("брашно")]
    [InlineData("спагети")]
    public void WheatProducts_AreGlutenAndWheat(string name) => Codes(name).ShouldBe(["gluten", "wheat"], ignoreOrder: false);

    [Fact]
    public void GlutenFree_HasNoGluten() => Codes("БЕЗГЛУТЕНОВО брашно").ShouldNotContain("gluten");

    [Fact]
    public void Egg_IsEggs_ButEggplantIsNot()
    {
        Codes("egg").ShouldContain("eggs");
        Codes("eggplant").ShouldNotContain("eggs");
    }

    [Theory]
    [InlineData("salmon", "fish")]
    [InlineData("shrimp", "crustaceans")]
    [InlineData("mussels", "molluscs")]
    [InlineData("tofu", "soy")]
    [InlineData("tahini", "sesame")]
    [InlineData("mustard", "mustard")]
    [InlineData("celery", "celery")]
    [InlineData("wine", "sulphites")]
    [InlineData("dried apricot", "sulphites")]
    public void SingleCategoryKeywords(string name, string code) => Codes(name).ShouldContain(code);

    [Fact]
    public void GrapesAreNotSulphites() => Codes("grapes").ShouldNotContain("sulphites");

    [Theory]
    [InlineData("almond", "almond")]
    [InlineData("hazelnut", "hazelnut")]
    [InlineData("walnut", "walnut")]
    public void Nuts_AddTheirCategory(string name, string nut) => Codes(name).ShouldBe(["nuts", nut]);

    [Fact]
    public void BrazilNut_IsBrazilNut_NotWalnut()
    {
        var codes = Codes("brazil nut");
        codes.ShouldContain("brazilNut");
        codes.ShouldNotContain("walnut");
    }

    [Theory]
    [InlineData("coconut")]
    [InlineData("nutmeg")]
    [InlineData("pine nut")]
    public void NotAnnexIiNuts_HaveNoNuts(string name) => Codes(name).ShouldNotContain("nuts");

    [Fact]
    public void Tomato_IsEmpty_WithHighConfidence()
    {
        var draft = FakeAllergenRules.Draft("k", "tomato", null);

        draft.Allergens.ShouldBeEmpty();
        draft.Confidence.ShouldBe("high");
    }

    [Theory]
    [InlineData("pesto")]
    [InlineData("sausage")]
    [InlineData("bread")]
    public void VariableProducts_AreLowConfidence(string name) => FakeAllergenRules.Draft("k", name, null).Confidence.ShouldBe("low");

    [Fact]
    public void IsDeterministic_AndKeepsTheKey()
    {
        var a = FakeAllergenRules.Draft("key-1", "Cheese", "cheese");
        var b = FakeAllergenRules.Draft("key-1", "Cheese", "cheese");

        a.Allergens.ShouldBe(b.Allergens);
        a.Confidence.ShouldBe(b.Confidence);
        a.Reason.ShouldBe(b.Reason);
        a.Key.ShouldBe("key-1");
    }
}
