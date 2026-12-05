using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.ShoppingList;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.ShoppingBasket;

/// <summary>
/// The retailer, grant and shop-hint stores against SQL Server, called directly: unique-key and foreign-key mapping,
/// concurrent writes, the typical-pack complex property in filters, and the review rules of the port's XML docs.
/// </summary>
[Collection(DatabaseCollection.C)]
[Trait("DbGroup", "C")]
[Trait("Category", "Database")]
public sealed class BasketStoreTests(SqlServerFixture database) : BasketTestBase(database)
{
    private async Task<T> WithScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = App.Factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task<T> Retailers<T>(Func<IRetailerStore, Task<T>> action) => WithScopeAsync(sp => action(sp.GetRequiredService<IRetailerStore>()));

    private Task<T> Grants<T>(Func<IRetailerGrantStore, Task<T>> action) => WithScopeAsync(sp => action(sp.GetRequiredService<IRetailerGrantStore>()));

    private Task<T> Hints<T>(Func<IShopHintStore, Task<T>> action) => WithScopeAsync(sp => action(sp.GetRequiredService<IShopHintStore>()));

    private static RetailerRecord Record(string code, Guid? id = null, string country = "FI") =>
        new(id ?? Guid.NewGuid(), code, "Shop " + code, country, RetailerKind.Consumer, RetailerVisibility.Public, true, 0,
            $"https://{code}.e2e.test/", $"https://{code}.e2e.test/s?q={{q}}", null, Language.Fi, RetailerCapabilities.SearchLink, DateTime.UtcNow, DateTime.UtcNow);

    private static NewRetailerGrant Grant(Guid retailer, Guid? user, Guid? org, string? note = null) =>
        new(Guid.NewGuid(), retailer, user, org, DateTime.UtcNow, Guid.NewGuid(), note);

    // ---------------------------------------------------------------- RetailerStore

    [Fact]
    public async Task Create_ThenGet_RoundTripsEveryField_AndStampsTheTimes()
    {
        await StartBasketAsync();
        var now = new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);
        var record = Record("round-trip", country: "BG") with
        {
            Kind = RetailerKind.Wholesale,
            Visibility = RetailerVisibility.Restricted,
            IsEnabled = false,
            SortOrder = 42,
            ProductUrlTemplate = "https://round-trip.e2e.test/p/{q}",
            SearchLanguage = Language.Bg,
            Capabilities = RetailerCapabilities.SearchLink | RetailerCapabilities.ProductLink,
        };

        (await Retailers(s => s.CreateAsync(record, now, Token))).ShouldBe(RetailerWriteOutcome.Done);

        var stored = (await Retailers(s => s.GetAsync(record.Id, Token))).ShouldNotBeNull();
        stored.ShouldBe(record with { CreatedAt = now, UpdatedAt = now });
        stored.GrantCount.ShouldBe(0);
    }

    [Fact]
    public async Task Create_ADuplicateCode_IsCodeTaken_AndWritesNothing()
    {
        await StartBasketAsync();
        await AddRetailerAsync("taken");

        var outcome = await Retailers(s => s.CreateAsync(Record("taken"), DateTime.UtcNow, Token));

        outcome.ShouldBe(RetailerWriteOutcome.CodeTaken);
        (await WithDbAsync(db => db.Retailers.CountAsync(Token))).ShouldBe(1);
    }

    [Fact]
    public async Task Create_ConcurrentRacesOnOneCode_YieldExactlyOneDone_AndNeverThrow()
    {
        await StartBasketAsync();
        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(0, 12).Select(async _ =>
        {
            await gate.Task;
            return await Retailers(s => s.CreateAsync(Record("race"), DateTime.UtcNow, Token));
        }).ToList();
        gate.SetResult();

        var outcomes = await Task.WhenAll(calls);

        outcomes.Count(o => o == RetailerWriteOutcome.Done).ShouldBe(1);
        outcomes.Count(o => o == RetailerWriteOutcome.CodeTaken).ShouldBe(11);
        (await WithDbAsync(db => db.Retailers.CountAsync(Token))).ShouldBe(1);
    }

    [Fact(Skip = "Codes use a binary collation by design")]
    public async Task Create_TheCodeIsCaseInsensitiveInSqlServer_SoDifferentCaseIsTaken()
    {
        await StartBasketAsync();
        await AddRetailerAsync("mixed");

        (await Retailers(s => s.CreateAsync(Record("MIXED"), DateTime.UtcNow, Token))).ShouldBe(RetailerWriteOutcome.CodeTaken);
    }

    [Fact]
    public async Task Update_ReplacesEveryField_KeepsGrants_AndTouchesUpdatedAtOnlyOnChange()
    {
        await StartBasketAsync();
        var id = await AddRetailerAsync("shop-a");
        var (user, _) = await AccountAsync();
        await GrantUserAsync(id, user.Id);
        var before = (await Retailers(s => s.GetAsync(id, Token)))!;
        var later = before.UpdatedAt.AddHours(1);

        (await Retailers(s => s.UpdateAsync(before with { Name = "Renamed", SortOrder = 7 }, later, Token))).ShouldBe(RetailerWriteOutcome.Done);
        var changed = (await Retailers(s => s.GetAsync(id, Token)))!;
        (await Retailers(s => s.UpdateAsync(changed, later.AddHours(1), Token))).ShouldBe(RetailerWriteOutcome.Done);
        var same = (await Retailers(s => s.GetAsync(id, Token)))!;

        changed.Name.ShouldBe("Renamed");
        changed.SortOrder.ShouldBe(7);
        changed.GrantCount.ShouldBe(1);
        changed.UpdatedAt.ShouldBe(later, TimeSpan.FromMilliseconds(5));
        same.UpdatedAt.ShouldBe(changed.UpdatedAt, "an update that changes nothing leaves UpdatedAt");
        same.CreatedAt.ShouldBe(before.CreatedAt, TimeSpan.FromMilliseconds(5));
    }

    [Fact]
    public async Task Update_Unknown_IsNotFound_AndToAnotherRetailersCode_IsCodeTaken()
    {
        await StartBasketAsync();
        await AddRetailerAsync("one");
        var two = await AddRetailerAsync("two");
        var record = (await Retailers(s => s.GetAsync(two, Token)))!;

        (await Retailers(s => s.UpdateAsync(Record("ghost"), DateTime.UtcNow, Token))).ShouldBe(RetailerWriteOutcome.NotFound);
        (await Retailers(s => s.UpdateAsync(record with { Code = "one" }, DateTime.UtcNow, Token))).ShouldBe(RetailerWriteOutcome.CodeTaken);
        (await Retailers(s => s.UpdateAsync(record with { Code = "two" }, DateTime.UtcNow, Token))).ShouldBe(RetailerWriteOutcome.Done);
        (await Retailers(s => s.GetAsync(two, Token)))!.Code.ShouldBe("two");
    }

    [Fact]
    public async Task List_FiltersByCountry_Orders_AndCountsGrants_IncludingDisabledAndRestricted()
    {
        await StartBasketAsync();
        var a = await AddRetailerAsync("b-shop", "FI", sort: 2);
        await AddRetailerAsync("a-shop", "FI", RetailerVisibility.Restricted, enabled: false, sort: 1);
        await AddRetailerAsync("bg-shop", "BG");
        var (user, _) = await AccountAsync();
        var org = await OrganizationAsync();
        await GrantUserAsync(a, user.Id);
        await GrantOrganizationAsync(a, org);

        var all = await Retailers(s => s.ListAsync(null, Token));
        var fi = await Retailers(s => s.ListAsync("FI", Token));

        all.Select(r => r.Code).ShouldBe(["bg-shop", "a-shop", "b-shop"]);
        fi.Select(r => r.Code).ShouldBe(["a-shop", "b-shop"]);
        fi.Single(r => r.Code == "b-shop").GrantCount.ShouldBe(2);
        fi.Single(r => r.Code == "a-shop").GrantCount.ShouldBe(0);
    }

    [Fact]
    public async Task Visible_Reads_ApplyTheRuleInSql_ForUserOrganizationAndOthers()
    {
        await StartBasketAsync();
        var secret = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        await AddRetailerAsync("pub");
        var off = await AddRetailerAsync("off", enabled: false);
        var org = await OrganizationAsync();
        var (user, _) = await AccountAsync();
        var (other, _) = await AccountAsync();
        await GrantUserAsync(secret, user.Id);
        await GrantOrganizationAsync(off, org);

        var asUser = await Retailers(s => s.ListAllVisibleAsync(new RetailerViewer(user.Id, null), Token));
        var asOther = await Retailers(s => s.ListAllVisibleAsync(new RetailerViewer(other.Id, null), Token));
        var asOrgMember = await Retailers(s => s.ListAllVisibleAsync(new RetailerViewer(other.Id, org), Token));
        var byCode = await Retailers(s => s.GetVisibleByCodeAsync(new RetailerViewer(user.Id, null), "secret", Token));
        var hidden = await Retailers(s => s.GetVisibleByCodeAsync(new RetailerViewer(other.Id, null), "secret", Token));

        asUser.Select(r => r.Code).ShouldBe(["pub", "secret"], ignoreOrder: true);
        asOther.Select(r => r.Code).ShouldBe(["pub"]);
        asOrgMember.Select(r => r.Code).ShouldBe(["pub"], "a disabled retailer stays hidden even with a grant");
        byCode.ShouldNotBeNull();
        hidden.ShouldBeNull();
    }

    [Fact]
    public async Task GetShopper_ReadsCountryOrganizationAndActiveState_AndNullForADeletedAccount()
    {
        await StartBasketAsync();
        var active = await OrganizationAsync("BG");
        var inactive = await OrganizationAsync("FI", active: false);
        var (member, _) = await MemberAsync(active);
        var (idle, _) = await MemberAsync(inactive);
        var (plain, _) = await AccountAsync(country: "SE");

        var a = await Retailers(s => s.GetShopperAsync(member.Id, Token));
        var b = await Retailers(s => s.GetShopperAsync(idle.Id, Token));
        var c = await Retailers(s => s.GetShopperAsync(plain.Id, Token));
        await WithDbAsync(async db =>
        {
            (await db.Users.SingleAsync(u => u.Id == plain.Id, Token)).DeletedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(Token);
        });
        var gone = await Retailers(s => s.GetShopperAsync(plain.Id, Token));
        var missing = await Retailers(s => s.GetShopperAsync(Guid.NewGuid(), Token));

        a.ShouldBe(new ShopperRecord(null, active, true, "BG"));
        b.ShouldBe(new ShopperRecord(null, inactive, false, "FI"));
        c.ShouldBe(new ShopperRecord("SE", null, false, null));
        gone.ShouldBeNull();
        missing.ShouldBeNull();
    }

    // ---------------------------------------------------------------- RetailerGrantStore

    [Fact]
    public async Task Grant_AddThenList_ShowsTheEmailOrTheOrganizationName_NewestFirst()
    {
        await StartBasketAsync();
        var retailer = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var org = await OrganizationAsync(name: "Acme Oy");
        var older = Grant(retailer, user.Id, null, "first") with { GrantedAt = DateTime.UtcNow.AddHours(-2) };
        var newer = Grant(retailer, null, org) with { GrantedAt = DateTime.UtcNow.AddHours(-1) };

        (await Grants(s => s.AddAsync(older, Token))).ShouldBe(RetailerGrantOutcome.Done);
        (await Grants(s => s.AddAsync(newer, Token))).ShouldBe(RetailerGrantOutcome.Done);
        var list = await Grants(s => s.ListAsync(retailer, Token));

        list.Select(g => g.Id).ShouldBe([newer.Id, older.Id]);
        list[0].OrganizationName.ShouldBe("Acme Oy");
        list[0].UserEmail.ShouldBeNull();
        list[1].UserEmail.ShouldBe(user.Email);
        list[1].OrganizationName.ShouldBeNull();
        list[1].Note.ShouldBe("first");
        (await Grants(s => s.ListAsync(Guid.NewGuid(), Token))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Grant_ADuplicateUserOrOrganization_IsDuplicate_AndSeparateRetailersMayRepeat()
    {
        await StartBasketAsync();
        var one = await AddRetailerAsync("one", visibility: RetailerVisibility.Restricted);
        var two = await AddRetailerAsync("two", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var org = await OrganizationAsync();
        await Grants(s => s.AddAsync(Grant(one, user.Id, null), Token));
        await Grants(s => s.AddAsync(Grant(one, null, org), Token));

        (await Grants(s => s.AddAsync(Grant(one, user.Id, null), Token))).ShouldBe(RetailerGrantOutcome.Duplicate);
        (await Grants(s => s.AddAsync(Grant(one, null, org), Token))).ShouldBe(RetailerGrantOutcome.Duplicate);
        (await Grants(s => s.AddAsync(Grant(two, user.Id, null), Token))).ShouldBe(RetailerGrantOutcome.Done);
        (await Grants(s => s.AddAsync(Grant(two, null, org), Token))).ShouldBe(RetailerGrantOutcome.Done);
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(4);
    }

    [Fact]
    public async Task Grant_ConcurrentDuplicates_YieldOneDone_NeverAnException()
    {
        await StartBasketAsync();
        var retailer = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var gate = new TaskCompletionSource();
        var calls = Enumerable.Range(0, 10).Select(async _ =>
        {
            await gate.Task;
            return await Grants(s => s.AddAsync(Grant(retailer, user.Id, null), Token));
        }).ToList();
        gate.SetResult();

        var outcomes = await Task.WhenAll(calls);

        outcomes.Count(o => o == RetailerGrantOutcome.Done).ShouldBe(1);
        outcomes.Count(o => o == RetailerGrantOutcome.Duplicate).ShouldBe(9);
    }

    [Fact]
    public async Task Grant_UnknownTargets_AreMapped_NotThrown()
    {
        await StartBasketAsync();
        var retailer = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);

        (await Grants(s => s.AddAsync(Grant(retailer, Guid.NewGuid(), null), Token))).ShouldBe(RetailerGrantOutcome.TargetNotFound);
        (await Grants(s => s.AddAsync(Grant(retailer, null, Guid.NewGuid()), Token))).ShouldBe(RetailerGrantOutcome.TargetNotFound);
        (await Grants(s => s.AddAsync(Grant(Guid.NewGuid(), Guid.NewGuid(), null), Token))).ShouldBe(RetailerGrantOutcome.RetailerNotFound);
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task Grant_Remove_ReturnsTheGrant_AndOnlyOnItsOwnRetailer()
    {
        await StartBasketAsync();
        var one = await AddRetailerAsync("one", visibility: RetailerVisibility.Restricted);
        var two = await AddRetailerAsync("two", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        var grant = Grant(one, user.Id, null, "note");
        await Grants(s => s.AddAsync(grant, Token));

        (await Grants(s => s.RemoveAsync(two, grant.Id, Token))).ShouldBeNull();
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(1);
        var removed = (await Grants(s => s.RemoveAsync(one, grant.Id, Token))).ShouldNotBeNull();
        (await Grants(s => s.RemoveAsync(one, grant.Id, Token))).ShouldBeNull();

        removed.UserEmail.ShouldBe(user.Email);
        removed.Note.ShouldBe("note");
        (await WithDbAsync(db => db.RetailerAccessGrants.CountAsync(Token))).ShouldBe(0);
    }

    [Fact]
    public async Task Grant_Record_ToString_HidesTheEmail()
    {
        await StartBasketAsync();
        var retailer = await AddRetailerAsync("secret", visibility: RetailerVisibility.Restricted);
        var (user, _) = await AccountAsync();
        await Grants(s => s.AddAsync(Grant(retailer, user.Id, null), Token));

        (await Grants(s => s.ListAsync(retailer, Token))).Single().ToString().ShouldNotContain(user.Email);
    }

    // ---------------------------------------------------------------- ShopHintStore

    [Fact]
    public async Task Hints_GetReviewed_ReturnsReviewedValuesOnly_PerLanguage_WithTheComplexPackFilter()
    {
        await StartBasketAsync();
        await SetTermAsync(ShoppingSeed.Tomato, Language.Fi, "tomaatti-r", ShopHintStatus.Reviewed);
        await SetTermAsync(ShoppingSeed.Tomato, Language.Bg, "домат-d", ShopHintStatus.Draft);
        await SetTermAsync(ShoppingSeed.Flour, Language.Fi, "jauho-d", ShopHintStatus.Draft);
        await SetPackAsync(ShoppingSeed.Flour, Quantity.Of(1, Unit.Kilogram), ShopHintStatus.Reviewed);
        await SetPackAsync(ShoppingSeed.Milk, Quantity.Of(1, Unit.Litre), ShopHintStatus.Draft);
        await SetPackAsync(ShoppingSeed.Egg, Quantity.Of(10, Unit.Piece), null);
        var ids = new[] { ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Milk, ShoppingSeed.Egg, ShoppingSeed.Salt };

        var fi = await Hints(s => s.GetReviewedAsync(ids, Language.Fi, Token));
        var bg = await Hints(s => s.GetReviewedAsync(ids, Language.Bg, Token));

        fi.Keys.ShouldBe([ShoppingSeed.Tomato, ShoppingSeed.Flour], ignoreOrder: true);
        fi[ShoppingSeed.Tomato].ShouldBe(new ReviewedShopHints("tomaatti-r", null));
        fi[ShoppingSeed.Flour].ShouldBe(new ReviewedShopHints(null, Quantity.Of(1, Unit.Kilogram)));
        bg.Keys.ShouldBe([ShoppingSeed.Flour], "a Draft term is never returned; the pack is language-free");
    }

    [Fact]
    public async Task Hints_GetReviewed_EmptyInput_IsEmpty()
    {
        await StartBasketAsync();

        (await Hints(s => s.GetReviewedAsync([], Language.Fi, Token))).ShouldBeEmpty();
    }

    [Fact]
    public async Task Hints_Queue_ListsByStatus_MostListedFirst_AndPages()
    {
        await StartBasketAsync();
        var (user, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [ShoppingSeed.Soup, ShoppingSeed.Pasta], ShoppingSeed.Tomato, ShoppingSeed.Flour, ShoppingSeed.Basil);
        var (_, second) = await AccountAsync();
        await AddOkAsync(second.AccessToken, [ShoppingSeed.Pasta], ShoppingSeed.Tomato, ShoppingSeed.Flour);
        await SetTermAsync(ShoppingSeed.Tomato, Language.Fi, "t", ShopHintStatus.Draft);
        await SetTermAsync(ShoppingSeed.Flour, Language.Fi, "f", ShopHintStatus.Draft);
        await SetTermAsync(ShoppingSeed.Milk, Language.Fi, "m", ShopHintStatus.Reviewed);
        await SetPackAsync(ShoppingSeed.Egg, Quantity.Of(6, Unit.Piece), ShopHintStatus.Draft);
        user.ShouldNotBeNull();

        var draft = await Hints(s => s.ListAsync(new ShopHintQuery(Language.Fi, ShopHintStatus.Draft, 1, 25), Token));
        var reviewed = await Hints(s => s.ListAsync(new ShopHintQuery(Language.Fi, ShopHintStatus.Reviewed, 1, 25), Token));
        var pageOne = await Hints(s => s.ListAsync(new ShopHintQuery(Language.Fi, ShopHintStatus.Draft, 1, 2), Token));
        var pageTwo = await Hints(s => s.ListAsync(new ShopHintQuery(Language.Fi, ShopHintStatus.Draft, 2, 2), Token));

        draft.TotalCount.ShouldBe(3);
        draft.Items.Select(i => i.ProductId).ToList()[0].ShouldBeOneOf(ShoppingSeed.Tomato, ShoppingSeed.Flour);
        draft.Items[0].ListCount.ShouldBeGreaterThanOrEqualTo(draft.Items[1].ListCount);
        draft.Items.Single(i => i.ProductId == ShoppingSeed.Tomato).ListCount.ShouldBe(2);
        draft.Items.Single(i => i.ProductId == ShoppingSeed.Egg).TypicalPack.ShouldBe(Quantity.Of(6, Unit.Piece));
        draft.Items.Single(i => i.ProductId == ShoppingSeed.Egg).TypicalPackStatus.ShouldBe(ShopHintStatus.Draft);
        reviewed.Items.Select(i => i.ProductId).ShouldBe([ShoppingSeed.Milk]);
        pageOne.Items.Count.ShouldBe(2);
        pageTwo.Items.Count.ShouldBe(1);
        pageOne.TotalCount.ShouldBe(3);
        pageOne.Items.Concat(pageTwo.Items).Select(i => i.ProductId).Distinct().Count().ShouldBe(3);
    }

    private static ShopHintReview Review(
        Guid product,
        string? term = null,
        bool removeTerm = false,
        Quantity? pack = null,
        bool removePack = false,
        bool approve = false,
        Language lang = Language.Fi) => new(product, lang, term, removeTerm, pack, removePack, approve, DateTime.UtcNow);

    [Fact]
    public async Task Review_NewTerm_IsDraft_UnlessApproved_AndApproveOnlyPromotesAnExistingOne()
    {
        await StartBasketAsync();
        var tomato = ShoppingSeed.Tomato;

        var draft = await Hints(s => s.ReviewAsync(Review(tomato, "tomaatti"), Token));
        var promoted = await Hints(s => s.ReviewAsync(Review(tomato, approve: true), Token));
        var replaced = await Hints(s => s.ReviewAsync(Review(tomato, "kirsikkatomaatti"), Token));
        var approvedNew = await Hints(s => s.ReviewAsync(Review(tomato, "luumutomaatti", approve: true), Token));

        draft.Hints!.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft);
        promoted.Hints!.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Reviewed);
        promoted.Hints.ShopSearchTerm.ShouldBe("tomaatti");
        replaced.Hints!.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Draft, "a changed term needs a new approval");
        approvedNew.Hints!.ShopSearchTermStatus.ShouldBe(ShopHintStatus.Reviewed);
        approvedNew.Hints.ShopSearchTerm.ShouldBe("luumutomaatti");
        draft.Outcome.ShouldBe(ShopHintReviewOutcome.Done);
    }

    [Fact]
    public async Task Review_Pack_NewIsDraft_ApprovedIsReviewed_RemoveClearsBoth_AndRoundTrips()
    {
        await StartBasketAsync();
        var flour = ShoppingSeed.Flour;

        var draft = await Hints(s => s.ReviewAsync(Review(flour, pack: Quantity.Of(500, Unit.Gram)), Token));
        var approved = await Hints(s => s.ReviewAsync(Review(flour, approve: true), Token));
        var changed = await Hints(s => s.ReviewAsync(Review(flour, pack: Quantity.Of(1.5m, Unit.Kilogram), approve: true), Token));
        var removed = await Hints(s => s.ReviewAsync(Review(flour, removePack: true), Token));

        draft.Hints!.TypicalPackStatus.ShouldBe(ShopHintStatus.Draft);
        approved.Hints!.TypicalPackStatus.ShouldBe(ShopHintStatus.Reviewed);
        changed.Hints!.TypicalPack.ShouldBe(Quantity.Of(1.5m, Unit.Kilogram));
        changed.Hints.TypicalPackStatus.ShouldBe(ShopHintStatus.Reviewed);
        removed.Hints!.TypicalPack.ShouldBeNull();
        removed.Hints.TypicalPackStatus.ShouldBeNull();
        (await WithDbAsync(db => db.Products.Where(p => p.Id == flour).Select(p => p.TypicalPackStatus).SingleAsync(Token))).ShouldBeNull();
    }

    [Fact]
    public async Task Review_RemoveTerm_ClearsValueAndStatus_ForThatLanguageOnly()
    {
        await StartBasketAsync();
        var tomato = ShoppingSeed.Tomato;
        await SetTermAsync(tomato, Language.Fi, "tomaatti", ShopHintStatus.Reviewed);
        await SetTermAsync(tomato, Language.Bg, "домат", ShopHintStatus.Reviewed);

        var result = await Hints(s => s.ReviewAsync(Review(tomato, removeTerm: true), Token));

        result.Hints!.ShopSearchTerm.ShouldBeNull();
        result.Hints.ShopSearchTermStatus.ShouldBeNull();
        (await WithDbAsync(db => db.ProductTranslations.Where(t => t.ProductId == tomato && t.Lang == Language.Bg).Select(t => t.ShopSearchTerm).SingleAsync(Token)))
            .ShouldBe("домат");
    }

    [Fact]
    public async Task Review_UnknownProduct_IsProductNotFound_AndAMissingTranslationIsTranslationMissing()
    {
        await StartBasketAsync();
        await WithDbAsync(db => db.ProductTranslations
            .Where(t => t.ProductId == ShoppingSeed.Salt && t.Lang == Language.Fi)
            .ExecuteDeleteAsync(Token));

        var unknown = await Hints(s => s.ReviewAsync(Review(Guid.NewGuid(), "x"), Token));
        var missingTerm = await Hints(s => s.ReviewAsync(Review(ShoppingSeed.Salt, "suola"), Token));
        var missingRemove = await Hints(s => s.ReviewAsync(Review(ShoppingSeed.Salt, removeTerm: true), Token));
        var packOnly = await Hints(s => s.ReviewAsync(Review(ShoppingSeed.Salt, pack: Quantity.Of(1, Unit.Kilogram), approve: true), Token));

        unknown.Outcome.ShouldBe(ShopHintReviewOutcome.ProductNotFound);
        unknown.Hints.ShouldBeNull();
        missingTerm.Outcome.ShouldBe(ShopHintReviewOutcome.TranslationMissing);
        missingRemove.Outcome.ShouldBe(ShopHintReviewOutcome.TranslationMissing);
        packOnly.Outcome.ShouldBe(ShopHintReviewOutcome.Done, "a pack needs no translation");
        packOnly.Hints!.ShopSearchTerm.ShouldBeNull();
        (await WithDbAsync(db => db.Products.Where(p => p.Id == ShoppingSeed.Salt).Select(p => p.TypicalPackStatus).SingleAsync(Token)))
            .ShouldBe(ShopHintStatus.Reviewed);
    }

    [Fact]
    public async Task Review_TranslationMissing_WritesNothing_EvenWhenAPackIsInTheSameReview()
    {
        await StartBasketAsync();
        await WithDbAsync(db => db.ProductTranslations
            .Where(t => t.ProductId == ShoppingSeed.Salt && t.Lang == Language.Fi)
            .ExecuteDeleteAsync(Token));

        var result = await Hints(s => s.ReviewAsync(Review(ShoppingSeed.Salt, "suola", pack: Quantity.Of(1, Unit.Kilogram)), Token));

        result.Outcome.ShouldBe(ShopHintReviewOutcome.TranslationMissing);
        (await WithDbAsync(db => db.Products.Where(p => p.Id == ShoppingSeed.Salt).Select(p => p.TypicalPack).SingleAsync(Token))).ShouldBeNull();
    }

    [Fact]
    public async Task Review_ReturnsTheListCount()
    {
        await StartBasketAsync();
        var (_, session) = await AccountAsync();
        await AddOkAsync(session.AccessToken, [ShoppingSeed.Soup], ShoppingSeed.Tomato);

        var result = await Hints(s => s.ReviewAsync(Review(ShoppingSeed.Tomato, "t"), Token));

        result.Hints!.ListCount.ShouldBe(1);
    }
}
