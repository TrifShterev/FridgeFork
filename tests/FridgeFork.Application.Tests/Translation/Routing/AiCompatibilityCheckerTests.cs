using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Tests.Translation.Routing;

/// <summary>One test per issue code of the pure compatibility rules, plus the clean cases.</summary>
public sealed class AiCompatibilityCheckerTests
{
    private static AiModelConfig Model(
        string slug,
        bool enabled = true,
        int? context = 200_000,
        string[]? modalities = null,
        string[]? parameters = null,
        bool batchCapable = false) =>
        new(
            Guid.NewGuid(), "OpenRouter", slug, slug, enabled, AiModelSource.Added, context,
            modalities ?? ["text"],
            parameters ?? ["structured_outputs", "temperature"],
            null, null, null, null, batchCapable, true, false, DateTimeOffset.UnixEpoch, null, []);

    private static IReadOnlyList<AiCompatibilityIssue> Check(
        string feature,
        AiModelConfig primary,
        AiModelConfig? fallback = null,
        bool enabled = true,
        bool structured = true) =>
        AiCompatibilityChecker.Check(new AiCompatibilityInput(feature, enabled, primary, fallback, structured));

    private static void ShouldHave(IReadOnlyList<AiCompatibilityIssue> issues, string code, AiIssueSeverity severity = AiIssueSeverity.Error, string? role = null)
    {
        var found = issues.FirstOrDefault(issue => issue.Code == code && (role is null || issue.Role == role));
        found.ShouldNotBeNull($"expected '{code}' in [{string.Join(", ", issues.Select(i => i.Code))}]");
        found.Severity.ShouldBe(severity);
    }

    [Fact]
    public void ACompatibleSyncAssignment_HasNoIssues()
    {
        var issues = Check(AiFeatureKeys.TranslateRecipes, Model("a/primary"), Model("a/fallback"));

        issues.ShouldBeEmpty();
        AiCompatibilityChecker.IsCompatible(issues).ShouldBeTrue();
    }

    [Fact]
    public void ACompatibleBatchAssignment_HasNoIssues()
    {
        var issues = Check(AiFeatureKeys.BulkTranslate, Model("a/bulk:batch", batchCapable: true), Model("a/sync"));

        issues.ShouldBeEmpty();
    }

    [Fact]
    public void FeatureUnknown()
    {
        var issues = Check("not-a-feature", Model("a/b"));

        ShouldHave(issues, AiCompatibilityCodes.FeatureUnknown);
        AiCompatibilityChecker.IsCompatible(issues).ShouldBeFalse();
    }

    [Fact]
    public void FeatureNotBuilt_WhenEnablingWebSearch_ButNotWhenLeftDisabled()
    {
        ShouldHave(Check(AiFeatureKeys.WebRecipeSearch, Model("a/b"), enabled: true), AiCompatibilityCodes.FeatureNotBuilt);
        Check(AiFeatureKeys.WebRecipeSearch, Model("a/b"), enabled: false).ShouldBeEmpty();
    }

    [Fact]
    public void SyncBatchSlug_ForPrimaryAndFallback()
    {
        ShouldHave(Check(AiFeatureKeys.TranslateRecipes, Model("a/b:batch")), AiCompatibilityCodes.SyncBatchSlug, role: "primary");
        ShouldHave(Check(AiFeatureKeys.TranslateRecipes, Model("a/b"), Model("a/c:batch")), AiCompatibilityCodes.SyncBatchSlug, role: "fallback");
    }

    [Fact]
    public void BatchPrimaryNotBatchId()
    {
        ShouldHave(Check(AiFeatureKeys.BulkTranslate, Model("a/plain", batchCapable: true)), AiCompatibilityCodes.BatchPrimaryNotBatchId);
    }

    [Fact]
    public void BatchPrimaryNotCapable()
    {
        ShouldHave(Check(AiFeatureKeys.BulkShopHints, Model("a/b:batch", batchCapable: false)), AiCompatibilityCodes.BatchPrimaryNotCapable);
    }

    [Fact]
    public void BatchFallbackBatchSlug()
    {
        ShouldHave(
            Check(AiFeatureKeys.BulkTranslate, Model("a/b:batch", batchCapable: true), Model("a/c:batch", batchCapable: true)),
            AiCompatibilityCodes.BatchFallbackBatchSlug,
            role: "fallback");
    }

    [Fact]
    public void ImageInputRequired_ForVision()
    {
        ShouldHave(Check(AiFeatureKeys.DetectFridgeProducts, Model("a/text-only", modalities: ["text"])), AiCompatibilityCodes.ImageInputRequired);
        Check(AiFeatureKeys.DetectFridgeProducts, Model("a/vision", modalities: ["text", "image"])).ShouldBeEmpty();
    }

    [Fact]
    public void StructuredOutputsUnsupported_OnlyWhenStructuredOutputsAreOn()
    {
        var model = Model("a/b", parameters: ["temperature"]);

        ShouldHave(Check(AiFeatureKeys.TranslateRecipes, model, structured: true), AiCompatibilityCodes.StructuredOutputsUnsupported);
        Check(AiFeatureKeys.TranslateRecipes, model, structured: false).ShouldBeEmpty();
        Check(AiFeatureKeys.TranslateRecipes, Model("a/b", parameters: ["response_format"]), structured: true).ShouldBeEmpty();
    }

    [Fact]
    public void ContextTooShort()
    {
        ShouldHave(Check(AiFeatureKeys.TranslateRecipes, Model("a/b", context: 8_000)), AiCompatibilityCodes.ContextTooShort);
    }

    [Fact]
    public void ModelDisabled_ForPrimaryAndFallback()
    {
        ShouldHave(Check(AiFeatureKeys.ClassifyProducts, Model("a/b", enabled: false)), AiCompatibilityCodes.ModelDisabled, role: "primary");
        ShouldHave(Check(AiFeatureKeys.ClassifyProducts, Model("a/b"), Model("a/c", enabled: false)), AiCompatibilityCodes.ModelDisabled, role: "fallback");
    }

    [Fact]
    public void SamePrimaryAndFallback_IgnoresCase()
    {
        ShouldHave(Check(AiFeatureKeys.ClassifyProducts, Model("a/b"), Model("A/B")), AiCompatibilityCodes.SamePrimaryAndFallback);
    }

    [Fact]
    public void CapabilitiesUnknown_IsAWarningThatDoesNotBlock()
    {
        var unknownModalities = Model("a/b", modalities: []);
        var issues = Check(AiFeatureKeys.DetectFridgeProducts, unknownModalities);

        ShouldHave(issues, AiCompatibilityCodes.CapabilitiesUnknown, AiIssueSeverity.Warning);
        AiCompatibilityChecker.IsCompatible(issues).ShouldBeTrue();

        var unknownParameters = Check(AiFeatureKeys.TranslateRecipes, Model("a/b", parameters: []));
        ShouldHave(unknownParameters, AiCompatibilityCodes.CapabilitiesUnknown, AiIssueSeverity.Warning);
        AiCompatibilityChecker.IsCompatible(unknownParameters).ShouldBeTrue();
    }

    [Theory]
    [InlineData("a/b:batch", true)]
    [InlineData("a/b:BATCH", true)]
    [InlineData("a/b", false)]
    [InlineData("a/batch", false)]
    public void IsBatchSlug(string slug, bool expected) => AiCompatibilityChecker.IsBatchSlug(slug).ShouldBe(expected);
}
