using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.ShoppingBasket;
using FridgeFork.Application.Tests.ShoppingList;
using FridgeFork.Application.Users;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Tests.ShoppingBasket;

/// <summary>Who may use the basket, who the visibility viewer is, the default country and the capability flags.</summary>
public sealed class AccessAndCapabilityTests
{
    private static readonly ShoppingBasketOptions On = new();
    private static readonly ShoppingBasketOptions Off = new() { Enabled = false };
    private static readonly Guid User = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Org = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private sealed class StubRetailerStore(ShopperRecord? shopper) : IRetailerStore
    {
        public Task<ShopperRecord?> GetShopperAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult(shopper);

        public Task<IReadOnlyList<RetailerRecord>> ListAllVisibleAsync(RetailerViewer viewer, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RetailerRecord?> GetVisibleByCodeAsync(RetailerViewer viewer, string code, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<RetailerRecord>> ListAsync(string? countryCode, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RetailerRecord?> GetAsync(Guid retailerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RetailerWriteOutcome> CreateAsync(RetailerRecord retailer, DateTime nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RetailerWriteOutcome> UpdateAsync(RetailerRecord retailer, DateTime nowUtc, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    // ---------------------------------------------------------------- Require

    [Fact]
    public void Require_AGuest_IsAccessDenied_NotAuthenticated()
    {
        var denied = Should.Throw<AccessDeniedException>(() => ShoppingBasketAccess.Require(TestCaller.Guest, On));

        denied.IsAuthenticated.ShouldBeFalse();
    }

    [Fact]
    public void Require_AGuest_IsAGuestEvenWhenTheFeatureIsOff() =>
        Should.Throw<AccessDeniedException>(() => ShoppingBasketAccess.Require(TestCaller.Guest, Off));

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    public void Require_BelowPro_Is403FeatureRequiresPro(RoleLevel level) =>
        Should.Throw<ActionForbiddenException>(() => ShoppingBasketAccess.Require(TestCaller.At(level), On))
            .Code.ShouldBe(ForbiddenCodes.FeatureRequiresPro);

    [Theory]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void Require_ProAndAbove_ReturnsTheUserId(RoleLevel level) =>
        ShoppingBasketAccess.Require(TestCaller.At(level, User), On).ShouldBe(User);

    [Theory]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void Require_WhenOff_Is403FeatureDisabled_ForEveryone(RoleLevel level) =>
        Should.Throw<ActionForbiddenException>(() => ShoppingBasketAccess.Require(TestCaller.At(level), Off))
            .Code.ShouldBe(ForbiddenCodes.FeatureDisabled);

    [Fact]
    public async Task RequireAsync_AnUnknownAccount_Is404()
    {
        await Should.ThrowAsync<Application.Abstractions.Persistence.EntityNotFoundException>(() =>
            ShoppingBasketAccess.RequireAsync(TestCaller.At(RoleLevel.Pro), On, new StubRetailerStore(null), CancellationToken.None));
    }

    [Fact]
    public async Task RequireAsync_ReturnsTheViewerOfTheActiveOrganization()
    {
        var shopper = new ShopperRecord("FI", Org, true, "BG");

        var context = await ShoppingBasketAccess.RequireAsync(TestCaller.At(RoleLevel.Pro, User), On, new StubRetailerStore(shopper), CancellationToken.None);

        context.UserId.ShouldBe(User);
        context.Viewer.ShouldBe(new RetailerViewer(User, Org));
        context.Shopper.ShouldBe(shopper);
    }

    // ---------------------------------------------------------------- ViewerOf

    [Fact]
    public void ViewerOf_ActiveOrganization_PassesItsId() =>
        ShoppingBasketAccess.ViewerOf(User, new ShopperRecord(null, Org, true, null)).ShouldBe(new RetailerViewer(User, Org));

    [Fact]
    public void ViewerOf_InactiveOrganization_DropsTheOrganization() =>
        ShoppingBasketAccess.ViewerOf(User, new ShopperRecord(null, Org, false, null)).ShouldBe(new RetailerViewer(User, null));

    [Fact]
    public void ViewerOf_NoOrganization_HasNone() =>
        ShoppingBasketAccess.ViewerOf(User, new ShopperRecord("FI", null, false, null)).OrganizationId.ShouldBeNull();

    // ---------------------------------------------------------------- DefaultCountry

    private static string? Default(string? requested, string? user, string? org, Language? ui, params string[] available) =>
        ShoppingBasketAccess.DefaultCountry(requested, new ShopperRecord(user, null, false, org), ui, available);

    [Fact]
    public void DefaultCountry_TheRequestedOne_WinsEvenWhenNotAvailable_UpperCased() =>
        Default(" se ", "FI", "BG", Language.Fi, "FI").ShouldBe("SE");

    [Fact]
    public void DefaultCountry_TheUsersCountry_BeatsTheOrganizationAndTheLanguage() =>
        Default(null, "bg", "FI", Language.Fi, "BG", "FI").ShouldBe("BG");

    [Fact]
    public void DefaultCountry_AnUnavailableUserCountry_FallsToTheOrganization() =>
        Default(null, "SE", "FI", Language.Bg, "BG", "FI").ShouldBe("FI");

    [Fact]
    public void DefaultCountry_FallsToTheUiLanguage()
    {
        Default(null, null, null, Language.Fi, "BG", "FI").ShouldBe("FI");
        Default(null, null, null, Language.Bg, "BG", "FI").ShouldBe("BG");
    }

    [Fact]
    public void DefaultCountry_EnglishUi_HasNoCountry() => Default(null, null, null, Language.En, "BG", "FI").ShouldBeNull();

    [Fact]
    public void DefaultCountry_NothingAvailable_IsNull()
    {
        Default(null, "FI", "FI", Language.Fi).ShouldBeNull();
        Default(null, null, null, null, "FI").ShouldBeNull();
    }

    [Fact]
    public void DefaultCountry_BlankCandidates_AreSkipped() => Default(null, " ", "", Language.Fi, "FI").ShouldBe("FI");

    // ---------------------------------------------------------------- Capabilities

    [Theory]
    [InlineData(RoleLevel.None, false)]
    [InlineData(RoleLevel.User, false)]
    [InlineData(RoleLevel.Pro, true)]
    [InlineData(RoleLevel.Premium, true)]
    [InlineData(RoleLevel.Admin, true)]
    [InlineData(RoleLevel.SuperAdmin, true)]
    public void CanUseSmartBasket_IsProAndAbove_WhenEnabled(RoleLevel level, bool expected)
    {
        Capabilities.For(level).CanUseSmartBasket.ShouldBe(expected);
        Capabilities.For(level, shoppingBasket: On).CanUseSmartBasket.ShouldBe(expected);
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.Premium)]
    [InlineData(RoleLevel.Admin)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void WhenDisabled_NobodyCanUseIt_AndTheFlagTellsWhy(RoleLevel level)
    {
        var capabilities = Capabilities.For(level, shoppingBasket: Off);

        capabilities.CanUseSmartBasket.ShouldBeFalse();
        capabilities.SmartBasketEnabled.ShouldBeFalse();
    }

    [Theory]
    [InlineData(RoleLevel.None)]
    [InlineData(RoleLevel.User)]
    [InlineData(RoleLevel.Pro)]
    [InlineData(RoleLevel.SuperAdmin)]
    public void SmartBasketEnabled_FollowsTheSwitch_ForEveryLevel(RoleLevel level) =>
        Capabilities.For(level).SmartBasketEnabled.ShouldBeTrue();

    [Fact]
    public void CanUse_MatchesTheCapability()
    {
        foreach (var level in Enum.GetValues<RoleLevel>())
        {
            ShoppingBasketAccess.CanUse(level, On).ShouldBe(Capabilities.For(level, shoppingBasket: On).CanUseSmartBasket);
            ShoppingBasketAccess.CanUse(level, Off).ShouldBeFalse();
        }
    }
}
