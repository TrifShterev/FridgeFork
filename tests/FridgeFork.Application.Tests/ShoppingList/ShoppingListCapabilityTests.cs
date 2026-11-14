using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingList;

/// <summary>The capability behind the shopping list: User level and above, exposed on <c>GET /me</c>.</summary>
public sealed class ShoppingListCapabilityTests
{
    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, true)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void CanUseShoppingList_IsUserLevelAndAbove(RoleLevel level, bool expected) =>
        Capabilities.For(level).CanUseShoppingList.ShouldBe(expected);

    [Fact]
    public void CanUseShoppingList_DoesNotDependOnTheSavedRecipeCap() =>
        Capabilities.For(RoleLevel.User, new PlanLimitsOptions { Free = new PlanTierLimits { SavedRecipes = 0 } }).CanUseShoppingList.ShouldBeTrue();
}
