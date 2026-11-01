using FluentValidation.Results;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Admin.ReviewQueue;
using FridgeFork.Application.Admin.Translations;
using FridgeFork.Application.Suggestions.Local.GetSuggestions;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;

namespace FridgeFork.Application.Tests.Validation;

/// <summary>
/// The cooking-time bounds (<c>minMinutes</c>/<c>maxMinutes</c>) on every request that carries them: each is 1..1440,
/// min ≤ max, and a min &gt; max error is reported on the max key. Property names are the C# paths the API camel-cases.
/// </summary>
public sealed class CookingTimeValidatorTests
{
    private static string[] Properties(ValidationResult result) => [.. result.Errors.Select(e => e.PropertyName).Distinct()];

    public static TheoryData<int?, int?> ValidBounds => new()
    {
        { null, null },
        { null, 15 },
        { null, 30 },
        { null, 120 },
        { 121, null },
        { 1, null },
        { null, 1 },
        { 1, 1440 },
        { 15, 15 },
        { 1, 1 },
        { 1440, 1440 },
        { null, 1440 },
        { 1440, null },
        { 10, 16 },
    };

    // (min, max, the one offending key: "min" or "max")
    public static TheoryData<int?, int?, string> InvalidBounds => new()
    {
        { 0, null, "min" },
        { -1, null, "min" },
        { 1441, null, "min" },
        { null, 0, "max" },
        { null, -1, "max" },
        { null, 1441, "max" },
        { 30, 15, "max" },
        { 1440, 1, "max" },
        { 16, 15, "max" },
        { 1, 0, "max" },
    };

    private static string Key(string which, string prefix, string minName, string maxName) =>
        prefix + (which == "min" ? minName : maxName);

    // ---------------------------------------------------------------- POST /suggestions

    private static SuggestionsRequest Suggest(int? min, int? max) => new() { Items = [], MinMinutes = min, MaxMinutes = max };

    [Theory]
    [MemberData(nameof(ValidBounds))]
    public void Suggestions_ValidBounds(int? min, int? max) =>
        new SuggestionsRequestValidator().Validate(Suggest(min, max)).IsValid.ShouldBeTrue();

    [Theory]
    [MemberData(nameof(InvalidBounds))]
    public void Suggestions_InvalidBounds_NameTheRightKey(int? min, int? max, string which)
    {
        var result = new SuggestionsRequestValidator().Validate(Suggest(min, max));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe([Key(which, "", "MinMinutes", "MaxMinutes")]);
        result.Errors.ShouldAllBe(e => !string.IsNullOrWhiteSpace(e.ErrorMessage));
    }

    // ---------------------------------------------------------------- GET /admin/recipes

    private static AdminRecipeListRequest AdminList(int? min, int? max) =>
        new(null, null, null, null, null, null, null, null, null, null, null, null, null, null, min, max);

    [Theory]
    [MemberData(nameof(ValidBounds))]
    public void AdminRecipeList_ValidBounds(int? min, int? max) =>
        new AdminRecipeListRequestValidator().Validate(AdminList(min, max)).IsValid.ShouldBeTrue();

    [Theory]
    [MemberData(nameof(InvalidBounds))]
    public void AdminRecipeList_InvalidBounds_NameTheRightKey(int? min, int? max, string which)
    {
        var result = new AdminRecipeListRequestValidator().Validate(AdminList(min, max));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe([Key(which, "", "MinMinutes", "MaxMinutes")]);
    }

    // ---------------------------------------------------------------- GET /admin/review-queue

    private static ReviewQueueRequest Queue(int? min, int? max) =>
        new(null, null, null, null, null, null, null, null, min, max);

    [Theory]
    [MemberData(nameof(ValidBounds))]
    public void ReviewQueue_ValidBounds(int? min, int? max) =>
        new ReviewQueueRequestValidator().Validate(Queue(min, max)).IsValid.ShouldBeTrue();

    [Theory]
    [MemberData(nameof(InvalidBounds))]
    public void ReviewQueue_InvalidBounds_NameTheRightKey(int? min, int? max, string which)
    {
        var result = new ReviewQueueRequestValidator().Validate(Queue(min, max));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe([Key(which, "", "MinMinutes", "MaxMinutes")]);
    }

    // ---------------------------------------------------------------- bulk approvals, scope = filter

    private static ApprovalFilterDto Filter(int? min, int? max) => new(null, null, null, null, min, max);

    private static ApprovalRequest FilterApprove(int? min, int? max) =>
        new(ApprovalScope.Filter, [Language.En], null, Filter(min, max), 1);

    private static ApprovalPreviewRequest FilterPreview(ApprovalAction action, int? min, int? max) =>
        new(action, ApprovalScope.Filter, [Language.En], null, Filter(min, max));

    [Theory]
    [MemberData(nameof(ValidBounds))]
    public void Approve_FilterScope_ValidBounds(int? min, int? max) =>
        new ApproveRequestValidator().Validate(FilterApprove(min, max)).IsValid.ShouldBeTrue();

    [Theory]
    [MemberData(nameof(InvalidBounds))]
    public void Approve_FilterScope_InvalidBounds_NameTheRightFilterKey(int? min, int? max, string which)
    {
        var result = new ApproveRequestValidator().Validate(FilterApprove(min, max));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe([Key(which, "filter.", "minMinutes", "maxMinutes")]);
    }

    [Theory]
    [MemberData(nameof(ValidBounds))]
    public void Unapprove_FilterScope_ValidBounds(int? min, int? max) =>
        new UnapproveRequestValidator().Validate(new UnapproveCommand(FilterApprove(min, max))).IsValid.ShouldBeTrue();

    [Theory]
    [MemberData(nameof(InvalidBounds))]
    public void Unapprove_FilterScope_InvalidBounds_NameTheRightFilterKey(int? min, int? max, string which)
    {
        var result = new UnapproveRequestValidator().Validate(new UnapproveCommand(FilterApprove(min, max)));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe([Key(which, "filter.", "minMinutes", "maxMinutes")]);
    }

    [Theory]
    [InlineData(ApprovalAction.Approve)]
    [InlineData(ApprovalAction.Unapprove)]
    public void Preview_FilterScope_ValidBounds(ApprovalAction action)
    {
        var validator = new ApprovalPreviewRequestValidator();

        validator.Validate(FilterPreview(action, null, null)).IsValid.ShouldBeTrue();
        validator.Validate(FilterPreview(action, null, 15)).IsValid.ShouldBeTrue();
        validator.Validate(FilterPreview(action, 121, null)).IsValid.ShouldBeTrue();
        validator.Validate(FilterPreview(action, 1, 1440)).IsValid.ShouldBeTrue();
        validator.Validate(FilterPreview(action, 15, 15)).IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(ApprovalAction.Approve, 0, null, "filter.minMinutes")]
    [InlineData(ApprovalAction.Approve, -1, null, "filter.minMinutes")]
    [InlineData(ApprovalAction.Approve, null, 1441, "filter.maxMinutes")]
    [InlineData(ApprovalAction.Approve, 30, 15, "filter.maxMinutes")]
    [InlineData(ApprovalAction.Unapprove, 1441, null, "filter.minMinutes")]
    [InlineData(ApprovalAction.Unapprove, null, 0, "filter.maxMinutes")]
    [InlineData(ApprovalAction.Unapprove, 30, 15, "filter.maxMinutes")]
    public void Preview_FilterScope_InvalidBounds_NameTheRightFilterKey(ApprovalAction action, int? min, int? max, string key)
    {
        var result = new ApprovalPreviewRequestValidator().Validate(FilterPreview(action, min, max));

        result.IsValid.ShouldBeFalse();
        Properties(result).ShouldBe([key]);
    }

    [Fact]
    public void Approve_FilterScope_MinGreaterThanMax_IsNotReportedOnTheMinKey()
    {
        var result = new ApproveRequestValidator().Validate(FilterApprove(30, 15));

        Properties(result).ShouldNotContain("filter.minMinutes");
        Properties(result).ShouldContain("filter.maxMinutes");
    }
}
