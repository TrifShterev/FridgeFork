using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Importer.Nutrition;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;
using static FridgeFork.Importer.Tests.Nutrition.NutritionTestSeed;

namespace FridgeFork.Importer.Tests.Nutrition;

/// <summary>export-/import-nutrition-mappings: reviewed data only, keyed by ExternalId, idempotent.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class NutritionMappingTransferTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed record Seeded(Dictionary<string, Guid> Products, Guid Apple, Guid Pear);

    /// <summary>Foods, then products in the states the exporter must tell apart.</summary>
    private async Task<Seeded> SeedAsync()
    {
        await using var db = database.CreateDbContext();
        var s = await SourcesAsync(db, Token);
        var apple = Food(s["fineli"], "11", en: "Apple", portions: Portion("KPL_M", Unit.Piece, 1, 150));
        var pear = Food(s["usda-sr"], "22", en: "Pear");
        db.FoodNutrition.AddRange(apple, pear);
        var products = new[]
        {
            Product("confirmed", en: "Apple"),
            Product("suggested", en: "Pear"),
            Product("adminnone", en: "Nothing"),
            Product("aiNone", en: "Ghost"),
            Product("negligible", en: "Salt"),
            Product("nonexternal", en: "Orphan"),
            Product("densityonly", en: "Water"),
            Product("weightsonly", en: "Egg"),
        };
        products[5].ExternalId = null;
        db.Products.AddRange(products);
        await db.SaveChangesAsync(Token);
        var id = products.Where(p => p.ExternalId is not null).ToDictionary(p => p.ExternalId!, p => p.Id);
        db.ProductNutritionProfiles.AddRange(
            Profile(id["confirmed"], apple.Id, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Ai, Now, density: 0.8m, densitySource: DensitySource.Portion),
            Profile(id["suggested"], pear.Id, NutritionMatchStatus.Suggested, NutritionMatchMethod.Fuzzy, density: 0.9m, densitySource: DensitySource.Portion),
            Profile(id["adminnone"], null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Admin, Now),
            Profile(id["aiNone"], null, NutritionMatchStatus.NoMatch, NutritionMatchMethod.Ai),
            Profile(id["negligible"], null, NutritionMatchStatus.Unmatched, null, negligible: true),
            Profile(id["densityonly"], null, NutritionMatchStatus.Unmatched, null, density: 1.0m, densitySource: DensitySource.Admin));
        var orphan = products[5];
        db.ProductNutritionProfiles.Add(Profile(orphan.Id, apple.Id, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, Now));
        db.ProductUnitWeights.AddRange(
            new ProductUnitWeight { ProductId = id["confirmed"], Unit = Unit.Piece, GramsPerUnit = 140m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Confirmed, FoodPortionId = apple.Portions[0].Id },
            new ProductUnitWeight { ProductId = id["confirmed"], Unit = Unit.Clove, GramsPerUnit = 5m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Suggested },
            new ProductUnitWeight { ProductId = id["suggested"], Unit = Unit.Piece, GramsPerUnit = 99m, Source = UnitWeightSource.Portion, Status = UnitWeightStatus.Suggested },
            new ProductUnitWeight { ProductId = id["weightsonly"], Unit = Unit.Piece, GramsPerUnit = 55m, Source = UnitWeightSource.Admin, Status = UnitWeightStatus.Suggested });
        await db.SaveChangesAsync(Token);
        return new Seeded(id, apple.Id, pear.Id);
    }

    private async Task<(NutritionMappingFile File, int Skipped)> ExportAsync()
    {
        await using var db = database.CreateDbContext();
        return await NutritionMappingTransfer.ExportAsync(db, Now, Token);
    }

    private async Task<NutritionMappingImportSummary> ImportAsync(NutritionMappingFile file, bool dryRun = false)
    {
        await using var db = database.CreateDbContext();
        return await NutritionMappingTransfer.ImportAsync(db, file, dryRun, Now.AddHours(1), Token);
    }

    [Fact]
    public async Task Export_OnlyReviewedData_NeverSuggestedOrAiNoMatch()
    {
        await SeedAsync();

        var (file, skipped) = await ExportAsync();

        file.Products.Select(p => p.ExternalId).ShouldBe(["adminnone", "confirmed", "densityonly", "negligible", "weightsonly"]);
        skipped.ShouldBe(1);
        file.Header.FormatVersion.ShouldBe(NutritionMappingTransfer.FormatVersion);
        file.Header.Products.ShouldBe(5);

        var confirmed = file.Products.Single(p => p.ExternalId == "confirmed");
        (confirmed.Status, confirmed.Method, confirmed.Food).ShouldBe(("Confirmed", "Ai", new NutritionFoodRef("fineli", "11")));
        confirmed.Density.ShouldBe(new NutritionDensity(0.8m, "Portion"));
        var weight = confirmed.UnitWeights.ShouldHaveSingleItem();
        (weight.Unit, weight.GramsPerUnit, weight.Status, weight.PortionDescription).ShouldBe(("Piece", 140m, "Confirmed", "KPL_M"));

        file.Products.Single(p => p.ExternalId == "adminnone").ShouldSatisfyAllConditions(
            p => p.Status.ShouldBe("NoMatch"),
            p => p.Food.ShouldBeNull());
        var negligible = file.Products.Single(p => p.ExternalId == "negligible");
        (negligible.IsNegligible, negligible.Status, negligible.Food).ShouldBe((true, null, null));
        file.Products.Single(p => p.ExternalId == "densityonly").Density.ShouldBe(new NutritionDensity(1.0m, "Admin"));
        file.Products.Single(p => p.ExternalId == "weightsonly").UnitWeights!.Single().Source.ShouldBe("Admin");
    }

    [Fact]
    public async Task Export_SerialisesWithoutReviewerIdsOrDatabaseIds_AndRoundTripsThroughBytes()
    {
        var seeded = await SeedAsync();
        var (file, _) = await ExportAsync();

        var bytes = NutritionMappingTransfer.Serialize(file);
        var text = System.Text.Encoding.UTF8.GetString(bytes);
        var back = NutritionMappingTransfer.Deserialize(bytes);

        text.ShouldNotContain(seeded.Apple.ToString());
        text.ShouldNotContain(seeded.Products["confirmed"].ToString());
        text.ShouldNotContain("reviewedBy", Case.Insensitive);
        text.ShouldNotContain("\r");
        back.Products.Count.ShouldBe(file.Products.Count);
        NutritionMappingTransfer.Serialize(back).ShouldBe(bytes);
    }

    [Fact]
    public async Task Deserialize_RejectsAnUnknownFormatVersion()
    {
        var (file, _) = await new Func<Task<(NutritionMappingFile, int)>>(async () => { await SeedAsync(); return await ExportAsync(); })();
        var wrong = file with { Header = file.Header with { FormatVersion = 99 } };

        Should.Throw<InvalidDataException>(() => NutritionMappingTransfer.Deserialize(NutritionMappingTransfer.Serialize(wrong)));
    }

    [Fact]
    public async Task RoundTrip_ExportThenImportIntoAFreshDatabase_RebuildsTheReviewedState_AndASecondImportIsANoOp()
    {
        await SeedAsync();
        var (file, _) = await ExportAsync();
        await database.ResetAsync();
        var fresh = await SeedFreshAsync();

        var first = await ImportAsync(file);
        var second = await ImportAsync(file);

        first.Applied.ShouldBe(5);
        first.Conflicts.ShouldBeEmpty();
        first.UnknownFoods.ShouldBe(0);
        first.WeightsApplied.ShouldBe(2);
        second.Applied.ShouldBe(0);
        second.Unchanged.ShouldBe(5);

        await using var db = database.CreateDbContext();
        var confirmed = await ProfileOfAsync(db, fresh.Products["confirmed"], Token);
        (confirmed.MatchStatus, confirmed.MatchMethod, confirmed.FoodNutritionId).ShouldBe((NutritionMatchStatus.Confirmed, NutritionMatchMethod.Ai, fresh.Apple));
        (confirmed.DensityGPerMl, confirmed.DensitySource).ShouldBe((0.8m, DensitySource.Portion));
        confirmed.ReviewedAt.ShouldNotBeNull();
        (await ProfileOfAsync(db, fresh.Products["adminnone"], Token)).MatchStatus.ShouldBe(NutritionMatchStatus.NoMatch);
        (await ProfileOfAsync(db, fresh.Products["negligible"], Token)).IsNegligible.ShouldBeTrue();
        var piece = await db.ProductUnitWeights.AsNoTracking().SingleAsync(w => w.ProductId == fresh.Products["confirmed"], Token);
        (piece.Unit, piece.GramsPerUnit, piece.Status, piece.FoodPortionId).ShouldBe((Unit.Piece, 140m, UnitWeightStatus.Confirmed, null));
        (await db.ProductNutritionProfiles.AsNoTracking().CountAsync(Token)).ShouldBe(4); // the weights-only product gets weights but no profile row
    }

    private async Task<(Dictionary<string, Guid> Products, Guid Apple)> SeedFreshAsync()
    {
        await using var db = database.CreateDbContext();
        var s = await SourcesAsync(db, Token);
        var apple = Food(s["fineli"], "11", en: "Apple");
        db.FoodNutrition.AddRange(apple, Food(s["usda-sr"], "22", en: "Pear"));
        var products = new[] { "confirmed", "adminnone", "densityonly", "negligible", "weightsonly" }.Select(e => Product(e, en: e)).ToArray();
        db.Products.AddRange(products);
        await db.SaveChangesAsync(Token);
        return (products.ToDictionary(p => p.ExternalId!, p => p.Id), apple.Id);
    }

    [Fact]
    public async Task Import_KeepsAConfirmedDifferentMapping_AndReportsTheConflict()
    {
        var seeded = await SeedAsync();
        var (file, _) = await ExportAsync();
        await using (var db = database.CreateDbContext())
        {
            await db.ProductNutritionProfiles.Where(p => p.ProductId == seeded.Products["confirmed"])
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.FoodNutritionId, seeded.Pear), Token);
            await db.ProductUnitWeights.Where(w => w.ProductId == seeded.Products["confirmed"] && w.Unit == Unit.Piece)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.GramsPerUnit, 200m), Token);
        }

        var summary = await ImportAsync(file);

        summary.Conflicts.Count.ShouldBe(2);
        summary.Conflicts.ShouldContain(c => c.StartsWith("confirmed:", StringComparison.Ordinal) && c.Contains("Confirmed", StringComparison.Ordinal));
        summary.Conflicts.ShouldContain(c => c.Contains("200", StringComparison.Ordinal));
        await using var check = database.CreateDbContext();
        (await ProfileOfAsync(check, seeded.Products["confirmed"], Token)).FoodNutritionId.ShouldBe(seeded.Pear);
        (await check.ProductUnitWeights.AsNoTracking().SingleAsync(w => w.ProductId == seeded.Products["confirmed"] && w.Unit == Unit.Piece, Token)).GramsPerUnit.ShouldBe(200m);
    }

    [Fact]
    public async Task Import_UnknownExternalIdsAndUnknownFoods_AreReported_AndNothingElseBreaks()
    {
        await SeedAsync();
        var file = new NutritionMappingFile(
            new NutritionMappingHeader(1, Now, "n", 3),
            [
                new("does-not-exist", "Confirmed", "Admin", new NutritionFoodRef("fineli", "11"), null, null, null, null, null, null, Now),
                new("suggested", "Confirmed", "Admin", new NutritionFoodRef("fineli", "nope"), null, null, null, null, null, null, Now),
                new("suggested", "Confirmed", "Admin", new NutritionFoodRef("nosource", "11"), null, null, null, null, null, null, Now),
                new("adminnone", "NoMatch", "Admin", null, null, null, null, null, null, null, Now),
            ]);

        var summary = await ImportAsync(file);

        summary.UnknownProducts.ShouldBe(1);
        summary.UnknownFoods.ShouldBe(2);
        summary.Unknown.Count.ShouldBe(3);
        summary.Unchanged.ShouldBe(1);
        await using var db = database.CreateDbContext();
        (await ProfileOfAsync(db, (await db.Products.AsNoTracking().SingleAsync(p => p.ExternalId == "suggested", Token)).Id, Token)).MatchStatus.ShouldBe(NutritionMatchStatus.Suggested);
    }

    [Fact]
    public async Task Import_DryRun_ReportsWhatWouldChange_AndWritesNothing()
    {
        await SeedAsync();
        var (file, _) = await ExportAsync();
        await database.ResetAsync();
        var fresh = await SeedFreshAsync();

        var summary = await ImportAsync(file, dryRun: true);

        summary.Applied.ShouldBe(5);
        await using var db = database.CreateDbContext();
        (await db.ProductNutritionProfiles.CountAsync(Token)).ShouldBe(0);
        (await db.ProductUnitWeights.CountAsync(Token)).ShouldBe(0);
        fresh.Products.Count.ShouldBe(5);
    }

    [Fact]
    public async Task Import_ASuggestedProfileIsOverwrittenByReviewedData()
    {
        var seeded = await SeedAsync();
        var file = new NutritionMappingFile(
            new NutritionMappingHeader(1, Now, "n", 1),
            [new("suggested", "Confirmed", "Admin", new NutritionFoodRef("fineli", "11"), 80, null, null, false, null, null, Now)]);

        var summary = await ImportAsync(file);

        summary.Applied.ShouldBe(1);
        await using var db = database.CreateDbContext();
        var profile = await ProfileOfAsync(db, seeded.Products["suggested"], Token);
        (profile.MatchStatus, profile.MatchMethod, profile.FoodNutritionId, profile.MatchScore).ShouldBe((NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, seeded.Apple, 80));
    }

    [Fact]
    public async Task DefaultAmount_IsExported_AppliedIntoAnEmptyValue_KeptWhenReviewedAndDifferent_OverwrittenWhenUnreviewed()
    {
        var ids = new Dictionary<string, Guid>();
        await using (var db = database.CreateDbContext())
        {
            var s = await SourcesAsync(db, Token);
            var a = Food(s["fineli"], "11", en: "Apple");
            var p = Food(s["usda-sr"], "22", en: "Pear");
            db.FoodNutrition.AddRange(a, p);
            var products = new[] { Product("amountonly", en: "Oil"), Product("reviewed", en: "Butter"), Product("unreviewed", en: "Sugar"), Product("empty", en: "Lard") };
            db.Products.AddRange(products);
            await db.SaveChangesAsync(Token);
            ids = products.ToDictionary(x => x.ExternalId!, x => x.Id);
            var amountOnly = Profile(ids["amountonly"], null, NutritionMatchStatus.Unmatched, null);
            amountOnly.DefaultAmountGrams = 25m;
            var reviewed = Profile(ids["reviewed"], a.Id, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, Now);
            reviewed.DefaultAmountGrams = 15m;
            var unreviewed = Profile(ids["unreviewed"], p.Id, NutritionMatchStatus.Suggested, NutritionMatchMethod.Fuzzy);
            unreviewed.DefaultAmountGrams = 10m;
            db.ProductNutritionProfiles.AddRange(amountOnly, reviewed, unreviewed);
            await db.SaveChangesAsync(Token);
        }

        var (file, _) = await ExportAsync();

        // The amount alone is enough to be exported, and it is carried on reviewed profiles; "empty" has no profile.
        file.Products.Single(x => x.ExternalId == "amountonly").DefaultAmountGrams.ShouldBe(25m);
        file.Products.Single(x => x.ExternalId == "reviewed").DefaultAmountGrams.ShouldBe(15m);
        file.Products.Select(x => x.ExternalId).ShouldNotContain("empty");
        var json = NutritionMappingTransfer.Serialize(file);
        System.Text.Encoding.UTF8.GetString(json).ShouldContain("defaultAmountGrams");

        // Import: an empty value is filled (also without a profile), a reviewed different one is a conflict and kept,
        // an unreviewed one is overwritten.
        var incoming = new NutritionMappingFile(
            new NutritionMappingHeader(NutritionMappingTransfer.FormatVersion, Now, "n", 4),
            [
                new("empty", null, null, null, null, null, null, null, null, null, null, DefaultAmountGrams: 30m),
                new("reviewed", null, null, null, null, null, null, null, null, null, null, DefaultAmountGrams: 99m),
                new("unreviewed", null, null, null, null, null, null, null, null, null, null, DefaultAmountGrams: 12m),
                new("amountonly", null, null, null, null, null, null, null, null, null, null, DefaultAmountGrams: 25m),
            ]);

        var summary = await ImportAsync(incoming);

        summary.Conflicts.ShouldHaveSingleItem().ShouldStartWith("reviewed:");
        await using var check = database.CreateDbContext();
        (await ProfileOfAsync(check, ids["empty"], Token)).DefaultAmountGrams.ShouldBe(30m);
        (await ProfileOfAsync(check, ids["reviewed"], Token)).DefaultAmountGrams.ShouldBe(15m);
        (await ProfileOfAsync(check, ids["unreviewed"], Token)).DefaultAmountGrams.ShouldBe(12m);
        (await ProfileOfAsync(check, ids["amountonly"], Token)).DefaultAmountGrams.ShouldBe(25m);
    }

    [Fact]
    public async Task PortionPerServing_IsExportedOnlyWhenSet_AppliedIntoAnEmptyValue_KeptWhenReviewedAndDifferent_OverwrittenWhenUnreviewed()
    {
        var ids = new Dictionary<string, Guid>();
        await using (var db = database.CreateDbContext())
        {
            var s = await SourcesAsync(db, Token);
            var a = Food(s["fineli"], "11", en: "Apple");
            var p = Food(s["usda-sr"], "22", en: "Pear");
            db.FoodNutrition.AddRange(a, p);
            var products = new[] { Product("portiononly", en: "Salmon"), Product("reviewed", en: "Trout"), Product("unreviewed", en: "Carp"), Product("none", en: "Lard"), Product("empty", en: "Cod") };
            db.Products.AddRange(products);
            await db.SaveChangesAsync(Token);
            ids = products.ToDictionary(x => x.ExternalId!, x => x.Id);
            var portionOnly = Profile(ids["portiononly"], null, NutritionMatchStatus.Unmatched, null);
            portionOnly.PortionGramsPerServing = 175m;
            var reviewed = Profile(ids["reviewed"], a.Id, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, Now);
            reviewed.PortionGramsPerServing = 150m;
            var unreviewed = Profile(ids["unreviewed"], p.Id, NutritionMatchStatus.Suggested, NutritionMatchMethod.Fuzzy);
            unreviewed.PortionGramsPerServing = 160m;
            var none = Profile(ids["none"], a.Id, NutritionMatchStatus.Confirmed, NutritionMatchMethod.Admin, Now);
            db.ProductNutritionProfiles.AddRange(portionOnly, reviewed, unreviewed, none);
            await db.SaveChangesAsync(Token);
        }

        var (file, _) = await ExportAsync();

        // The portion alone is enough to be exported; a product without one carries no field at all.
        file.Products.Single(x => x.ExternalId == "portiononly").PortionGramsPerServing.ShouldBe(175m);
        file.Products.Single(x => x.ExternalId == "reviewed").PortionGramsPerServing.ShouldBe(150m);
        file.Products.Single(x => x.ExternalId == "none").PortionGramsPerServing.ShouldBeNull();
        var json = System.Text.Encoding.UTF8.GetString(NutritionMappingTransfer.Serialize(file));
        json.ShouldContain("portionGramsPerServing");
        var noneOnly = new NutritionMappingFile(file.Header, [file.Products.Single(x => x.ExternalId == "none")]);
        System.Text.Encoding.UTF8.GetString(NutritionMappingTransfer.Serialize(noneOnly)).ShouldNotContain("portionGramsPerServing");

        var incoming = new NutritionMappingFile(
            new NutritionMappingHeader(NutritionMappingTransfer.FormatVersion, Now, "n", 4),
            [
                new("empty", null, null, null, null, null, null, null, null, null, null, PortionGramsPerServing: 180m),
                new("reviewed", null, null, null, null, null, null, null, null, null, null, PortionGramsPerServing: 999m),
                new("unreviewed", null, null, null, null, null, null, null, null, null, null, PortionGramsPerServing: 170m),
                new("portiononly", null, null, null, null, null, null, null, null, null, null, PortionGramsPerServing: 175m),
            ]);

        var summary = await ImportAsync(incoming);

        summary.Conflicts.ShouldHaveSingleItem().ShouldStartWith("reviewed:");
        await using var check = database.CreateDbContext();
        (await ProfileOfAsync(check, ids["empty"], Token)).PortionGramsPerServing.ShouldBe(180m);
        (await ProfileOfAsync(check, ids["reviewed"], Token)).PortionGramsPerServing.ShouldBe(150m);
        (await ProfileOfAsync(check, ids["unreviewed"], Token)).PortionGramsPerServing.ShouldBe(170m);
        (await ProfileOfAsync(check, ids["portiononly"], Token)).PortionGramsPerServing.ShouldBe(175m);
    }

    [Fact]
    public async Task AnOldFile_WithoutThePortionField_StillImports_AndLeavesAStoredPortionAlone()
    {
        var seeded = await SeedAsync();
        await using (var db = database.CreateDbContext())
        {
            var productId = seeded.Products["suggested"];
            await db.ProductNutritionProfiles.Where(p => p.ProductId == productId)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.PortionGramsPerServing, 175m), Token);
        }

        // A file written before the field existed has no such property at all.
        var written = NutritionMappingTransfer.Serialize(new NutritionMappingFile(
            new NutritionMappingHeader(1, Now, "n", 1),
            [new("suggested", "Confirmed", "Admin", new NutritionFoodRef("fineli", "11"), 80, null, null, false, null, null, Now)]));
        System.Text.Encoding.UTF8.GetString(written).ShouldNotContain("portionGramsPerServing");
        var file = NutritionMappingTransfer.Deserialize(written);
        file.Products.Single().PortionGramsPerServing.ShouldBeNull();

        var summary = await ImportAsync(file);

        summary.Conflicts.ShouldBeEmpty();
        summary.Applied.ShouldBe(1);
        await using var check = database.CreateDbContext();
        var profile = await ProfileOfAsync(check, seeded.Products["suggested"], Token);
        profile.MatchStatus.ShouldBe(NutritionMatchStatus.Confirmed);
        profile.PortionGramsPerServing.ShouldBe(175m);
    }
}
