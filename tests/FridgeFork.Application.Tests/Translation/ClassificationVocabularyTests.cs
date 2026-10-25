using FridgeFork.Application.Translation;
using FridgeFork.Domain.Catalogue;
using DomainCourse = FridgeFork.Domain.Recipes.Course;
using DomainDifficulty = FridgeFork.Domain.Recipes.Difficulty;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>The importer maps classifier codes to Domain enums by name, so the lists must match 1:1.</summary>
public sealed class ClassificationVocabularyTests
{
    [Fact]
    public void Course_MatchesTheDomainEnum() =>
        ClassificationVocabulary.Course.All.ShouldBe(Enum.GetNames<DomainCourse>(), ignoreOrder: true);

    [Fact]
    public void Difficulty_MatchesTheDomainEnum() =>
        ClassificationVocabulary.Difficulty.All.ShouldBe(Enum.GetNames<DomainDifficulty>(), ignoreOrder: true);

    [Fact]
    public void ProductCategory_MatchesTheDomainEnum_WithoutUnclassified()
    {
        Enum.GetNames<ProductCategory>().ShouldContain(nameof(ProductCategory.Unclassified));

        ClassificationVocabulary.ProductCategory.All.ShouldNotContain(nameof(ProductCategory.Unclassified));
        ClassificationVocabulary.ProductCategory.All.ShouldBe(
            Enum.GetNames<ProductCategory>().Where(name => name != nameof(ProductCategory.Unclassified)),
            ignoreOrder: true);
    }

    [Fact]
    public void EveryCode_ParsesToItsDomainEnum()
    {
        ClassificationVocabulary.Course.All.ShouldAllBe(code => Enum.GetNames<DomainCourse>().Contains(code));
        ClassificationVocabulary.Difficulty.All.ShouldAllBe(code => Enum.GetNames<DomainDifficulty>().Contains(code));
        ClassificationVocabulary.ProductCategory.All.ShouldAllBe(code => Enum.GetNames<ProductCategory>().Contains(code));
    }

    [Fact]
    public void Lists_HaveNoDuplicates()
    {
        ClassificationVocabulary.Course.All.ShouldBeUnique();
        ClassificationVocabulary.Difficulty.All.ShouldBeUnique();
        ClassificationVocabulary.ProductCategory.All.ShouldBeUnique();
        ClassificationVocabulary.Cuisine.All.ShouldBeUnique();
    }

    [Fact]
    public void Cuisine_StoredCodes_AreLowerCase_AndFitTheColumn()
    {
        ClassificationVocabulary.Cuisine.All.ShouldNotBeEmpty();
        ClassificationVocabulary.Cuisine.All.ShouldContain(ClassificationVocabulary.Cuisine.International);

        foreach (var code in ClassificationVocabulary.Cuisine.All)
        {
            var stored = ClassificationVocabulary.Cuisine.ToStoredCode(code);

            stored.Length.ShouldBeLessThanOrEqualTo(40, code);
            stored.ShouldBe(stored.ToLowerInvariant(), code);
            stored.ShouldNotBeNullOrWhiteSpace();
        }
    }

    [Fact]
    public void Cuisine_StoredCodes_AreDistinct() =>
        ClassificationVocabulary.Cuisine.All.Select(ClassificationVocabulary.Cuisine.ToStoredCode).ShouldBeUnique();

    [Theory]
    [InlineData("CentralEuropean", "centraleuropean")]
    [InlineData("Bulgarian", "bulgarian")]
    public void Cuisine_ToStoredCode_LowerCases(string code, string expected) =>
        ClassificationVocabulary.Cuisine.ToStoredCode(code).ShouldBe(expected);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Cuisine_ToStoredCode_RejectsBlank(string code) =>
        Should.Throw<ArgumentException>(() => ClassificationVocabulary.Cuisine.ToStoredCode(code));
}

internal static class ShouldlyUniqueExtensions
{
    public static void ShouldBeUnique<T>(this IEnumerable<T> items)
    {
        var list = items.ToList();
        list.Distinct().Count().ShouldBe(list.Count);
    }
}
