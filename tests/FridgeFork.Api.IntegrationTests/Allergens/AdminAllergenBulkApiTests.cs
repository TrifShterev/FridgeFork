using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Allergens;

/// <summary>
/// <c>POST /admin/allergens/confirm</c> (approve a review page at once), against a real SQL Server: mixed found and
/// unknown products, all-or-nothing validation, the audit rows and the in-memory catalogue.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class AdminAllergenBulkApiTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Bulk = "/api/v1/admin/allergens/confirm";
    private const string Action = "products.allergens-reviewed";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string _admin = null!;

    private Guid AdminId { get; set; }

    private async Task StartAsync(Func<FridgeFork.Infrastructure.Persistence.FridgeForkDbContext, Task>? seed = null)
    {
        await StartAsync(seed ?? (_ => Task.CompletedTask), null, null);
        var user = await App.CreateUserAsync(Roles.Admin);
        _admin = (await App.LoginAdminAsync(user)).AccessToken;
        AdminId = user.Id;
    }

    private Task<HttpResponseMessage> PostBulkAsync(object body, string? bearer = null) =>
        App.SendAsync(HttpMethod.Post, Bulk, body, bearer ?? _admin);

    private static object Item(Guid id, params string[] allergens) => new { productId = id, allergens };

    private async Task<T> WithDbAsync<T>(Func<FridgeFork.Infrastructure.Persistence.FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    [Fact]
    public async Task Guest_Is401_NonAdmin_Is403()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(db, "ffb:x", bg: "x"));
        var body = new { items = new[] { Item(product, "milk") } };

        using var guest = await App.SendAsync(HttpMethod.Post, Bulk, body);
        using var user = await PostBulkAsync(body, (await App.LoginAsync(await App.CreateUserAsync(Roles.User))).AccessToken);
        using var pro = await PostBulkAsync(body, (await App.LoginAsync(await App.CreateUserAsync(Roles.Pro))).AccessToken);

        guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        user.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        pro.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await App.AuditAsync(Action)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Mixed_FoundAndUnknown_Is200_InRequestOrder_NoStore_AndAuditsOnlyFound()
    {
        Guid oats = Guid.Empty, apple = Guid.Empty;
        var unknown1 = Guid.NewGuid();
        var unknown2 = Guid.NewGuid();
        await StartAsync(async db =>
        {
            oats = await AllergenSeed.AddProductAsync(
                db, "ffb:oats", "овес", "Oats", "Kaura", ClassificationStatus.Suggested, Allergen.Gluten | Allergen.Oats, "low", "maybe");
            apple = await AllergenSeed.AddProductAsync(db, "ffb:apple", "ябълка", "Apple", "Omena", ClassificationStatus.Suggested);
        });

        using var response = await PostBulkAsync(new
        {
            items = new[] { Item(unknown1, "milk"), Item(apple), Item(oats, "oats", "milk"), Item(unknown2) },
        });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        var json = await TestApp.JsonAsync(response);
        var items = json.GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("productId").GetGuid()).ShouldBe([apple, oats]);
        items.ShouldAllBe(i => i.GetProperty("status").GetString() == "confirmed");
        items[0].GetProperty("allergens").GetArrayLength().ShouldBe(0);
        items[1].GetProperty("allergens").EnumerateArray().Select(e => e.GetString()).ShouldBe(["gluten", "milk", "oats"]);
        items[1].GetProperty("draftConfidence").GetString().ShouldBe("low");
        json.GetProperty("notFound").EnumerateArray().Select(e => e.GetGuid()).ShouldBe([unknown1, unknown2]);

        var stored = await WithDbAsync(db => db.Products.AsNoTracking().Where(p => p.Id == apple || p.Id == oats).ToListAsync(Token));
        stored.ShouldAllBe(p => p.AllergenStatus == ClassificationStatus.Confirmed && p.AllergensReviewedBy == AdminId);
        stored.Single(p => p.Id == apple).Allergens.ShouldBe(Allergen.None);
        stored.Single(p => p.Id == oats).Allergens.ShouldBe(Allergen.Gluten | Allergen.Oats | Allergen.Milk);

        var audit = await App.AuditAsync(Action);
        audit.Count.ShouldBe(2);
        audit.Select(a => a.TargetId).ShouldBe([apple.ToString(), oats.ToString()], ignoreOrder: true);
        foreach (var entry in audit)
        {
            entry.ActorId.ShouldBe(AdminId);
            using var details = JsonDocument.Parse(entry.DetailsJson!);
            details.RootElement.GetProperty("bulk").GetBoolean().ShouldBeTrue();
        }
    }

    [Fact]
    public async Task UnclassifiedProduct_IsNotDrafted_StaysUnclassified_NoAudit_WhileSuggestedOnesInTheSameRequestAreConfirmed()
    {
        Guid undrafted = Guid.Empty, suggested = Guid.Empty;
        var unknown = Guid.NewGuid();
        await StartAsync(async db =>
        {
            undrafted = await AllergenSeed.AddProductAsync(db, "ffb:undrafted", bg: "u");
            suggested = await AllergenSeed.AddProductAsync(db, "ffb:suggested", bg: "s", status: ClassificationStatus.Suggested, allergens: Allergen.Fish, confidence: "high");
        });

        using var response = await PostBulkAsync(new { items = new[] { Item(undrafted, "milk"), Item(unknown), Item(suggested, "fish") } });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var json = await TestApp.JsonAsync(response);
        json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("productId").GetGuid()).ShouldBe([suggested]);
        json.GetProperty("notDrafted").EnumerateArray().Select(e => e.GetGuid()).ShouldBe([undrafted]);
        json.GetProperty("notFound").EnumerateArray().Select(e => e.GetGuid()).ShouldBe([unknown]);

        var stored = await WithDbAsync(db => db.Products.AsNoTracking().Where(p => p.Id == undrafted || p.Id == suggested).ToListAsync(Token));
        var u = stored.Single(p => p.Id == undrafted);
        u.AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);
        u.Allergens.ShouldBe(Allergen.None);
        u.AllergensReviewedAt.ShouldBeNull();
        stored.Single(p => p.Id == suggested).AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);

        var audit = (await App.AuditAsync(Action)).ShouldHaveSingleItem();
        audit.TargetId.ShouldBe(suggested.ToString());
    }

    [Fact]
    public async Task OneInvalidItem_Is400_AndNothingIsStored()
    {
        Guid a = Guid.Empty, b = Guid.Empty;
        await StartAsync(async db =>
        {
            a = await AllergenSeed.AddProductAsync(db, "ffb:a", bg: "a");
            b = await AllergenSeed.AddProductAsync(db, "ffb:b", bg: "b");
        });

        using var response = await PostBulkAsync(new { items = new[] { Item(a, "milk"), Item(b, "gluten") } });

        var fields = await response.ShouldBeValidationProblemAsync();
        fields.ShouldBe(["items[1].allergens"]);
        var stored = await WithDbAsync(db => db.Products.AsNoTracking().Where(p => p.Id == a || p.Id == b).ToListAsync(Token));
        stored.ShouldAllBe(p => p.AllergenStatus == ClassificationStatus.Unclassified);
        (await App.AuditAsync(Action)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ShapeErrors_Are400()
    {
        Guid a = Guid.Empty;
        await StartAsync(async db => a = await AllergenSeed.AddProductAsync(db, "ffb:a", bg: "a"));

        foreach (var body in new object[]
        {
            new { },
            new { items = Array.Empty<object>() },
            new { items = Enumerable.Range(0, 101).Select(_ => Item(Guid.NewGuid())).ToArray() },
            new { items = new[] { Item(a, "milk"), Item(a, "eggs") } },
            new { items = new[] { Item(Guid.Empty) } },
        })
        {
            using var response = await PostBulkAsync(body);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, JsonSerializer.Serialize(body).Length > 300 ? "101 items" : JsonSerializer.Serialize(body));
        }

        (await App.AuditAsync(Action)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ConfirmedSets_AreInTheCatalogueIndexRightAway()
    {
        Guid a = Guid.Empty, b = Guid.Empty;
        await StartAsync(async db =>
        {
            var recipe = await CatalogueSeed.AddRecipeAsync(db, "bulk-r1");
            a = await AllergenSeed.AddProductAsync(db, "ffb:a", bg: "a", status: ClassificationStatus.Suggested, allergens: Allergen.Fish, confidence: "high");
            b = await AllergenSeed.AddProductAsync(db, "ffb:b", bg: "b", status: ClassificationStatus.Suggested);
            var position = 2;
            foreach (var id in new[] { a, b })
            {
                db.RecipeIngredients.Add(new RecipeIngredient { Id = Guid.NewGuid(), RecipeId = recipe.Id, Position = position++, ProductId = id, Quantity = Quantity.Of(1, Unit.Piece) });
            }

            await db.SaveChangesAsync(Token);
        });
        using (var reload = await App.PostAsync("/api/v1/admin/catalogue/reload", bearer: _admin))
        {
            reload.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var index = App.Factory.Services.GetRequiredService<CatalogueIndex>();
        index.Current.Products[a].IsAllergenConfirmed.ShouldBeFalse();
        index.Current.Products[b].IsAllergenConfirmed.ShouldBeFalse();

        using var response = await PostBulkAsync(new { items = new[] { Item(a, "sesame"), Item(b, "walnut") } });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        index.Current.Products[a].Allergens.ShouldBe(Allergen.Sesame);
        index.Current.Products[a].IsAllergenConfirmed.ShouldBeTrue();
        index.Current.Products[b].Allergens.ShouldBe(Allergen.Nuts | Allergen.Walnut);
        index.Current.Products[b].IsAllergenConfirmed.ShouldBeTrue();
    }
}
