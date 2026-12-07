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

    private sealed class FakeStore(params Guid[] existing) : IProductAllergenStore
    {
        public List<AllergenConfirmation> Confirmed { get; } = [];

        public Task<AllergenReviewPage> ListAsync(AllergenReviewQuery query, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AllergenConfirmResult> ConfirmAsync(AllergenConfirmation confirmation, CancellationToken cancellationToken)
        {
            Confirmed.Add(confirmation);
            if (!existing.Contains(confirmation.ProductId))
            {
                return Task.FromResult(new AllergenConfirmResult(false, Allergen.None, ClassificationStatus.Unclassified, null));
            }

            var after = new AllergenReviewRecord(
                confirmation.ProductId, null, "bg", "en", "fi", 3, confirmation.Allergens, ClassificationStatus.Confirmed, "low", "why", confirmation.NowUtc);
            return Task.FromResult(new AllergenConfirmResult(true, Allergen.Milk, ClassificationStatus.Suggested, after));
        }
    }

    private sealed class Audit : IAuditLogWriter
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed record Setup(FakeStore Store, Audit Audit, CatalogueIndex Index, ConfirmProductAllergensBulkHandler Bulk, ConfirmProductAllergensHandler Single);

    private static Setup Make(Caller? caller = null, params string[] existingKeys)
    {
        var index = new TestCatalogue().Products(existingKeys).Recipe("x", Course.Main, "x", existingKeys.Length > 0 ? [existingKeys[0]] : []).Index();
        var store = new FakeStore([.. existingKeys.Select(P)]);
        var audit = new Audit();
        var time = TimeProvider.System;
        caller ??= new Caller();
        return new Setup(
            store,
            audit,
            index,
            new ConfirmProductAllergensBulkHandler(store, index, audit, caller, time),
            new ConfirmProductAllergensHandler(store, index, audit, caller, time));
    }

    private static ConfirmProductAllergensBulkRequest Req(params ConfirmProductAllergensBulkItem[] items) => new(items);

    // ---------------------------------------------------------------- handler

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Handler_RequiresAdmin(bool admin, bool signedIn)
    {
        var s = Make(new Caller(admin, signedIn), "a");

        await Should.ThrowAsync<AccessDeniedException>(() => s.Bulk.HandleAsync(Req(Item("a")), CancellationToken.None));

        s.Store.Confirmed.ShouldBeEmpty();
        s.Audit.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task Handler_ConfirmsEachFoundItemInOrder_PatchesIndex_AndAuditsOncePerProductWithBulk()
    {
        var s = Make(null, "a", "b", "c");

        var result = await s.Bulk.HandleAsync(
            Req(Item("b", "milk"), Item("a", "wheat"), Item("c")), CancellationToken.None);

        s.Store.Confirmed.Select(c => c.ProductId).ShouldBe([P("b"), P("a"), P("c")]);
        s.Store.Confirmed.Select(c => c.ReviewedBy).Distinct().ShouldBe([Caller.Id]);
        result.Items.Select(i => i.ProductId).ShouldBe([P("b"), P("a"), P("c")]);
        result.NotFound.ShouldBeEmpty();

        s.Index.Current.Products[P("b")].Allergens.ShouldBe(Allergen.Milk);
        s.Index.Current.Products[P("b")].IsAllergenConfirmed.ShouldBeTrue();
        s.Index.Current.Products[P("a")].Allergens.ShouldBe(Allergen.Gluten | Allergen.Wheat);
        s.Index.Current.Products[P("c")].Allergens.ShouldBe(Allergen.None);
        s.Index.Current.Products[P("c")].IsAllergenConfirmed.ShouldBeTrue();

        s.Audit.Entries.Count.ShouldBe(3);
        s.Audit.Entries.Select(e => e.TargetId).ShouldBe([P("b").ToString(), P("a").ToString(), P("c").ToString()]);
        foreach (var entry in s.Audit.Entries)
        {
            entry.Action.ShouldBe(AuditActions.ProductAllergensReviewed);
            entry.ActorId.ShouldBe(Caller.Id);
            using var json = JsonDocument.Parse(entry.DetailsJson!);
            json.RootElement.GetProperty("bulk").GetBoolean().ShouldBeTrue();
        }
    }

    [Fact]
    public async Task Handler_UnknownIds_AreNotFound_NoAuditNoIndexPatch()
    {
        var s = Make(null, "a");
        var unknown = Guid.Parse("99999999-0000-0000-0000-000000000001");

        var result = await s.Bulk.HandleAsync(Req(Item(unknown, "milk"), Item("a", "eggs")), CancellationToken.None);

        result.NotFound.ShouldBe([unknown]);
        result.Items.Select(i => i.ProductId).ShouldBe([P("a")]);
        s.Audit.Entries.ShouldHaveSingleItem().TargetId.ShouldBe(P("a").ToString());
        s.Index.Current.Products.ContainsKey(unknown).ShouldBeFalse();
    }

    [Fact]
    public async Task Handler_NormalizesCerealAndNut()
    {
        var s = Make(null, "a", "b");

        await s.Bulk.HandleAsync(Req(Item("a", "rye"), Item("b", "walnut")), CancellationToken.None);

        s.Store.Confirmed[0].Allergens.ShouldBe(Allergen.Gluten | Allergen.Rye);
        s.Store.Confirmed[1].Allergens.ShouldBe(Allergen.Nuts | Allergen.Walnut);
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

        s.Store.Confirmed.ShouldBeEmpty();
        s.Audit.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task SingleHandler_Unknown_Is404_AndItsAuditHasNoBulk()
    {
        var s = Make(null, "a");

        await Should.ThrowAsync<EntityNotFoundException>(() =>
            s.Single.HandleAsync(new ConfirmProductAllergensCommand(Guid.NewGuid(), new ConfirmProductAllergensRequest(["milk"])), CancellationToken.None));
        s.Audit.Entries.ShouldBeEmpty();

        await s.Single.HandleAsync(new ConfirmProductAllergensCommand(P("a"), new ConfirmProductAllergensRequest(["milk"])), CancellationToken.None);

        using var json = JsonDocument.Parse(s.Audit.Entries.Single().DetailsJson!);
        json.RootElement.TryGetProperty("bulk", out _).ShouldBeFalse();
    }
}
