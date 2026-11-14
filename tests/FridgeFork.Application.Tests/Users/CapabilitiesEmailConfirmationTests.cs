using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Users;
using FridgeFork.Application.Users.Auth;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.Users;

/// <summary>Writing recipes needs a confirmed e-mail; nothing else in the capability matrix depends on it.</summary>
public sealed class CapabilitiesEmailConfirmationTests
{
    [Theory]
    [InlineData(RoleLevel.None, true, false)]
    [InlineData(RoleLevel.User, true, true)]
    [InlineData(RoleLevel.User, false, false)]
    [InlineData(RoleLevel.Pro, true, true)]
    [InlineData(RoleLevel.Pro, false, false)]
    [InlineData(RoleLevel.Admin, true, true)]
    [InlineData(RoleLevel.Admin, false, false)]
    [InlineData(RoleLevel.SuperAdmin, false, false)]
    public void CanSubmitRecipes_NeedsUserLevel_AndAConfirmedEmail(RoleLevel level, bool confirmed, bool expected) =>
        Capabilities.For(level, emailConfirmed: confirmed).CanSubmitRecipes.ShouldBe(expected);

    [Fact]
    public void TheDefault_AssumesAConfirmedEmail() =>
        Capabilities.For(RoleLevel.User).CanSubmitRecipes.ShouldBeTrue();

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void AnUnconfirmedEmail_ChangesNothingElse(RoleLevel level)
    {
        var confirmed = Capabilities.For(level, emailConfirmed: true);
        var unconfirmed = Capabilities.For(level, emailConfirmed: false);

        unconfirmed.ShouldBe(confirmed with { CanSubmitRecipes = false });
    }

    private static UserAccount Account(string role, bool emailConfirmed) => new(
        Guid.NewGuid(), "cook@example.com", "Cook", [role], TwoFactorEnabled: false, HasAuthenticatorKey: false, LockoutEnd: null,
        EmailConfirmed: emailConfirmed);

    [Fact]
    public void ForAnAccount_UsesItsRealConfirmation()
    {
        Capabilities.For(Account(Roles.User, emailConfirmed: false), new PlanLimitsOptions()).CanSubmitRecipes.ShouldBeFalse();
        Capabilities.For(Account(Roles.User, emailConfirmed: true), new PlanLimitsOptions()).CanSubmitRecipes.ShouldBeTrue();
    }

    [Fact]
    public void TheCurrentUserDto_ExposesTheConfirmation_AndTheCapabilityFollowsIt()
    {
        var unconfirmed = CurrentUserDto.From(Account(Roles.User, emailConfirmed: false), new PlanLimitsOptions());
        var confirmed = CurrentUserDto.From(Account(Roles.User, emailConfirmed: true), new PlanLimitsOptions());

        unconfirmed.EmailConfirmed.ShouldBeFalse();
        unconfirmed.Capabilities.CanSubmitRecipes.ShouldBeFalse();
        confirmed.EmailConfirmed.ShouldBeTrue();
        confirmed.Capabilities.CanSubmitRecipes.ShouldBeTrue();
    }
}
