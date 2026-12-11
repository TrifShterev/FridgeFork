using System.Text.Json;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Admin.Allergens;
using FridgeFork.Application.Common;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Tests.Support;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using static FridgeFork.Application.Tests.Support.TestCatalogue;

namespace FridgeFork.Application.Tests.Allergens;

/// <summary>The bulk allergen confirmation: request validators and the handler. Pure: fake store, audit and caller.</summary>
public sealed class ConfirmProductAllergensBulkTests
{
    private static ConfirmProductAllergensBulkItem Item(Guid id, params string[] allergens) => new(id, allergens);

    private static ConfirmProductAllergensBulkItem Item(string key, params string[] allergens) => new(P(key), allergens);

    private static string[] Keys(IEnumerable<FluentValidation.Results.ValidationFailure> errors) =>
        [.. errors.Select(e => CamelCasePath(e.PropertyName)).Distinct()];

    /// <summary>What the API sends: each dotted segment starts lower-case (<c>Items[1].Allergens</c> → <c>items[1].allergens</c>).</summary>
    private static string CamelCasePath(string path) =>
        string.Join('.', path.Split('.').Select(s => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..]));

    private static FluentValidation.Results.ValidationResult Validate(IReadOnlyList<ConfirmProductAllergensBulkItem>? items) =>
        new ConfirmProductAllergensBulkRequestValidator().Validate(new ConfirmProductAllergensBulkRequest(items));

    // ---------------------------------------------------------------- request validator

    [Fact]
    public void Items_Null_IsRejectedOnItems() => Keys(Validate(null).Errors).ShouldBe(["items"]);

    [Fact]
    public void Items_Empty_IsRejectedOnItems() => Keys(Validate([]).Errors).ShouldBe(["items"]);

    [Fact]
    public void Items_101_IsRejectedOnItems() =>
        Keys(Validate([.. Enumerable.Range(0, 101).Select(i => Item("p" + i))]).Errors).ShouldBe(["items"]);

    [Fact]
    public void Items_100_IsValid() =>
        Validate([.. Enumerable.Range(0, 100).Select(i => Item("p" + i, "milk"))]).IsValid.ShouldBeTrue();

    [Fact]
    public void DuplicateProductId_IsRejectedOnItems_AndListsTheId()
    {
        var result = Validate([Item("a", "milk"), Item("b"), Item("a", "eggs")]);

        result.IsValid.ShouldBeFalse();
        Keys(result.Errors).ShouldBe(["items"]);
        result.Errors.Single().ErrorMessage.ShouldContain(P("a").ToString());
    }

    [Fact]
    public void DuplicateEmptyGuid_IsOnlyReportedPerItemProductId()
    {
        var result = Validate([Item(Guid.Empty), Item(Guid.Empty)]);

        result.IsValid.ShouldBeFalse();
        Keys(result.Errors).ShouldBe(["items[0].productId", "items[1].productId"]);
    }

    [Fact]
    public void NullItem_IsRejectedOnItsIndex()
    {
        var result = Validate([Item("a"), null!]);

        Keys(result.Errors).ShouldBe(["items[1]"]);
    }

    [Fact]
    public void EmptyProductId_IsRejectedOnItsProductId() =>
        Keys(Validate([Item("a"), Item(Guid.Empty)]).Errors).ShouldBe(["items[1].productId"]);

    [Fact]
    public void ItemAllergens_Null_IsRejectedOnItemAllergens() =>
        Keys(Validate([new ConfirmProductAllergensBulkItem(P("a"), null)]).Errors).ShouldBe(["items[0].allergens"]);

    [Fact]
    public void ItemAllergens_MoreThan64_IsRejectedOnItemAllergens() =>
        Keys(Validate([Item("a"), Item("b", [.. Enumerable.Repeat("milk", 65)])]).Errors).ShouldBe(["items[1].allergens"]);

    [Theory]
    [InlineData("unobtainium")]
    [InlineData("Milk")]
    [InlineData("gluten")]
    [InlineData("nuts")]
    [InlineData("nuts,milk")]
    public void ItemAllergens_Invalid_IsRejectedOnItemAllergens(string csv) =>
        Keys(Validate([Item("a", "eggs"), Item("b", csv.Split(','))]).Errors).ShouldBe(["items[1].allergens"]);

    [Theory]
    [InlineData("")]
    [InlineData("gluten,rye")]
    [InlineData("nuts,walnut,eggs")]
    [InlineData("wheat")]
    public void ItemAllergens_Valid_Passes(string csv) =>
        Validate([Item("a", csv.Length == 0 ? [] : csv.Split(','))]).IsValid.ShouldBeTrue();

    [Fact]
    public void SingleValidator_KeysAndMessages_AreUnchanged()
    {
        var validator = new ConfirmProductAllergensRequestValidator();

        var missing = validator.Validate(new ConfirmProductAllergensRequest(null));
        Keys(missing.Errors).ShouldBe(["allergens"]);
        missing.Errors.Single().ErrorMessage.ShouldBe("'allergens' is required (an empty list means none of the 14).");

        var gluten = validator.Validate(new ConfirmProductAllergensRequest(["gluten"]));
        Keys(gluten.Errors).ShouldBe(["allergens"]);
        gluten.Errors.Single().ErrorMessage.ShouldStartWith("'gluten' needs at least one cereal");

        var unknown = validator.Validate(new ConfirmProductAllergensRequest(["zzz"]));
        Keys(unknown.Errors).ShouldBe(["allergens"]);
        unknown.Errors.Single().ErrorMessage.ShouldBe("Not allergen codes: 'zzz'.");
    }


    // ---------------------------------------------------------------- handler fakes

    private sealed class Caller(bool admin = true, bool signedIn = true) : ICurrentUser
    {
        public static readonly Guid Id = Guid.Parse("dddddddd-0000-0000-0000-0000000000a1");

        public bool IsAuthenticated => signedIn;

        public Guid? UserId => signedIn ? Id : null;

        public Guid? SessionId => null;

        public bool IsInRole(string role) => admin && role is Roles.Admin or Roles.Pro or Roles.User;

        public bool HasMultiFactor => true;

        public bool HasOpsKey => false;

        public string? IpAddress => "10.0.0.1";
    }

    /// <summary>
    /// An in-memory <see cref="IProductAllergenStore"/> that follows the port's contract: NotFound, then NotDrafted when
    /// <c>RequireDraft</c> and Unclassified, else the audit factory is called once and the product is confirmed.
    /// </summary>
    private sealed class FakeStore : IProductAllergenStore
    {
        private readonly Dictionary<Guid, (ClassificationStatus Status, Allergen Allergens, string? Confidence)> _products = [];

        public List<AllergenConfirmation> Calls { get; } = [];

        public List<AuditEntry> Entries { get; } = [];

        public void Add(string key, ClassificationStatus status, Allergen allergens = Allergen.None, string? confidence = null) =>
            _products[P(key)] = (status, allergens, confidence);

        public Task<AllergenReviewPage> ListAsync(AllergenReviewQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AllergenConfirmResult> ConfirmAsync(AllergenConfirmation confirmation, CancellationToken cancellationToken)
        {
            Calls.Add(confirmation);
            if (!_products.TryGetValue(confirmation.ProductId, out var p))
            {
                return Task.FromResult(new AllergenConfirmResult(AllergenConfirmOutcome.NotFound, Allergen.None, ClassificationStatus.Unclassified, null));
            }

            if (confirmation.RequireDraft && p.Status == ClassificationStatus.Unclassified)
            {
                return Task.FromResult(new AllergenConfirmResult(AllergenConfirmOutcome.NotDrafted, p.Allergens, p.Status, null));
            }

            Entries.Add(confirmation.Audit(new AllergenAuditFacts(p.Allergens, p.Status, confirmation.Allergens, p.Confidence)));
            _products[confirmation.ProductId] = (ClassificationStatus.Confirmed, confirmation.Allergens, p.Confidence);
            var after = new AllergenReviewRecord(
                confirmation.ProductId, null, "bg", "en", "fi", 3, confirmation.Allergens, ClassificationStatus.Confirmed, p.Confidence, "why", confirmation.NowUtc);
            return Task.FromResult(new AllergenConfirmResult(AllergenConfirmOutcome.Confirmed, p.Allergens, p.Status, after));
        }
    }

    private sealed record Setup(FakeStore Store, CatalogueIndex Index, ConfirmProductAllergensBulkHandler Bulk, ConfirmProductAllergensHandler Single);

    /// <summary>Catalogue and store both know <paramref name="keys"/>; every product starts Suggested unless changed via the store.</summary>
    private static Setup Make(Caller? caller = null, params string[] keys)
    {
        var index = new TestCatalogue().Products(keys).Recipe("x", Course.Main, "x", keys.Length > 0 ? [keys[0]] : []).Index();
        var store = new FakeStore();
        foreach (var key in keys)
        {
            store.Add(key, ClassificationStatus.Suggested);
        }

        var time = TimeProvider.System;
        caller ??= new Caller();
        return new Setup(
            store,
            index,
            new ConfirmProductAllergensBulkHandler(store, index, caller, time),
            new ConfirmProductAllergensHandler(store, index, caller, time));
    }

    private static ConfirmProductAllergensBulkRequest Req(params ConfirmProductAllergensBulkItem[] items) => new(items);

    private static ConfirmProductAllergensCommand Cmd(string key, params string[] allergens) =>
        new(P(key), new ConfirmProductAllergensRequest(allergens));

    private static string[] Codes(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    // ---------------------------------------------------------------- handler

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Handler_RequiresAdmin(bool admin, bool signedIn)
    {
        var s = Make(new Caller(admin, signedIn), "a");

        await Should.ThrowAsync<AccessDeniedException>(() => s.Bulk.HandleAsync(Req(Item("a")), CancellationToken.None));

        s.Store.Calls.ShouldBeEmpty();
        s.Store.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handler_ConfirmsEachFoundItemInOrder_PatchesIndex_AndAuditsOncePerProductWithBulk()
    {
        var s = Make(null, "a", "b", "c");

        var result = await s.Bulk.HandleAsync(
            Req(Item("b", "milk"), Item("a", "wheat"), Item("c")), CancellationToken.None);

        s.Store.Calls.Select(c => c.ProductId).ShouldBe([P("b"), P("a"), P("c")]);
        s.Store.Calls.Select(c => c.ReviewedBy).Distinct().ShouldBe([Caller.Id]);
        result.Items.Select(i => i.ProductId).ShouldBe([P("b"), P("a"), P("c")]);
        result.NotFound.ShouldBeEmpty();
        result.NotDrafted.ShouldBeEmpty();

        s.Index.Current.Products[P("b")].Allergens.ShouldBe(Allergen.Milk);
        s.Index.Current.Products[P("b")].IsAllergenConfirmed.ShouldBeTrue();
        s.Index.Current.Products[P("a")].Allergens.ShouldBe(Allergen.Gluten | Allergen.Wheat);
        s.Index.Current.Products[P("c")].Allergens.ShouldBe(Allergen.None);
        s.Index.Current.Products[P("c")].IsAllergenConfirmed.ShouldBeTrue();

        s.Store.Entries.Count.ShouldBe(3);
        s.Store.Entries.Select(e => e.TargetId).ShouldBe([P("b").ToString(), P("a").ToString(), P("c").ToString()]);
        foreach (var entry in s.Store.Entries)
        {
            entry.Action.ShouldBe(AuditActions.ProductAllergensReviewed);
            entry.ActorId.ShouldBe(Caller.Id);
            using var json = JsonDocument.Parse(entry.DetailsJson!);
            json.RootElement.GetProperty("bulk").GetBoolean().ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Handler_Bulk_AlwaysSendsRequireDraft_AndSingleNever()
    {
        var s = Make(null, "a", "b", "c");

        await s.Bulk.HandleAsync(Req(Item("a", "milk"), Item("b"), Item(Guid.NewGuid(), "eggs")), CancellationToken.None);
        s.Store.Calls.ShouldNotBeEmpty();
        s.Store.Calls.ShouldAllBe(c => c.RequireDraft);

        s.Store.Calls.Clear();
        await s.Single.HandleAsync(Cmd("c", "milk"), CancellationToken.None);
        s.Store.Calls.ShouldHaveSingleItem().RequireDraft.ShouldBeFalse();
    }

    [Fact]
    public async Task Handler_UnknownIds_AreNotFound_NoAuditNoIndexPatch()
    {
        var s = Make(null, "a");
        var unknown = Guid.Parse("99999999-0000-0000-0000-000000000001");

        var result = await s.Bulk.HandleAsync(Req(Item(unknown, "milk"), Item("a", "eggs")), CancellationToken.None);

        result.NotFound.ShouldBe([unknown]);
        result.Items.Select(i => i.ProductId).ShouldBe([P("a")]);
        s.Store.Entries.ShouldHaveSingleItem().TargetId.ShouldBe(P("a").ToString());
        s.Index.Current.Products.ContainsKey(unknown).ShouldBeFalse();
    }

    [Fact]
    public async Task Handler_MixedPage_GivesThreeListsInRequestOrder_AndPatchesOnlyConfirmed()
    {
        var s = Make(null, "u1", "s1", "u2", "s2", "s3");
        s.Store.Add("u1", ClassificationStatus.Unclassified);
        s.Store.Add("u2", ClassificationStatus.Unclassified);
        var missing1 = Guid.Parse("99999999-0000-0000-0000-000000000001");
        var missing2 = Guid.Parse("99999999-0000-0000-0000-000000000002");

        var result = await s.Bulk.HandleAsync(
            Req(
                Item("u2", "milk"),
                Item(missing2, "eggs"),
                Item("s2", "fish"),
                Item("u1"),
                Item(missing1),
                Item("s1", "eggs"),
                Item("s3")),
            CancellationToken.None);

        result.Items.Select(i => i.ProductId).ShouldBe([P("s2"), P("s1"), P("s3")]);
        result.NotFound.ShouldBe([missing2, missing1]);
        result.NotDrafted.ShouldBe([P("u2"), P("u1")]);

        // Nothing patched for the skipped ones: unclassified products stay unconfirmed with no allergens.
        foreach (var key in new[] { "u1", "u2" })
        {
            s.Index.Current.Products[P(key)].IsAllergenConfirmed.ShouldBeFalse(key);
            s.Index.Current.Products[P(key)].Allergens.ShouldBe(Allergen.None, key);
        }

        s.Index.Current.Products.ContainsKey(missing1).ShouldBeFalse();
        s.Index.Current.Products.ContainsKey(missing2).ShouldBeFalse();
        s.Index.Current.Products[P("s2")].Allergens.ShouldBe(Allergen.Fish);
        s.Store.Entries.Select(e => e.TargetId).ShouldBe([P("s2").ToString(), P("s1").ToString(), P("s3").ToString()]);
    }

    [Fact]
    public async Task Handler_OnlyUndrafted_ReturnsEmptyItems_AndWritesNothing()
    {
        var s = Make(null, "u");
        s.Store.Add("u", ClassificationStatus.Unclassified);

        var result = await s.Bulk.HandleAsync(Req(Item("u")), CancellationToken.None);

        result.Items.ShouldBeEmpty();
        result.NotFound.ShouldBeEmpty();
        result.NotDrafted.ShouldBe([P("u")]);
        s.Store.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handler_NormalizesCerealAndNut()
    {
        var s = Make(null, "a", "b");

        await s.Bulk.HandleAsync(Req(Item("a", "rye"), Item("b", "walnut")), CancellationToken.None);

        s.Store.Calls[0].Allergens.ShouldBe(Allergen.Gluten | Allergen.Rye);
        s.Store.Calls[1].Allergens.ShouldBe(Allergen.Nuts | Allergen.Walnut);
    }

    [Fact]
    public async Task Handler_InvalidDirectCalls_ThrowArgumentException_BeforeAnyStoreCall()
    {
        var s = Make(null, "a", "b");
        var invalid = new ConfirmProductAllergensBulkRequest[]
        {
            new(null),
            Req(),
            Req([.. Enumerable.Range(0, 101).Select(i => Item("p" + i))]),
            Req(Item(Guid.Empty)),
            Req(null!),
            Req(Item("a", "milk"), Item("a", "eggs")),
            Req(Item("a", "milk"), Item("b", "gluten")),
        };

        foreach (var request in invalid)
        {
            await Should.ThrowAsync<ArgumentException>(() => s.Bulk.HandleAsync(request, CancellationToken.None));
        }

        s.Store.Calls.ShouldBeEmpty();
        s.Store.Entries.ShouldBeEmpty();
    }

    // ---------------------------------------------------------------- single handler

    [Fact]
    public async Task SingleHandler_Unknown_Is404_AndItsAuditHasNoBulk()
    {
        var s = Make(null, "a");

        await Should.ThrowAsync<EntityNotFoundException>(() =>
            s.Single.HandleAsync(new ConfirmProductAllergensCommand(Guid.NewGuid(), new ConfirmProductAllergensRequest(["milk"])), CancellationToken.None));
        s.Store.Entries.ShouldBeEmpty();

        await s.Single.HandleAsync(Cmd("a", "milk"), CancellationToken.None);

        using var json = JsonDocument.Parse(s.Store.Entries.Single().DetailsJson!);
        json.RootElement.TryGetProperty("bulk", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task SingleHandler_ConfirmsAnUnclassifiedProduct_WithRequireDraftFalse()
    {
        var s = Make(null, "u");
        s.Store.Add("u", ClassificationStatus.Unclassified);

        var row = await s.Single.HandleAsync(Cmd("u", "eggs"), CancellationToken.None);

        row.Status.ShouldBe(AllergenReviewState.Confirmed);
        s.Store.Calls.ShouldHaveSingleItem().RequireDraft.ShouldBeFalse();
        s.Index.Current.Products[P("u")].Allergens.ShouldBe(Allergen.Eggs);
        s.Index.Current.Products[P("u")].IsAllergenConfirmed.ShouldBeTrue();
    }

    /// <summary>A store that wrongly refuses an undrafted product on the single path.</summary>
    private sealed class RefusingStore : IProductAllergenStore
    {
        public Task<AllergenReviewPage> ListAsync(AllergenReviewQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AllergenConfirmResult> ConfirmAsync(AllergenConfirmation confirmation, CancellationToken cancellationToken) =>
            Task.FromResult(new AllergenConfirmResult(AllergenConfirmOutcome.NotDrafted, Allergen.None, ClassificationStatus.Unclassified, null));
    }

    [Fact]
    public async Task SingleHandler_NotDraftedResult_ThrowsInvalidOperation_AndPatchesNothing()
    {
        var index = new TestCatalogue().Products("a").Recipe("x", Course.Main, "x", ["a"]).Index();
        var handler = new ConfirmProductAllergensHandler(new RefusingStore(), index, new Caller(), TimeProvider.System);

        await Should.ThrowAsync<InvalidOperationException>(() => handler.HandleAsync(Cmd("a", "milk"), CancellationToken.None));

        index.Current.Products[P("a")].IsAllergenConfirmed.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- audit payload (composed by the Application)

    [Fact]
    public async Task Audit_Bulk_CarriesOldNewStatusBeforeConfidenceBulk_ActorTargetIp()
    {
        var s = Make(null, "a");
        s.Store.Add("a", ClassificationStatus.Suggested, Allergen.Milk, "low");

        await s.Bulk.HandleAsync(Req(Item("a", "eggs")), CancellationToken.None);

        var entry = s.Store.Entries.Single();
        entry.Action.ShouldBe(AuditActions.ProductAllergensReviewed);
        entry.ActorId.ShouldBe(Caller.Id);
        entry.TargetType.ShouldBe("Product");
        entry.TargetId.ShouldBe(P("a").ToString());
        entry.Ip.ShouldBe("10.0.0.1");
        using var json = JsonDocument.Parse(entry.DetailsJson!);
        var root = json.RootElement;
        Codes(root.GetProperty("old")).ShouldBe(["milk"]);
        Codes(root.GetProperty("new")).ShouldBe(["eggs"]);
        root.GetProperty("statusBefore").GetString().ShouldBe("Suggested");
        root.GetProperty("draftConfidence").GetString().ShouldBe("low");
        root.GetProperty("bulk").GetBoolean().ShouldBeTrue();
    }

    [Fact]
    public async Task Audit_Single_HasNoBulkKey_AndNullConfidenceWhenThereIsNoDraftNote()
    {
        var s = Make(null, "a");
        s.Store.Add("a", ClassificationStatus.Confirmed, Allergen.Fish, null);

        await s.Single.HandleAsync(Cmd("a"), CancellationToken.None);

        using var json = JsonDocument.Parse(s.Store.Entries.Single().DetailsJson!);
        var root = json.RootElement;
        Codes(root.GetProperty("old")).ShouldBe(["fish"]);
        root.GetProperty("new").GetArrayLength().ShouldBe(0);
        root.GetProperty("statusBefore").GetString().ShouldBe("Confirmed");
        root.GetProperty("draftConfidence").ValueKind.ShouldBe(JsonValueKind.Null);
        root.TryGetProperty("bulk", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Audit_OldIsEmpty_WhenTheStatusBeforeIsUnclassified_EvenIfBitsAreSet()
    {
        var s = Make(null, "u");
        s.Store.Add("u", ClassificationStatus.Unclassified, Allergen.Milk);

        await s.Single.HandleAsync(Cmd("u", "eggs"), CancellationToken.None);

        using var json = JsonDocument.Parse(s.Store.Entries.Single().DetailsJson!);
        json.RootElement.GetProperty("old").GetArrayLength().ShouldBe(0);
        json.RootElement.GetProperty("statusBefore").GetString().ShouldBe("Unclassified");
        Codes(json.RootElement.GetProperty("new")).ShouldBe(["eggs"]);
    }
}
