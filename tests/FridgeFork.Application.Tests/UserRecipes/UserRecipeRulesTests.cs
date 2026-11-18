using FridgeFork.Application.UserRecipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.Tests.UserRecipes;

/// <summary>
/// The rules of "My recipes" that need no store: which visibilities an
/// author may ask for, the visibility checks of the write and request validators, and the default daily submission limit.
/// </summary>
public sealed class UserRecipeRulesTests
{
    [Theory]
    [InlineData(Visibility.Private, true)]
    [InlineData(Visibility.Public, true)]
    [InlineData(Visibility.Pending, false)]
    [InlineData(Visibility.Rejected, false)]
    public void AnAuthor_CanOnlyAskFor_PrivateOrPublic(Visibility visibility, bool requestable)
    {
        UserRecipeVisibility.IsRequestable(visibility).ShouldBe(requestable);
    }

    [Theory]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public void TheVisibilityRequest_RejectsPendingAndRejected(Visibility visibility)
    {
        var result = new RequestMyRecipeVisibilityCommandValidator()
            .Validate(new RequestMyRecipeVisibilityCommand(Guid.NewGuid(), "\"v1\"", new VisibilityRequestRequest(visibility)));

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(error => error.PropertyName == "visibility");
    }

    [Theory]
    [InlineData(Visibility.Private)]
    [InlineData(Visibility.Public)]
    public void TheVisibilityRequest_AcceptsPrivateAndPublic(Visibility visibility)
    {
        var result = new RequestMyRecipeVisibilityCommandValidator()
            .Validate(new RequestMyRecipeVisibilityCommand(Guid.NewGuid(), "\"v1\"", new VisibilityRequestRequest(visibility)));

        result.IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(Visibility.Pending)]
    [InlineData(Visibility.Rejected)]
    public void TheWriteRequest_RejectsAVisibilityThatIsNotPrivateOrPublic(Visibility visibility)
    {
        // An otherwise empty request: the only error this test looks at is the one on the visibility.
        var request = new UserRecipeWriteRequest(Language.En, "", null, 0, 0, null, null, null, null, null, [], [], visibility);

        var result = new UserRecipeWriteRequestValidator().Validate(request);

        result.Errors.ShouldContain(error => error.PropertyName == "Visibility" || error.PropertyName == "visibility");
    }

    [Fact]
    public void TheDefaultDailySubmissionLimit_IsTen()
    {
        UserRecipesOptions.DefaultDailyLimit.ShouldBe(10);
        new UserRecipesOptions().DailyLimit.ShouldBe(10);
    }
}
