using FridgeFork.Api.IntegrationTests.Database;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FridgeFork.Api.IntegrationTests.Nutrition;

/// <summary>
/// <see cref="NutritionReviewStore"/> and <see cref="FoodNutritionSearch"/> straight against SQL Server (no HTTP): queue filters,
/// ordering and LIKE escaping, usage, the atomic review write, the gate snapshot and the candidate ranking.
/// </summary>
[Collection(DatabaseCollection.D)]
[Trait("DbGroup", "D")]
[Trait("Category", "Database")]
public sealed class NutritionReviewStoreTests(SqlServerFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private NutritionReviewSeed _seed = null!;

    public async ValueTask InitializeAsync()
    {
        await database.ResetAsync();
        await using var db = database.CreateDbContext();
        _seed = await NutritionReviewSeed.RunAsync(db, Token);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static NutritionReviewQuery Query(
        NutritionReviewStatusFilter status = NutritionReviewStatusFilter.All,
        NutritionMethodFilter method = NutritionMethodFilter.Any,
        NutritionConfidenceFilter confidence = NutritionConfidenceFilter.Any,
        string? source = null,
        bool? hasDensity = null,
        bool? needsUnitWeight = null,
        string? search = null,
        int page = 1,
        int pageSize = 100) =>
        new(status, method, confidence, source, hasDensity, needsUnitWeight, NutritionReviewRules.CountableUnits, search, page, pageSize);

    private async Task<NutritionReviewPage> ListAsync(NutritionReviewQuery query)
    {
        await using var db = database.CreateDbContext();
        return await new NutritionReviewStore(db).ListAsync(query, Token);
    }

    private static string[] External(NutritionReviewPage page) => [.. page.Items.Select(i => i.ExternalId!)];

    // ---------------------------------------------------------------- ListAsync

    [Fact]
    public async Task List_OrdersByUsageDescending_ThenStable_AndPagesWithTheTotal()
    {
        var all = await ListAsync(Query());
        var usage = all.Items.Select(i => i.UsageCount).ToArray();

        usage.ShouldBe([.. usage.OrderByDescending(u => u)]);
        all.TotalCount.ShouldBe(7);
        all.Items[0].ExternalId.ShouldBe("n:suggested");
        all.Items[0].UsageCount.ShouldBe(3);

        var pages = new List<string>();
        for (var page = 1; page <= 4; page++)
        {
            var slice = await ListAsync(Query(page: page, pageSize: 2));
            slice.TotalCount.ShouldBe(7);
            pages.AddRange(External(slice));
        }

        pages.ShouldBe(External(all));
    }

    [Theory]
    [InlineData(NutritionReviewStatusFilter.Unmatched, "n:negligible,n:noprofile")]
    [InlineData(NutritionReviewStatusFilter.Suggested, "n:suggested,n:unusable")]
    [InlineData(NutritionReviewStatusFilter.Confirmed, "n:confirmed")]
    [InlineData(NutritionReviewStatusFilter.NoMatch, "n:adminnone,n:ainone")]
    [InlineData(NutritionReviewStatusFilter.Done, "n:adminnone,n:confirmed,n:negligible")]
    [InlineData(NutritionReviewStatusFilter.Pending, "n:ainone,n:noprofile,n:suggested,n:unusable")]
    public async Task List_StatusFilters(NutritionReviewStatusFilter status, string expected) =>
        External(await ListAsync(Query(status))).Order().ShouldBe(expected.Split(','));

    [Fact]
    public async Task List_DoneAndPending_PartitionTheCatalogue()
    {
        var done = External(await ListAsync(Query(NutritionReviewStatusFilter.Done)));
        var pending = External(await ListAsync(Query(NutritionReviewStatusFilter.Pending)));

        done.Intersect(pending).ShouldBeEmpty();
        done.Length.ShouldBe(3);
        (done.Length + pending.Length).ShouldBe(7);
    }

    [Fact]
    public async Task List_MethodConfidenceSourceDensityAndUnitWeightFilters()
    {
        External(await ListAsync(Query(method: NutritionMethodFilter.Ai))).ShouldBe(["n:ainone"]);
        External(await ListAsync(Query(method: NutritionMethodFilter.Admin))).Order().ShouldBe(["n:adminnone", "n:confirmed"]);
        External(await ListAsync(Query(method: NutritionMethodFilter.None))).Order().ShouldBe(["n:negligible", "n:noprofile"]);
        External(await ListAsync(Query(confidence: NutritionConfidenceFilter.Low))).ShouldBe(["n:ainone"]);
        External(await ListAsync(Query(source: "fineli"))).Order().ShouldBe(["n:suggested", "n:unusable"]);
        External(await ListAsync(Query(hasDensity: true))).ShouldBe(["n:confirmed"]);
        External(await ListAsync(Query(hasDensity: false))).Length.ShouldBe(6);
        External(await ListAsync(Query(needsUnitWeight: true))).Order().ShouldBe(["n:confirmed", "n:suggested"]);
        External(await ListAsync(Query(needsUnitWeight: false))).Length.ShouldBe(5);
    }

    [Fact]
    public async Task List_NeedsUnitWeight_IgnoresOptionalLines_AndUnitsThatAlreadyHaveAWeight()
    {
        await using (var db = database.CreateDbContext())
        {
            db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = _seed.Suggested, Unit = Unit.Piece, GramsPerUnit = 100m, Source = UnitWeightSource.Admin, Status = UnitWeightStatus.Confirmed });
            await db.RecipeIngredients.Where(i => i.ProductId == _seed.Confirmed).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsOptional, true), Token);
            await db.SaveChangesAsync(Token);
        }

        External(await ListAsync(Query(needsUnitWeight: true))).ShouldBeEmpty();
    }

    [Fact]
    public async Task List_SearchEscapesLikeWildcards_AndMatchesNamesAndExternalIds()
    {
        await using (var db = database.CreateDbContext())
        {
            var now = DateTime.UtcNow;
            var odd = new Product { Id = Guid.NewGuid(), ExternalId = "x:100%_a\\b", Category = ProductCategory.Vegetables, Status = ProductStatus.Active, CreatedAt = now, UpdatedAt = now };
            odd.Translations.Add(new ProductTranslation { Lang = Language.En, Name = "100%_off\\", Status = TranslationStatus.Reviewed, UpdatedAt = now });
            var plain = new Product { Id = Guid.NewGuid(), ExternalId = "x:plain", Category = ProductCategory.Vegetables, Status = ProductStatus.Active, CreatedAt = now, UpdatedAt = now };
            plain.Translations.Add(new ProductTranslation { Lang = Language.En, Name = "1000 off", Status = TranslationStatus.Reviewed, UpdatedAt = now });
            db.Products.AddRange(odd, plain);
            await db.SaveChangesAsync(Token);
        }

        External(await ListAsync(Query(search: "%"))).ShouldBe(["x:100%_a\\b"]);
        External(await ListAsync(Query(search: "_"))).ShouldBe(["x:100%_a\\b"]);
        External(await ListAsync(Query(search: "\\"))).ShouldBe(["x:100%_a\\b"]);
        External(await ListAsync(Query(search: "100%_off"))).ShouldBe(["x:100%_a\\b"]);
        External(await ListAsync(Query(search: "ghost"))).ShouldBe(["n:ainone"]);
        External(await ListAsync(Query(search: "N:ADMINNONE"))).ShouldBe(["n:adminnone"]);
        External(await ListAsync(Query(search: "Zebra bg"))).ShouldBe(["n:noprofile"]);
    }

    [Fact]
    public async Task List_RowCarriesProfileFoodAndWeightCounts()
    {
        await using (var db = database.CreateDbContext())
        {
            db.ProductUnitWeights.AddRange(
                new ProductUnitWeight { ProductId = _seed.Suggested, Unit = Unit.Piece, GramsPerUnit = 100m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Suggested },
                new ProductUnitWeight { ProductId = _seed.Suggested, Unit = Unit.Clove, GramsPerUnit = 5m, Source = UnitWeightSource.Admin, Status = UnitWeightStatus.Confirmed });
            await db.SaveChangesAsync(Token);
        }

        var item = (await ListAsync(Query(search: "n:suggested"))).Items.Single();

        (item.UnitWeightsSuggested, item.UnitWeightsConfirmed).ShouldBe((1, 1));
        item.Profile!.MatchStatus.ShouldBe(NutritionMatchStatus.Suggested);
        item.Food!.SourceCode.ShouldBe("fineli");
        item.Food.NameEn.ShouldBe("Apple");
        item.Food.Per100G.EnergyKcal.ShouldBe(52m);
    }

    // ---------------------------------------------------------------- GetAsync / GetUsageAsync

    [Fact]
    public async Task Get_ReturnsTheProductWithFoodAndWeights_OrNullWhenUnknown()
    {
        await using var db = database.CreateDbContext();
        var store = new NutritionReviewStore(db);

        var product = await store.GetAsync(_seed.Suggested, Token);
        var none = await store.GetAsync(_seed.NoProfile, Token);

        product!.Profile!.MatchStatus.ShouldBe(NutritionMatchStatus.Suggested);
        product.Food!.Portions.ShouldHaveSingleItem().Description.ShouldBe("KPL_M");
        product.UsageCount.ShouldBe(3);
        none!.Profile.ShouldBeNull();
        none.Food.ShouldBeNull();
        (await store.GetAsync(Guid.NewGuid(), Token)).ShouldBeNull();
    }

    [Fact]
    public async Task Usage_GroupsLinesByUnitAmountAndOptionality_AndReturnsAtMostTheRequestedRecipes()
    {
        await using (var db = database.CreateDbContext())
        {
            var now = DateTime.UtcNow;
            var three = new Recipe { Slug = "nutrition-three", BaseServings = 2, CreatedAt = now, UpdatedAt = now };
            three.Ingredients.Add(new RecipeIngredient { ProductId = _seed.Suggested, Position = 1, Quantity = new Quantity(null, null, Unit.ToTaste), IsOptional = true });
            db.Recipes.Add(three);
            await db.SaveChangesAsync(Token);
        }

        await using var read = database.CreateDbContext();
        var store = new NutritionReviewStore(read);

        var usage = await store.GetUsageAsync(_seed.Suggested, Language.En, 10, Token);

        usage.Units.Select(u => (u.Unit, u.HasAmount, u.IsOptional, u.LineCount)).Order().ShouldBe(
            new[] { (Unit.Gram, true, false, 1), (Unit.Piece, true, false, 2), (Unit.ToTaste, false, true, 1) }.Order());
        usage.Recipes.Select(r => r.Slug).ShouldBe(usage.Recipes.Select(r => r.Slug).Distinct());
        usage.Recipes.Count.ShouldBe(3);
        usage.Recipes.SelectMany(r => r.Lines).ShouldAllBe(l => l.Position > 0);
        (await store.GetUsageAsync(_seed.Suggested, Language.En, 1, Token)).Recipes.Count.ShouldBe(1);
        (await store.GetUsageAsync(_seed.Suggested, Language.En, 0, Token)).Recipes.ShouldBeEmpty();
        (await store.GetUsageAsync(_seed.NoProfile, Language.En, 5, Token)).ShouldBe(NutritionProductUsage.Empty, new UsageComparer());
    }

    private sealed class UsageComparer : IEqualityComparer<NutritionProductUsage>
    {
        public bool Equals(NutritionProductUsage? x, NutritionProductUsage? y) => x!.Units.Count == y!.Units.Count && x.Recipes.Count == y.Recipes.Count;

        public int GetHashCode(NutritionProductUsage obj) => 0;
    }

    // ---------------------------------------------------------------- SaveAsync

    private static AuditEntry Audit(Guid productId) =>
        new(Guid.NewGuid(), AuditActions.NutritionProductReviewed, "Product", productId.ToString(), "127.0.0.1", "{\"change\":\"test\"}");

    private Task<int> AuditCountAsync() => Task.Run(async () =>
    {
        await using var db = database.CreateDbContext();
        return await db.AuditLogs.CountAsync(a => a.Action == AuditActions.NutritionProductReviewed, Token);
    });

    [Fact]
    public async Task Save_WritesProfileWeightsAndAuditTogether_AndBumpsTheVersion()
    {
        await using var db = database.CreateDbContext();
        var store = new NutritionReviewStore(db);
        var before = (await store.GetAsync(_seed.Suggested, Token))!;
        var state = NutritionProfileState.From(before.Profile) with { MatchStatus = NutritionMatchStatus.Confirmed, ReviewedAt = DateTime.UtcNow, ReviewedBy = Guid.NewGuid() };

        var result = await store.SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, before.Profile!.RowVersion, state, [new UnitWeightState(Unit.Piece, 120m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed, null)], DateTime.UtcNow, Audit(_seed.Suggested)),
            Token);

        result.Outcome.ShouldBe(NutritionReviewSaveOutcome.Saved);
        result.RowVersion.ShouldNotBeNull();
        result.RowVersion.ShouldNotBe(before.Profile.RowVersion);
        await using var check = database.CreateDbContext();
        var after = (await new NutritionReviewStore(check).GetAsync(_seed.Suggested, Token))!;
        after.Profile!.MatchStatus.ShouldBe(NutritionMatchStatus.Confirmed);
        after.Profile.RowVersion.ShouldBe(result.RowVersion);
        after.UnitWeights.ShouldHaveSingleItem().GramsPerUnit.ShouldBe(120m);
        (await AuditCountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Save_WithNullWeights_LeavesTheStoredOnesAlone()
    {
        await using (var db = database.CreateDbContext())
        {
            db.ProductUnitWeights.Add(new ProductUnitWeight { ProductId = _seed.Suggested, Unit = Unit.Piece, GramsPerUnit = 100m, Source = UnitWeightSource.Admin, Status = UnitWeightStatus.Confirmed });
            await db.SaveChangesAsync(Token);
        }

        await using var db2 = database.CreateDbContext();
        var store = new NutritionReviewStore(db2);
        var before = (await store.GetAsync(_seed.Suggested, Token))!;

        await store.SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, before.Profile!.RowVersion, NutritionProfileState.From(before.Profile) with { IsNegligible = true }, null, DateTime.UtcNow, Audit(_seed.Suggested)),
            Token);

        await using var check = database.CreateDbContext();
        (await new NutritionReviewStore(check).GetAsync(_seed.Suggested, Token))!.UnitWeights.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Save_CarriesTheDefaultAmount_AndNullClearsIt()
    {
        await using var db = database.CreateDbContext();
        var store = new NutritionReviewStore(db);
        var before = (await store.GetAsync(_seed.Suggested, Token))!;
        before.Profile!.DefaultAmountGrams.ShouldBeNull();

        var saved = await store.SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, before.Profile.RowVersion, NutritionProfileState.From(before.Profile) with { DefaultAmountGrams = 25.5m }, null, DateTime.UtcNow, Audit(_seed.Suggested)),
            Token);

        await using var check = database.CreateDbContext();
        var after = (await new NutritionReviewStore(check).GetAsync(_seed.Suggested, Token))!;
        after.Profile!.DefaultAmountGrams.ShouldBe(25.5m);
        NutritionProfileState.From(after.Profile).DefaultAmountGrams.ShouldBe(25.5m);

        await using var db2 = database.CreateDbContext();
        await new NutritionReviewStore(db2).SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, saved.RowVersion, NutritionProfileState.From(after.Profile) with { DefaultAmountGrams = null }, null, DateTime.UtcNow, Audit(_seed.Suggested)),
            Token);
        await using var check2 = database.CreateDbContext();
        (await new NutritionReviewStore(check2).GetAsync(_seed.Suggested, Token))!.Profile!.DefaultAmountGrams.ShouldBeNull();
    }

    [Fact]
    public async Task Save_CarriesThePortionPerServing_KeepsItOnOtherWrites_AndNullClearsIt()
    {
        await using var db = database.CreateDbContext();
        var store = new NutritionReviewStore(db);
        var before = (await store.GetAsync(_seed.Suggested, Token))!;
        before.Profile!.PortionGramsPerServing.ShouldBeNull();

        var saved = await store.SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, before.Profile.RowVersion, NutritionProfileState.From(before.Profile) with { PortionGramsPerServing = 175m }, null, DateTime.UtcNow, Audit(_seed.Suggested)),
            Token);

        await using var check = database.CreateDbContext();
        var after = (await new NutritionReviewStore(check).GetAsync(_seed.Suggested, Token))!;
        after.Profile!.PortionGramsPerServing.ShouldBe(175m);
        NutritionProfileState.From(after.Profile).PortionGramsPerServing.ShouldBe(175m);
        after.ToInput().PortionGramsPerServing.ShouldBe(175m);

        // A reset (back to Unmatched) and any other write built from the stored state keep it.
        await using var db2 = database.CreateDbContext();
        var reset = NutritionProfileState.From(after.Profile) with
        {
            FoodNutritionId = null, MatchStatus = NutritionMatchStatus.Unmatched, MatchMethod = null, MatchScore = null, ReviewedBy = null, ReviewedAt = null,
        };
        var second = await new NutritionReviewStore(db2).SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, saved.RowVersion, reset, null, DateTime.UtcNow, Audit(_seed.Suggested)), Token);
        await using var check2 = database.CreateDbContext();
        (await new NutritionReviewStore(check2).GetAsync(_seed.Suggested, Token))!.Profile!.PortionGramsPerServing.ShouldBe(175m);

        await using var db3 = database.CreateDbContext();
        await new NutritionReviewStore(db3).SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, second.RowVersion, reset with { PortionGramsPerServing = null }, null, DateTime.UtcNow, Audit(_seed.Suggested)), Token);
        await using var check3 = database.CreateDbContext();
        (await new NutritionReviewStore(check3).GetAsync(_seed.Suggested, Token))!.Profile!.PortionGramsPerServing.ShouldBeNull();
    }

    [Fact]
    public async Task Save_AStaleVersion_Throws_AndLeavesNoAuditRowAndNoChange()
    {
        await using var db = database.CreateDbContext();
        var store = new NutritionReviewStore(db);
        var before = (await store.GetAsync(_seed.Suggested, Token))!;
        var state = NutritionProfileState.From(before.Profile) with { IsNegligible = true };

        await Should.ThrowAsync<ConcurrencyConflictException>(() => store.SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, [9, 9, 9, 9, 9, 9, 9, 9], state, [new UnitWeightState(Unit.Piece, 1m, UnitWeightSource.Admin, UnitWeightStatus.Confirmed, null)], DateTime.UtcNow, Audit(_seed.Suggested)),
            Token));

        (await AuditCountAsync()).ShouldBe(0);
        await using var check = database.CreateDbContext();
        var after = (await new NutritionReviewStore(check).GetAsync(_seed.Suggested, Token))!;
        after.Profile!.IsNegligible.ShouldBeFalse();
        after.Profile.RowVersion.ShouldBe(before.Profile!.RowVersion);
        after.UnitWeights.ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_NullVersion_OnlyForAProductWithoutAProfile()
    {
        await using var db = database.CreateDbContext();
        var store = new NutritionReviewStore(db);

        await Should.ThrowAsync<ConcurrencyConflictException>(() => store.SaveAsync(
            new NutritionReviewWrite(_seed.Suggested, null, NutritionProfileState.Empty, null, DateTime.UtcNow, Audit(_seed.Suggested)), Token));
        (await AuditCountAsync()).ShouldBe(0);

        await using var db2 = database.CreateDbContext();
        var ok = await new NutritionReviewStore(db2).SaveAsync(
            new NutritionReviewWrite(_seed.NoProfile, null, NutritionProfileState.Empty with { IsNegligible = true }, null, DateTime.UtcNow, Audit(_seed.NoProfile)), Token);
        ok.Outcome.ShouldBe(NutritionReviewSaveOutcome.Saved);
        (await AuditCountAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task Save_AnUnknownProduct_IsNotFound_WithNoAuditRow()
    {
        await using var db = database.CreateDbContext();

        var result = await new NutritionReviewStore(db).SaveAsync(
            new NutritionReviewWrite(Guid.NewGuid(), null, NutritionProfileState.Empty, null, DateTime.UtcNow, Audit(Guid.NewGuid())), Token);

        result.Outcome.ShouldBe(NutritionReviewSaveOutcome.NotFound);
        result.RowVersion.ShouldBeNull();
        (await AuditCountAsync()).ShouldBe(0);
    }

    // ---------------------------------------------------------------- coverage

    [Fact]
    public async Task ReadCoverage_EqualsWhatTheCalculatorInputReaderSees()
    {
        await using var db = database.CreateDbContext();
        await using var reader = database.CreateDbContext();
        var snapshot = await new NutritionReviewStore(db).ReadCoverageAsync(1000, Token);
        var batch = await new NutritionInputReader(reader).ReadAsync([_seed.RecipeOne, _seed.RecipeTwo], Token);

        snapshot.TotalLines.ShouldBe(6);
        snapshot.ProductsWithLines.ShouldBe(4);
        snapshot.Products.Select(p => p.UsageCount).ShouldBe([.. snapshot.Products.Select(p => p.UsageCount).OrderByDescending(u => u)]);
        snapshot.Products.Count.ShouldBe(4);
        foreach (var product in snapshot.Products)
        {
            var expected = batch.Products[product.Input.ProductId];
            (product.Input.MatchStatus, product.Input.IsNegligible, product.Input.DensityGPerMl, product.Input.DensitySource, product.Input.Food?.FoodId)
                .ShouldBe((expected.MatchStatus, expected.IsNegligible, expected.DensityGPerMl, expected.DensitySource, expected.Food?.FoodId));
            product.Input.UnitWeights.Count.ShouldBe(expected.UnitWeights.Count);
        }

        (await new NutritionReviewStore(db).ReadCoverageAsync(2, Token)).Products.Count.ShouldBe(2);
        snapshot.Products.Single(p => p.Input.ProductId == _seed.Confirmed).IsReviewed.ShouldBeTrue();
        snapshot.Products.Single(p => p.Input.ProductId == _seed.Suggested).IsReviewed.ShouldBeFalse();
    }

    // ---------------------------------------------------------------- FoodNutritionSearch

    private ServiceProvider Services()
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => database.CreateDbContext());
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task FoodSearch_RanksExactThenPrefixThenShorter_AndPagesWithTheTotal()
    {
        await using (var db = database.CreateDbContext())
        {
            var fineli = await db.NutritionSources.SingleAsync(s => s.Code == "fineli", Token);
            FoodNutrition Food(string id, string name) => new()
            {
                Id = Guid.NewGuid(), SourceId = fineli.Id, SourceFoodId = id, State = FoodState.Raw, EnergyKcal = 40m, ImportedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
                Names = [new FoodNutritionName { Id = Guid.NewGuid(), Lang = Language.En, Name = name }],
            };
            db.FoodNutrition.AddRange(Food("s1", "Sweet Apple"), Food("s2", "Apple"), Food("s3", "Apple sauce"), Food("s4", "apple"));
            await db.SaveChangesAsync(Token);
        }

        using var provider = Services();
        await using var db2 = database.CreateDbContext();
        var search = new FoodNutritionSearch(db2, new NutritionFoodIndexCache(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System));

        var all = await search.SearchAsync(new FoodSearchQuery("Apple", null, null, false, 1, 50), Token);
        var names = all.Items.Select(h => h.Food.SourceFoodId).ToArray();

        names.Take(2).Order().ShouldBe(new[] { "11", "s2" }.Order());
        names.ToList().IndexOf("s3").ShouldBeLessThan(names.ToList().IndexOf("s1"));
        all.TotalCount.ShouldBe(names.Length);
        var first = await search.SearchAsync(new FoodSearchQuery("Apple", null, null, false, 1, 2), Token);
        var second = await search.SearchAsync(new FoodSearchQuery("Apple", null, null, false, 2, 2), Token);
        first.Items.Concat(second.Items).Select(h => h.Food.SourceFoodId).ShouldBe(names.Take(4));
        first.TotalCount.ShouldBe(all.TotalCount);
        (await search.SearchAsync(new FoodSearchQuery("100%", null, null, false, 1, 10), Token)).TotalCount.ShouldBe(0);
        (await search.SearchAsync(new FoodSearchQuery("pear", null, Language.Fi, false, 1, 10), Token)).TotalCount.ShouldBe(0);
    }

    [Fact]
    public async Task CandidatesForProduct_EqualTheInMemoryIndexRanking()
    {
        await using var db = database.CreateDbContext();
        using var provider = Services();
        var cache = new NutritionFoodIndexCache(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var search = new FoodNutritionSearch(db, cache);

        var viaStore = await search.CandidatesForProductAsync(_seed.Suggested, 8, Token);

        var index = await cache.GetAsync(Token);
        var expected = index.Search(FoodSearchNames.From(new (Language, string, IReadOnlyList<string>)[] { (Language.En, "Apple", []), (Language.Bg, "Apple bg", []) }), 8);
        viaStore.Select(c => c.Food.FoodId).ShouldBe(expected.Select(c => index.Foods[c.FoodIndex].Id));
        viaStore.Select(c => c.Score).ShouldBe(expected.Select(c => c.BaseScore));
        viaStore.Select(c => (int)c.Tier).ShouldBe(expected.Select(c => (int)c.Tier));
        viaStore.ShouldNotBeEmpty();
        viaStore[0].Food.SourceFoodId.ShouldBe("11");
        viaStore.ShouldAllBe(c => !c.Food.IsRetired);
        (await search.CandidatesForProductAsync(Guid.NewGuid(), 8, Token)).ShouldBeEmpty();
        (await search.CandidatesForProductAsync(_seed.Suggested, 1, Token)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task FoodIndexCache_ServesTheSameIndexUntilInvalidated()
    {
        using var provider = Services();
        var cache = new NutritionFoodIndexCache(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);

        var first = await cache.GetAsync(Token);
        var second = await cache.GetAsync(Token);
        cache.Invalidate();
        var third = await cache.GetAsync(Token);

        second.ShouldBeSameAs(first);
        third.ShouldNotBeSameAs(first);
        third.Foods.Count.ShouldBe(first.Foods.Count);
    }

    [Fact]
    public async Task GetFood_ReturnsTheFoodInFull_AndSourcesCountTheirFoods()
    {
        await using var db = database.CreateDbContext();
        using var provider = Services();
        var search = new FoodNutritionSearch(db, new NutritionFoodIndexCache(provider.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System));

        var apple = await search.GetFoodAsync(_seed.AppleFood, Token);
        var sources = await search.ListSourcesAsync(Token);

        apple!.Summary.SourceCode.ShouldBe("fineli");
        apple.Portions.ShouldHaveSingleItem().Unit.ShouldBe(Unit.Piece);
        (await search.GetFoodAsync(Guid.NewGuid(), Token)).ShouldBeNull();
        sources.Single(s => s.Code == "fineli").FoodCount.ShouldBe(3);
    }
}
