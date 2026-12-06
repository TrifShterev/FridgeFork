using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Admin.Ai;
using FridgeFork.Domain.Ai;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>The input rules of the SuperAdmin AI Management requests (pure validators, no host).</summary>
public sealed class AdminAiValidatorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private static readonly string RowVersion = Convert.ToBase64String([0, 0, 0, 0, 0, 0, 0, 1]);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static void ShouldFailOn(ValidationResult result, string property) =>
        result.Errors.ShouldContain(e => e.PropertyName.Contains(property, StringComparison.OrdinalIgnoreCase), $"errors: {string.Join("; ", result.Errors.Select(e => e.PropertyName + ": " + e.ErrorMessage))}");

    // Settings -------------------------------------------------------------------------------------------------------------

    private static UpdateAiSettingsRequest Settings(
        int rpm = 20, int perDay = 2_000, int retries = 4, int baseDelay = 2_000, int maxDelay = 60_000, int attempt = 180_000,
        int total = 600_000, double temperature = 0.2, int maxTokens = 32_768, int bulkTokens = 16_384) =>
        new(true, rpm, perDay, retries, baseDelay, maxDelay, attempt, total, temperature, maxTokens, bulkTokens, true);

    [Fact]
    public void Settings_TheSeededValues_AreValid() =>
        new UpdateAiSettingsRequestValidator().Validate(Settings()).IsValid.ShouldBeTrue();

    [Theory]
    [InlineData(0, nameof(UpdateAiSettingsRequest.RequestsPerMinute))]
    [InlineData(1_001, nameof(UpdateAiSettingsRequest.RequestsPerMinute))]
    public void Settings_RequestsPerMinuteRange(int rpm, string property) =>
        ShouldFailOn(new UpdateAiSettingsRequestValidator().Validate(Settings(rpm: rpm)), property);

    [Fact]
    public void Settings_EveryRangeIsChecked()
    {
        var validator = new UpdateAiSettingsRequestValidator();

        ShouldFailOn(validator.Validate(Settings(perDay: 0)), "MaxRequestsPerDay");
        ShouldFailOn(validator.Validate(Settings(perDay: 100_001)), "MaxRequestsPerDay");
        ShouldFailOn(validator.Validate(Settings(retries: 0)), "MaxRetryAttempts");
        ShouldFailOn(validator.Validate(Settings(retries: 11)), "MaxRetryAttempts");
        ShouldFailOn(validator.Validate(Settings(baseDelay: 99)), "RetryBaseDelayMs");
        ShouldFailOn(validator.Validate(Settings(attempt: 4_999)), "AttemptTimeoutMs");
        ShouldFailOn(validator.Validate(Settings(attempt: 1_800_001, total: 7_200_000)), "AttemptTimeoutMs");
        ShouldFailOn(validator.Validate(Settings(total: 7_200_001)), "TotalTimeoutMs");
        ShouldFailOn(validator.Validate(Settings(temperature: 2.01)), "Temperature");
        ShouldFailOn(validator.Validate(Settings(temperature: -0.1)), "Temperature");
        ShouldFailOn(validator.Validate(Settings(maxTokens: 255)), "MaxOutputTokens");
        ShouldFailOn(validator.Validate(Settings(bulkTokens: 262_145)), "BulkMaxOutputTokens");
    }

    [Fact]
    public void Settings_TotalMustReachTheAttemptTimeout_AndMaxDelayTheBaseDelay()
    {
        var validator = new UpdateAiSettingsRequestValidator();

        ShouldFailOn(validator.Validate(Settings(attempt: 300_000, total: 200_000)), "TotalTimeoutMs");
        ShouldFailOn(validator.Validate(Settings(baseDelay: 30_000, maxDelay: 20_000)), "MaxRetryDelayMs");
    }

    // Feature route --------------------------------------------------------------------------------------------------------

    private static UpdateAiFeatureRequest Feature(
        Guid? primary = null, Guid? fallback = null, int? attempt = null, int? total = null, int? retries = null, int? transient = null,
        double? temperature = null, int? tokens = null, string? rowVersion = null) =>
        new(true, primary ?? Guid.NewGuid(), fallback, attempt, total, retries, transient, temperature, tokens, true, false, false, rowVersion ?? RowVersion);

    [Fact]
    public void Feature_AMinimalRequest_IsValid() =>
        new UpdateAiFeatureRequestValidator().Validate(Feature()).IsValid.ShouldBeTrue();

    [Fact]
    public void Feature_TheFallbackMustDifferFromThePrimary()
    {
        var id = Guid.NewGuid();

        ShouldFailOn(new UpdateAiFeatureRequestValidator().Validate(Feature(primary: id, fallback: id)), "FallbackModelId");
        new UpdateAiFeatureRequestValidator().Validate(Feature(primary: id, fallback: Guid.NewGuid())).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Feature_EmptyIds_AreRejected()
    {
        var validator = new UpdateAiFeatureRequestValidator();

        ShouldFailOn(validator.Validate(Feature(primary: Guid.Empty)), "PrimaryModelId");
        ShouldFailOn(validator.Validate(Feature(fallback: Guid.Empty)), "FallbackModelId");
    }

    [Fact]
    public void Feature_ParameterRanges()
    {
        var validator = new UpdateAiFeatureRequestValidator();

        ShouldFailOn(validator.Validate(Feature(attempt: 1_999)), "AttemptTimeoutMs");
        ShouldFailOn(validator.Validate(Feature(attempt: 1_800_001)), "AttemptTimeoutMs");
        ShouldFailOn(validator.Validate(Feature(total: 7_200_001)), "TotalTimeoutMs");
        ShouldFailOn(validator.Validate(Feature(attempt: 30_000, total: 20_000)), "TotalTimeoutMs");
        ShouldFailOn(validator.Validate(Feature(retries: 0)), "MaxRetries");
        ShouldFailOn(validator.Validate(Feature(transient: 11)), "TransientRetries");
        ShouldFailOn(validator.Validate(Feature(temperature: 2.5)), "Temperature");
        ShouldFailOn(validator.Validate(Feature(tokens: 100)), "MaxOutputTokens");
        validator.Validate(Feature(attempt: 2_000, total: 2_000, retries: 1, transient: 10, temperature: 0, tokens: 256)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64 !!")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Feature_ARowVersionIsRequiredAndMustBeBase64(string? rowVersion)
    {
        var request = Feature() with { RowVersion = rowVersion! };

        ShouldFailOn(new UpdateAiFeatureRequestValidator().Validate(request), "RowVersion");
    }

    [Theory]
    [InlineData(AiFeatureKeys.TranslateUserRecipe, 240_001, null, "AttemptTimeoutMs")]
    [InlineData(AiFeatureKeys.TranslateUserRecipe, null, 240_001, "TotalTimeoutMs")]
    [InlineData(AiFeatureKeys.DetectFridgeProducts, null, 300_000, "TotalTimeoutMs")]
    public void Feature_AUserFacingFeatureTimeout_IsCappedAt240Seconds(string key, int? attempt, int? total, string property)
    {
        var command = new UpdateAiFeatureCommand(key, Feature(attempt: attempt, total: total));

        ShouldFailOn(new UpdateAiFeatureCommandValidator().Validate(command), property);
    }

    [Fact]
    public void Feature_ABackgroundFeatureMayExceed240Seconds_AndAUserFacingOneMayUseExactly240()
    {
        var validator = new UpdateAiFeatureCommandValidator();

        validator.Validate(new UpdateAiFeatureCommand(AiFeatureKeys.BulkTranslate, Feature(attempt: 300_000, total: 900_000))).IsValid.ShouldBeTrue();
        validator.Validate(new UpdateAiFeatureCommand(AiFeatureKeys.TranslateUserRecipe, Feature(attempt: 240_000, total: 240_000))).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Not A Key")]
    [InlineData("-leading-hyphen")]
    [InlineData("UPPER")]
    public void FeatureKey_MustBeLowerCaseWithHyphens(string key)
    {
        ShouldFailOn(new AiFeatureKeyQueryValidator().Validate(new AiFeatureKeyQuery(key)), "FeatureKey");
        ShouldFailOn(new CheckAiFeatureCommandValidator().Validate(new CheckAiFeatureCommand(key, new CheckAiFeatureRequest(true, Guid.NewGuid(), null, null))), "FeatureKey");
    }

    [Fact]
    public void FeatureKey_AnUnknownButWellFormedKey_PassesValidation() =>
        new AiFeatureKeyQueryValidator().Validate(new AiFeatureKeyQuery("some-future-feature")).IsValid.ShouldBeTrue();

    // Models ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("google/gemma-4-31b-it", true)]
    [InlineData("openai/gpt-6-luna-pro:batch", true)]
    [InlineData("vendor/model.v2-x", true)]
    [InlineData("vendor/model_x", true)]
    [InlineData("no-slash", false)]
    [InlineData("vendor/", false)]
    [InlineData("/model", false)]
    [InlineData("vendor/model name", false)]
    [InlineData("vendor/model;drop", false)]
    [InlineData("", false)]
    public void AddModel_TheSlugPattern(string slug, bool valid) =>
        new AddAiModelRequestValidator().Validate(new AddAiModelRequest(slug, null, null)).IsValid.ShouldBe(valid);

    [Fact]
    public void AddModel_TheSlugLengthIsCapped()
    {
        var slug = "vendor/" + new string('a', 150);

        ShouldFailOn(new AddAiModelRequestValidator().Validate(new AddAiModelRequest(slug, null, null)), "Slug");
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Gemma 4", true)]
    [InlineData("Line\nBreak", false)]
    public void AddModel_TheDisplayName(string name, bool valid) =>
        new AddAiModelRequestValidator().Validate(new AddAiModelRequest("vendor/model", name, null)).IsValid.ShouldBe(valid);

    [Fact]
    public void AddModel_ADisplayNameOver200Characters_IsRejected() =>
        ShouldFailOn(new AddAiModelRequestValidator().Validate(new AddAiModelRequest("vendor/model", new string('x', 201), null)), "DisplayName");

    [Fact]
    public void UpdateModel_AnEmptyPatch_IsRejected()
    {
        var result = new UpdateAiModelRequestValidator().Validate(new UpdateAiModelRequest(null, null, null, null, RowVersion));

        ShouldFailOn(result, "body");
    }

    [Theory]
    [InlineData(true, null, null, null)]
    [InlineData(null, "Name", null, null)]
    [InlineData(null, null, true, null)]
    [InlineData(null, null, null, false)]
    public void UpdateModel_AnyOneFieldIsEnough(bool? enabled, string? name, bool? temperature, bool? reasoning) =>
        new UpdateAiModelRequestValidator().Validate(new UpdateAiModelRequest(enabled, name, temperature, reasoning, RowVersion)).IsValid.ShouldBeTrue();

    [Fact]
    public void UpdateModel_NeedsARowVersion() =>
        ShouldFailOn(new UpdateAiModelRequestValidator().Validate(new UpdateAiModelRequest(true, null, null, null, "")), "RowVersion");

    [Fact]
    public void RunTest_NeedsABuiltFeatureWithACanary()
    {
        var validator = new RunAiModelTestRequestValidator();

        validator.Validate(new RunAiModelTestRequest(AiFeatureKeys.DetectFridgeProducts)).IsValid.ShouldBeTrue();
        validator.Validate(new RunAiModelTestRequest(AiFeatureKeys.BulkTranslate)).IsValid.ShouldBeTrue();
        ShouldFailOn(validator.Validate(new RunAiModelTestRequest(AiFeatureKeys.WebRecipeSearch)), "FeatureKey");
        ShouldFailOn(validator.Validate(new RunAiModelTestRequest("made-up")), "FeatureKey");
    }

    [Fact]
    public void TestList_TakeIsOneToTwoHundred()
    {
        var validator = new AiModelTestListQueryValidator();

        validator.Validate(new AiModelTestListQuery(Guid.NewGuid(), null)).IsValid.ShouldBeTrue();
        validator.Validate(new AiModelTestListQuery(Guid.NewGuid(), 200)).IsValid.ShouldBeTrue();
        ShouldFailOn(validator.Validate(new AiModelTestListQuery(Guid.NewGuid(), 0)), "Take");
        ShouldFailOn(validator.Validate(new AiModelTestListQuery(Guid.NewGuid(), 201)), "Take");
    }

    [Theory]
    [InlineData("image", true)]
    [InlineData("IMAGE", true)]
    [InlineData("text", true)]
    [InlineData("hologram", false)]
    public void Catalogue_TheInputFilter(string input, bool valid) =>
        new AiCatalogueQueryValidator().Validate(new AiCatalogueQuery(null, input, null, null, null)).IsValid.ShouldBe(valid);

    [Fact]
    public void Catalogue_SearchAndTakeLimits()
    {
        var validator = new AiCatalogueQueryValidator();

        ShouldFailOn(validator.Validate(new AiCatalogueQuery(new string('x', 101), null, null, null, null)), "Search");
        ShouldFailOn(validator.Validate(new AiCatalogueQuery(null, null, null, 0, null)), "Take");
        ShouldFailOn(validator.Validate(new AiCatalogueQuery(null, null, null, 201, null)), "Take");
        validator.Validate(new AiCatalogueQuery("gemma", "image", true, 50, true)).IsValid.ShouldBeTrue();
    }

    // Usage ----------------------------------------------------------------------------------------------------------------

    private static AiUsageQueryRequestValidator UsageValidator() => new(new FixedClock());

    [Fact]
    public void Usage_TheDefaultRange_IsValid() =>
        UsageValidator().Validate(new AiUsageQueryRequest(null, null, null, null, null)).IsValid.ShouldBeTrue();

    [Fact]
    public void Usage_FromAfterTo_IsRejected() =>
        ShouldFailOn(UsageValidator().Validate(new AiUsageQueryRequest(new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 1), null, null, null)), "from");

    [Fact]
    public void Usage_AtMost400Days_AreAllowed()
    {
        var to = new DateOnly(2026, 12, 6);

        UsageValidator().Validate(new AiUsageQueryRequest(to.AddDays(-399), to, null, null, null)).IsValid.ShouldBeTrue();
        ShouldFailOn(UsageValidator().Validate(new AiUsageQueryRequest(to.AddDays(-400), to, null, null, null)), "from");
    }

    [Fact]
    public void Usage_OnlyFromGiven_UsesTodayAsTheEnd()
    {
        UsageValidator().Validate(new AiUsageQueryRequest(new DateOnly(2026, 11, 1), null, null, null, null)).IsValid.ShouldBeTrue();
        ShouldFailOn(UsageValidator().Validate(new AiUsageQueryRequest(new DateOnly(2025, 1, 1), null, null, null, null)), "from");
        ShouldFailOn(UsageValidator().Validate(new AiUsageQueryRequest(new DateOnly(2027, 1, 1), null, null, null, null)), "from");
    }

    [Fact]
    public void Usage_FeatureModelAndGroupByFilters()
    {
        var validator = UsageValidator();

        validator.Validate(new AiUsageQueryRequest(null, null, AiFeatureKeys.BulkTranslate, "openai/gpt-6-luna-pro:batch", AiUsageGroupByOf(1))).IsValid.ShouldBeTrue();
        ShouldFailOn(validator.Validate(new AiUsageQueryRequest(null, null, "made-up", null, null)), "Feature");
        ShouldFailOn(validator.Validate(new AiUsageQueryRequest(null, null, null, "not a slug", null)), "Model");
        ShouldFailOn(validator.Validate(new AiUsageQueryRequest(null, null, null, null, AiUsageGroupByOf(7))), "GroupBy");
    }

    private static FridgeFork.Application.Translation.Ai.Routing.AiUsageGroupBy AiUsageGroupByOf(int value) => (FridgeFork.Application.Translation.Ai.Routing.AiUsageGroupBy)value;

    [Fact]
    public void UsageErrors_SameRangeRules_AndTakeOneToTwoHundred()
    {
        var validator = new AiUsageErrorsQueryValidator(new FixedClock());

        validator.Validate(new AiUsageErrorsQuery(null, null, null, null, 50)).IsValid.ShouldBeTrue();
        ShouldFailOn(validator.Validate(new AiUsageErrorsQuery(new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 1), null, null, null)), "from");
        ShouldFailOn(validator.Validate(new AiUsageErrorsQuery(null, null, null, null, 0)), "Take");
        ShouldFailOn(validator.Validate(new AiUsageErrorsQuery(null, null, null, null, 201)), "Take");
        ShouldFailOn(validator.Validate(new AiUsageErrorsQuery(null, null, "made-up", null, null)), "Feature");
    }

    [Theory]
    [InlineData("AAAAAAAAAAE=", true)]
    [InlineData("", false)]
    [InlineData("%%%", false)]
    public void RowVersion_RoundTripsBase64(string value, bool valid) =>
        AiRowVersion.TryDecode(value, out _).ShouldBe(valid);
}
