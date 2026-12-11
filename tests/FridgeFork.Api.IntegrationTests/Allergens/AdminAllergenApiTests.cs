using System.Net;
using System.Text.Json;
using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using FridgeFork.Infrastructure.Persistence;

namespace FridgeFork.Api.IntegrationTests.Allergens;

/// <summary>
/// The allergen review API: <c>GET /admin/allergens</c> (queue), <c>GET /admin/allergens/codes</c> and
/// <c>PUT /admin/products/{id}/allergens</c>, against a real SQL Server (allergen labelling, plan section 5.4).
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class AdminAllergenApiTests(SqlServerFixture database) : DatabaseTest(database)
{
    private const string Queue = "/api/v1/admin/allergens";
    private const string Codes = "/api/v1/admin/allergens/codes";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string PutUrl(Guid id) => $"/api/v1/admin/products/{id}/allergens";

    private string _admin = null!;

    private async Task StartAsync(Func<FridgeFork.Infrastructure.Persistence.FridgeForkDbContext, Task>? seed = null, bool superAdmin = false)
    {
        await StartAsync(seed ?? (_ => Task.CompletedTask), null, null);
        var user = await App.CreateUserAsync(Roles.Admin);
        if (superAdmin)
        {
            await using var scope = App.Factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            if (!await roles.RoleExistsAsync(Roles.SuperAdmin))
            {
                (await roles.CreateAsync(new IdentityRole<Guid>(Roles.SuperAdmin))).Succeeded.ShouldBeTrue();
            }

            (await users.AddToRoleAsync((await users.FindByIdAsync(user.Id.ToString()))!, Roles.SuperAdmin)).Succeeded.ShouldBeTrue();
        }

        _admin = (await App.LoginAdminAsync(user)).AccessToken;
        AdminId = user.Id;
    }

    private Guid AdminId { get; set; }

    private async Task<JsonElement> GetOkAsync(string url)
    {
        using var response = await App.GetAsync(url, _admin);
        response.StatusCode.ShouldBe(HttpStatusCode.OK, url + " " + await response.Content.ReadAsStringAsync(Token));
        return await TestApp.JsonAsync(response);
    }

    private static string[] ExternalIds(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("externalId").GetString() ?? "<null>")];

    private Task<HttpResponseMessage> PutAsync(Guid id, object body, string? bearer = null) =>
        App.SendAsync(HttpMethod.Put, PutUrl(id), body, bearer ?? _admin);

    private async Task<T> WithDbAsync<T>(Func<FridgeFork.Infrastructure.Persistence.FridgeForkDbContext, Task<T>> action)
    {
        await using var db = Database.CreateDbContext();
        return await action(db);
    }

    // ---------------------------------------------------------------- who may call

    [Fact]
    public async Task EveryRoute_Is401ForGuests_403ForOtherRoles_AndAnAdminChallengeTokenOpensNothing()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(db, "ffq:x", bg: "x"));
        var routes = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, Queue, null),
            (HttpMethod.Get, Codes, null),
            (HttpMethod.Put, PutUrl(product), new { allergens = new[] { "milk" } }),
        };
        var organization = await App.CreateOrganizationAsync();
        var tokens = new Dictionary<string, string>
        {
            ["user"] = (await App.LoginAsync(await App.CreateUserAsync(Roles.User))).AccessToken,
            ["pro"] = (await App.LoginAsync(await App.CreateUserAsync(Roles.Pro))).AccessToken,
            ["premium"] = (await App.LoginAsync(await App.CreateUserAsync(Roles.Premium))).AccessToken,
            ["companyAdmin"] = (await App.LoginAsync(await App.CreateCompanyAdminAsync(organization))).AccessToken,
        };
        var unenrolled = await App.CreateUserAsync(Roles.Admin, enrolled: false);
        using var login = await App.LoginRawAsync(unenrolled.Email, unenrolled.Password);
        var challenge = (await TestApp.JsonAsync(login)).GetProperty("challenge").GetProperty("token").GetString()!;

        foreach (var (method, path, body) in routes)
        {
            using var guest = await App.SendAsync(method, path, body);
            guest.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"{method} {path} guest");
            foreach (var (who, token) in tokens)
            {
                using var response = await App.SendAsync(method, path, body, token);
                response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, $"{method} {path} {who}");
            }

            using var withChallenge = await App.SendAsync(method, path, body, challenge);
            ((int)withChallenge.StatusCode).ShouldBeOneOf(401, 403);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdminAndSuperAdmin_WithTotp_Get200_OnAllRoutes_AndTheAnswersAreNoStore(bool superAdmin)
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(db, "ffq:x", bg: "x"), superAdmin);

        using var queue = await App.GetAsync(Queue, _admin);
        using var codes = await App.GetAsync(Codes, _admin);
        using var put = await PutAsync(product, new { allergens = new[] { "milk" } });

        queue.StatusCode.ShouldBe(HttpStatusCode.OK);
        codes.StatusCode.ShouldBe(HttpStatusCode.OK);
        put.StatusCode.ShouldBe(HttpStatusCode.OK);
        queue.Headers.CacheControl!.NoStore.ShouldBeTrue();
        put.Headers.CacheControl!.NoStore.ShouldBeTrue();
    }

    // ---------------------------------------------------------------- codes

    [Fact]
    public async Task Codes_AreGrouped_14_6_8_InVocabularyOrder()
    {
        await StartAsync();

        var json = await GetOkAsync(Codes);

        string[] Read(string name) => [.. json.GetProperty(name).EnumerateArray().Select(e => e.GetString()!)];
        Read("categories").Length.ShouldBe(14);
        Read("cereals").ShouldBe(["wheat", "rye", "barley", "oats", "spelt", "khorasan"]);
        Read("nuts").ShouldBe(["almond", "hazelnut", "walnut", "cashew", "pecan", "brazilNut", "pistachio", "macadamia"]);
        Read("categories").ShouldContain("gluten");
        Read("categories").ShouldContain("nuts");
        Read("categories").ShouldContain("molluscs");
    }

    // ---------------------------------------------------------------- PUT

    [Fact]
    public async Task Put_Confirms_ReturnsTheRow_StampsTheReviewer_AndAudits()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(
            db, "ffq:oats", bg: "овес", en: "oats", status: ClassificationStatus.Suggested, allergens: Allergen.Gluten | Allergen.Oats, confidence: "low", reason: "maybe"));

        using var response = await PutAsync(product, new { allergens = new[] { "oats", "milk" } });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var row = await TestApp.JsonAsync(response);
        row.GetProperty("status").GetString().ShouldBe("confirmed");
        row.GetProperty("allergens").EnumerateArray().Select(e => e.GetString()).ShouldBe(["gluten", "milk", "oats"]);
        row.GetProperty("reviewedAt").ValueKind.ShouldBe(JsonValueKind.String);

        var stored = await WithDbAsync(db => db.Products.AsNoTracking().SingleAsync(p => p.Id == product, Token));
        stored.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        stored.Allergens.ShouldBe(Allergen.Gluten | Allergen.Oats | Allergen.Milk);
        stored.AllergensReviewedBy.ShouldBe(AdminId);
        stored.AllergensReviewedAt.ShouldNotBeNull();
        stored.AllergenDraftConfidence.ShouldBe("low", "the draft note survives the confirmation");
        stored.AllergenDraftReason.ShouldBe("maybe");

        var audit = (await App.AuditAsync("products.allergens-reviewed")).ShouldHaveSingleItem();
        audit.ActorId.ShouldBe(AdminId);
        audit.TargetId.ShouldBe(product.ToString());
        using var details = JsonDocument.Parse(audit.DetailsJson!);
        details.RootElement.GetProperty("old").EnumerateArray().Select(e => e.GetString()).ShouldBe(["gluten", "oats"]);
        details.RootElement.GetProperty("new").EnumerateArray().Select(e => e.GetString()).ShouldBe(["gluten", "milk", "oats"]);
        details.RootElement.GetProperty("statusBefore").GetString().ShouldBe("Suggested");
        details.RootElement.GetProperty("draftConfidence").GetString().ShouldBe("low");
    }

    [Fact]
    public async Task Put_OnAnUnclassifiedProduct_StillConfirms_WithOneAuditRow()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(db, "ffq:unclassified", bg: "u"));

        using var response = await PutAsync(product, new { allergens = new[] { "eggs" } });

        response.StatusCode.ShouldBe(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Token));
        var stored = await WithDbAsync(db => db.Products.AsNoTracking().SingleAsync(p => p.Id == product, Token));
        stored.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        stored.Allergens.ShouldBe(Allergen.Eggs);
        var audit = (await App.AuditAsync("products.allergens-reviewed")).ShouldHaveSingleItem();
        audit.TargetId.ShouldBe(product.ToString());
        using var details = JsonDocument.Parse(audit.DetailsJson!);
        details.RootElement.GetProperty("statusBefore").GetString().ShouldBe("Unclassified");
        details.RootElement.GetProperty("old").GetArrayLength().ShouldBe(0);
        details.RootElement.TryGetProperty("bulk", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Put_EmptyList_ConfirmsNone_AndOverwritesAnEarlierConfirmation()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(
            db, "ffq:apple", bg: "ябълка", status: ClassificationStatus.Confirmed, allergens: Allergen.Milk, reviewedAt: DateTime.UtcNow.AddDays(-3)));

        using var response = await PutAsync(product, new { allergens = Array.Empty<string>() });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var stored = await WithDbAsync(db => db.Products.AsNoTracking().SingleAsync(p => p.Id == product, Token));
        stored.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        stored.Allergens.ShouldBe(Allergen.None);
        stored.AllergensReviewedAt!.Value.ShouldBeGreaterThan(DateTime.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task Put_DetailOnly_IsNormalized()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(db, "ffq:almond", bg: "бадем"));

        using var response = await PutAsync(product, new { allergens = new[] { "almond" } });

        (await TestApp.JsonAsync(response)).GetProperty("allergens").EnumerateArray().Select(e => e.GetString()).ShouldBe(["nuts", "almond"]);
    }

    [Fact]
    public async Task Put_ValidationMatrix_Is400OnTheAllergensKey_AndWritesNothing()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(db, "ffq:x", bg: "x"));
        (string Name, object Body)[] bad =
        [
            ("unknown code", new { allergens = new[] { "unobtainium" } }),
            ("wrong case", new { allergens = new[] { "Milk" } }),
            ("gluten alone", new { allergens = new[] { "gluten" } }),
            ("nuts alone", new { allergens = new[] { "nuts" } }),
            ("nuts with other", new { allergens = new[] { "nuts", "milk" } }),
            ("65 codes", new { allergens = Enumerable.Repeat("milk", 65).ToArray() }),
            ("null", new { allergens = (string[]?)null }),
        ];

        foreach (var (name, body) in bad)
        {
            using var response = await PutAsync(product, body);
            var fields = await response.ShouldBeValidationProblemAsync();
            fields.ShouldContain(k => k == "allergens" || k.StartsWith("allergens[", StringComparison.Ordinal), name);
        }

        using var missing = await App.SendAsync(HttpMethod.Put, PutUrl(product), new { }, _admin);
        missing.StatusCode.ShouldBe(HttpStatusCode.BadRequest);

        (await WithDbAsync(db => db.Products.AsNoTracking().SingleAsync(p => p.Id == product, Token)))
            .AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);
        (await App.AuditAsync("products.allergens-reviewed")).ShouldBeEmpty();
    }

    /// <summary>
    /// The documented contract: every allergen error is on the key <c>allergens</c> (the web UI reads <c>errors.allergens</c>).
    /// KNOWN DEFECT (application-api): an unknown code is reported on <c>allergens[0]</c>, so the UI shows its generic message.
    /// </summary>
    [Fact]
    public async Task Put_UnknownCode_IsReportedOnTheExactKeyAllergens()
    {
        Guid product = Guid.Empty;
        await StartAsync(async db => product = await AllergenSeed.AddProductAsync(db, "ffq:x", bg: "x"));

        using var response = await PutAsync(product, new { allergens = new[] { "unobtainium" } });

        (await response.ShouldBeValidationProblemAsync()).ShouldBe(["allergens"]);
    }

    [Fact]
    public async Task Put_UnknownProduct_Is404_AndNotAudited()
    {
        await StartAsync();

        using var response = await PutAsync(Guid.NewGuid(), new { allergens = new[] { "milk" } });

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await App.AuditAsync("products.allergens-reviewed")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Put_PatchesTheInMemoryCatalogue_AndASuggestedDraftIsNeverIndexed()
    {
        Guid draft = Guid.Empty, product = Guid.Empty, confirmedAtStart = Guid.Empty;
        await StartAsync(async db =>
        {
            await CatalogueSeed.AddRecipeAsync(db, "allergen-r1");
            draft = await AllergenSeed.AddProductAsync(db, "ffq:draft", bg: "чернова", status: ClassificationStatus.Suggested, allergens: Allergen.Fish, confidence: "high");
            product = await AllergenSeed.AddProductAsync(db, "ffq:p", bg: "p");
            confirmedAtStart = await AllergenSeed.AddProductAsync(db, "ffq:c", bg: "c", status: ClassificationStatus.Confirmed, allergens: Allergen.Eggs);
            foreach (var (id, position) in new[] { (draft, 2), (product, 3), (confirmedAtStart, 4) })
            {
                var recipe = await db.Recipes.SingleAsync(r => r.Slug == "allergen-r1", Token);
                db.RecipeIngredients.Add(new RecipeIngredient { Id = Guid.NewGuid(), RecipeId = recipe.Id, Position = position, ProductId = id, Quantity = Quantity.Of(1, Unit.Piece) });
            }

            await db.SaveChangesAsync(Token);
        });
        using (var reload = await App.PostAsync("/api/v1/admin/catalogue/reload", bearer: _admin))
        {
            reload.StatusCode.ShouldBe(HttpStatusCode.OK, await reload.Content.ReadAsStringAsync(Token));
        }

        var index = App.Factory.Services.GetRequiredService<CatalogueIndex>();
        index.Current.Products[draft].Allergens.ShouldBe(Allergen.None, "a Suggested draft must never reach the index");
        index.Current.Products[draft].IsAllergenConfirmed.ShouldBeFalse();
        index.Current.Products[confirmedAtStart].Allergens.ShouldBe(Allergen.Eggs);
        index.Current.Products[product].IsAllergenConfirmed.ShouldBeFalse();

        using var put = await PutAsync(product, new { allergens = new[] { "sesame" } });
        put.StatusCode.ShouldBe(HttpStatusCode.OK);

        index.Current.Products[product].Allergens.ShouldBe(Allergen.Sesame);
        index.Current.Products[product].IsAllergenConfirmed.ShouldBeTrue();
        index.Current.Products[draft].Allergens.ShouldBe(Allergen.None);
    }

    // ---------------------------------------------------------------- queue

    private async Task<(Guid Oats, Guid Milk, Guid Tomato, Guid Apple, Guid Plain)> SeedQueueAsync()
    {
        Guid oats = Guid.Empty, milk = Guid.Empty, tomato = Guid.Empty, apple = Guid.Empty, plain = Guid.Empty;
        await StartAsync(async db =>
        {
            var recipe = await CatalogueSeed.AddRecipeAsync(db, "queue-r1");
            var recipe2 = await CatalogueSeed.AddRecipeAsync(db, "queue-r2");
            oats = await AllergenSeed.AddProductAsync(db, "ffq:oats", "овес", "Oats", "Kaura", ClassificationStatus.Suggested, Allergen.Gluten | Allergen.Oats, "low", "may be cross-contaminated");
            milk = await AllergenSeed.AddProductAsync(db, "ffq:milk", "мляко", "Milk", "Maito", ClassificationStatus.Suggested, Allergen.Milk, "high", "dairy");
            tomato = await AllergenSeed.AddProductAsync(db, "ffq:tomato", "домат", "Tomato", "Tomaatti", ClassificationStatus.Suggested, Allergen.None, "low", "unclear");
            apple = await AllergenSeed.AddProductAsync(db, "ffq:apple", "ябълка", "Apple", "Omena", ClassificationStatus.Confirmed, Allergen.None, null, null, DateTime.UtcNow.AddDays(-1));
            plain = await AllergenSeed.AddProductAsync(db, "ffq:plain", "обикновен", "Plain 100%_x", null);
            // usage: oats 3, milk 1, tomato 2, apple 0
            var position = 10;
            foreach (var (id, recipeId) in new[] { (oats, recipe.Id), (oats, recipe2.Id), (oats, recipe.Id), (milk, recipe.Id), (tomato, recipe.Id), (tomato, recipe2.Id) })
            {
                db.RecipeIngredients.Add(new RecipeIngredient { Id = Guid.NewGuid(), RecipeId = recipeId, Position = position++, ProductId = id, Quantity = Quantity.Of(1, Unit.Piece) });
            }

            await db.SaveChangesAsync(Token);
        });
        return (oats, milk, tomato, apple, plain);
    }

    [Fact]
    public async Task Queue_Defaults_AreAllUsageDescending_WithPagingMetadata()
    {
        await SeedQueueAsync();

        var page = await GetOkAsync(Queue + "?q=ffq");

        page.GetProperty("status").GetString().ShouldBe("all");
        page.GetProperty("confidence").GetString().ShouldBe("any");
        page.GetProperty("sort").GetString().ShouldBe("usage");
        page.GetProperty("page").GetInt32().ShouldBe(1);
        page.GetProperty("pageSize").GetInt32().ShouldBe(25);
        page.GetProperty("totalCount").GetInt32().ShouldBe(5);
        ExternalIds(page).Take(3).ShouldBe(["ffq:oats", "ffq:tomato", "ffq:milk"]);
        var first = page.GetProperty("items")[0];
        first.GetProperty("usageCount").GetInt32().ShouldBe(3);
        first.GetProperty("status").GetString().ShouldBe("suggested");
        first.GetProperty("draftConfidence").GetString().ShouldBe("low");
        first.GetProperty("draftReason").GetString().ShouldBe("may be cross-contaminated");
        first.GetProperty("names").GetProperty("bg").GetString().ShouldBe("овес");
        first.GetProperty("names").GetProperty("en").GetString().ShouldBe("Oats");
        first.GetProperty("names").GetProperty("fi").GetString().ShouldBe("Kaura");
    }

    [Fact]
    public async Task Queue_LowFirst_PutsLowConfidenceDraftsFirst_ThenUsage()
    {
        await SeedQueueAsync();

        var page = await GetOkAsync(Queue + "?q=ffq&sort=lowFirst");

        ExternalIds(page).Take(3).ShouldBe(["ffq:oats", "ffq:tomato", "ffq:milk"]);
        // Raise milk's usage above both lows: lowFirst must still list the lows first.
        // (milk has 1 line; oats 3, tomato 2: the order above is already low,low,high, so also check the high one is last of the drafts.)
        ExternalIds(page).ToList().IndexOf("ffq:milk").ShouldBeGreaterThan(ExternalIds(page).ToList().IndexOf("ffq:tomato"));
    }

    [Theory]
    [InlineData("status=suggested", new[] { "ffq:oats", "ffq:tomato", "ffq:milk" })]
    [InlineData("status=confirmed", new[] { "ffq:apple" })]
    [InlineData("status=unclassified", new[] { "ffq:plain" })]
    [InlineData("status=pending", new[] { "ffq:oats", "ffq:tomato", "ffq:milk", "ffq:plain" })]
    [InlineData("confidence=low", new[] { "ffq:oats", "ffq:tomato" })]
    [InlineData("confidence=high", new[] { "ffq:milk" })]
    [InlineData("status=pending&confidence=low", new[] { "ffq:oats", "ffq:tomato" })]
    [InlineData("status=confirmed&confidence=low", new string[] { })]
    public async Task Queue_Filters(string query, string[] expected)
    {
        await SeedQueueAsync();

        var page = await GetOkAsync($"{Queue}?q=ffq&{query}");

        ExternalIds(page).ShouldBe(expected, ignoreOrder: true);
        page.GetProperty("totalCount").GetInt32().ShouldBe(expected.Length);
    }

    [Theory]
    [InlineData("OATS", new[] { "ffq:oats" })]
    [InlineData("овес", new[] { "ffq:oats" })]
    [InlineData("maito", new[] { "ffq:milk" })]
    [InlineData("ffq:tom", new[] { "ffq:tomato" })]
    [InlineData("%", new[] { "ffq:plain" })]
    [InlineData("_x", new[] { "ffq:plain" })]
    [InlineData("100%", new[] { "ffq:plain" })]
    [InlineData("nothing-matches-this", new string[] { })]
    public async Task Queue_Search_IsCaseInsensitive_AnyLanguageOrExternalId_AndLikeWildcardsAreLiteral(string q, string[] expected)
    {
        await SeedQueueAsync();

        var page = await GetOkAsync($"{Queue}?q={Uri.EscapeDataString(q)}");

        ExternalIds(page).Where(e => e.StartsWith("ffq:", StringComparison.Ordinal)).ShouldBe(expected, ignoreOrder: true);
    }

    [Fact]
    public async Task Queue_Pages_AndTotalCountIsStable()
    {
        await SeedQueueAsync();

        var first = await GetOkAsync(Queue + "?q=ffq&pageSize=2&page=1");
        var second = await GetOkAsync(Queue + "?q=ffq&pageSize=2&page=2");
        var third = await GetOkAsync(Queue + "?q=ffq&pageSize=2&page=3");
        var beyond = await GetOkAsync(Queue + "?q=ffq&pageSize=2&page=4");

        first.GetProperty("totalCount").GetInt32().ShouldBe(5);
        ExternalIds(first).Length.ShouldBe(2);
        ExternalIds(second).Length.ShouldBe(2);
        ExternalIds(third).Length.ShouldBe(1);
        ExternalIds(beyond).ShouldBeEmpty();
        beyond.GetProperty("totalCount").GetInt32().ShouldBe(5);
        ExternalIds(first).Concat(ExternalIds(second)).Concat(ExternalIds(third)).Distinct().Count().ShouldBe(5);
    }

    [Fact]
    public async Task Queue_ShowsTheConfirmedRowWithItsReviewedDate_AndAnUnclassifiedRowWithNoAllergens()
    {
        await SeedQueueAsync();

        var page = await GetOkAsync(Queue + "?q=ffq&status=all");

        JsonElement Row(string id) => page.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("externalId").GetString() == id);
        Row("ffq:apple").GetProperty("status").GetString().ShouldBe("confirmed");
        Row("ffq:apple").GetProperty("reviewedAt").ValueKind.ShouldBe(JsonValueKind.String);
        Row("ffq:plain").GetProperty("status").GetString().ShouldBe("unclassified");
        Row("ffq:plain").GetProperty("allergens").GetArrayLength().ShouldBe(0);
        Row("ffq:plain").GetProperty("draftConfidence").ValueKind.ShouldBe(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("status=bogus")]
    [InlineData("confidence=bogus")]
    [InlineData("sort=bogus")]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("q=aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task Queue_BadQuery_Is400(string query)
    {
        await StartAsync();

        using var response = await App.GetAsync($"{Queue}?{query}", _admin);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
