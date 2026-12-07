using System.Text;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Pipeline;

/// <summary>
/// export-allergens / import-allergens against a real SQL Server: Confirmed products only, deterministic, no reviewer id;
/// import is idempotent and never overwrites a different Confirmed set.
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class AllergenTransferTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Now = new(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Reviewed = new(2026, 12, 1, 8, 30, 0, DateTimeKind.Utc);

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<Guid> AddAsync(string? externalId, ClassificationStatus status = ClassificationStatus.Unclassified, Allergen allergens = Allergen.None, Guid? reviewer = null)
    {
        await using var db = database.CreateDbContext();
        var product = new Product
        {
            Id = Guid.NewGuid(),
            ExternalId = externalId,
            Category = ProductCategory.Vegetables,
            Status = ProductStatus.Active,
            CreatedAt = Now,
            UpdatedAt = Now,
        };
        product.Translations.Add(new ProductTranslation { Lang = Language.Bg, Name = externalId ?? "без ключ", Status = TranslationStatus.Source, UpdatedAt = Now });
        if (status == ClassificationStatus.Confirmed)
        {
            product.ConfirmAllergens(allergens, reviewer, Reviewed);
        }
        else if (status == ClassificationStatus.Suggested)
        {
            product.SuggestAllergens(allergens, "low", "draft");
        }

        db.Products.Add(product);
        await db.SaveChangesAsync(Token);
        return product.Id;
    }

    private async Task<Product> LoadAsync(Guid id)
    {
        await using var db = database.CreateDbContext();
        return await db.Products.AsNoTracking().SingleAsync(p => p.Id == id, Token);
    }

    private static AllergenFile File(params AllergenFileProduct[] products) =>
        new(new AllergenFileHeader(AllergenTransfer.FormatVersion, Now, AllergenTransfer.HeaderNote, products.Length), [.. products]);

    // ---------------------------------------------------------------- export

    [Fact]
    public async Task Export_HoldsConfirmedProductsOnly_SortedByExternalId_WithoutTheReviewerId_AndCountsTheSkipped()
    {
        await AddAsync("b:milk", ClassificationStatus.Confirmed, Allergen.Milk, Guid.NewGuid());
        await AddAsync("a:flour", ClassificationStatus.Confirmed, Allergen.Wheat, Guid.NewGuid());
        await AddAsync("c:none", ClassificationStatus.Confirmed, Allergen.None);
        await AddAsync("d:draft", ClassificationStatus.Suggested, Allergen.Fish);
        await AddAsync("e:unclassified");
        await AddAsync(null, ClassificationStatus.Confirmed, Allergen.Eggs);

        await using var db = database.CreateDbContext();
        var (file, skipped) = await AllergenTransfer.ExportAsync(db, Now, Token);

        skipped.ShouldBe(1);
        file.Products.Select(p => p.ExternalId).ShouldBe(["a:flour", "b:milk", "c:none"]);
        file.Products[0].Allergens.ShouldBe(["gluten", "wheat"]);
        file.Products[2].Allergens.ShouldBeEmpty();
        file.Products[0].ReviewedAt.ShouldBe(Reviewed);
        file.Header.Products.ShouldBe(3);
        file.Header.FormatVersion.ShouldBe(1);

        var text = Encoding.UTF8.GetString(AllergenTransfer.Serialize(file));
        text.ShouldNotContain("reviewedBy", Case.Insensitive);
        text.ShouldNotContain("d:draft");
        text.ShouldNotContain("e:unclassified");
        text.EndsWith('\n').ShouldBeTrue();
        text.ShouldNotContain("\r");
    }

    [Fact]
    public async Task Export_IsDeterministic_AndRoundTripsThroughSerialize()
    {
        await AddAsync("a:flour", ClassificationStatus.Confirmed, Allergen.Wheat);
        await AddAsync("b:almond", ClassificationStatus.Confirmed, Allergen.Macadamia);

        await using var db = database.CreateDbContext();
        var first = AllergenTransfer.Serialize((await AllergenTransfer.ExportAsync(db, Now, Token)).File);
        var second = AllergenTransfer.Serialize((await AllergenTransfer.ExportAsync(db, Now, Token)).File);

        first.ShouldBe(second);
        var back = AllergenTransfer.Deserialize(first);
        back.Products.Select(p => p.ExternalId).ShouldBe(["a:flour", "b:almond"]);
        back.Products[1].Allergens.ShouldBe(["nuts", "macadamia"]);
    }

    [Fact]
    public void Deserialize_RejectsAnUnknownFormatVersion()
    {
        var bytes = AllergenTransfer.Serialize(new AllergenFile(new AllergenFileHeader(99, Now, "x", 0), []));

        Should.Throw<InvalidDataException>(() => AllergenTransfer.Deserialize(bytes));
    }

    // ---------------------------------------------------------------- import

    [Fact]
    public async Task Import_Classifies_New_Identical_Conflicting_Unknown_AndInvalidEntries()
    {
        var fresh = await AddAsync("t:fresh");
        var draft = await AddAsync("t:draft", ClassificationStatus.Suggested, Allergen.Fish);
        var same = await AddAsync("t:same", ClassificationStatus.Confirmed, Allergen.Milk);
        var conflict = await AddAsync("t:conflict", ClassificationStatus.Confirmed, Allergen.Milk);
        var file = File(
            new("t:fresh", ["wheat", "milk"], Reviewed),
            new("t:draft", [], null),
            new("t:same", ["milk"], Reviewed),
            new("t:conflict", ["eggs"], Reviewed),
            new("t:unknown", ["milk"], Reviewed),
            new("t:badcode", ["unobtainium"], Reviewed),
            new("t:glutenalone", ["gluten"], Reviewed));
        await AddAsync("t:badcode");
        await AddAsync("t:glutenalone");

        await using var db = database.CreateDbContext();
        var summary = await AllergenTransfer.ImportAsync(db, file, dryRun: false, Now, Token);

        summary.Applied.ShouldBe(2);
        summary.Unchanged.ShouldBe(1);
        summary.Conflicts.ShouldHaveSingleItem().ShouldContain("t:conflict");
        summary.Unknown.ShouldBe(1);
        summary.UnknownIds.ShouldBe(["t:unknown"]);
        summary.Invalid.ShouldBe(2);

        var f = await LoadAsync(fresh);
        f.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        f.Allergens.ShouldBe(Allergen.Gluten | Allergen.Wheat | Allergen.Milk);
        f.AllergensReviewedAt.ShouldBe(Reviewed);
        f.AllergensReviewedBy.ShouldBeNull("imported reviewed data has no reviewer id");
        var d = await LoadAsync(draft);
        d.AllergenStatus.ShouldBe(ClassificationStatus.Confirmed);
        d.Allergens.ShouldBe(Allergen.None, "an empty list is reviewed, contains none");
        d.AllergensReviewedAt.ShouldBe(Now, "a missing date falls back to now");
        (await LoadAsync(conflict)).Allergens.ShouldBe(Allergen.Milk, "a conflict is reported, never overwritten");
        (await LoadAsync(same)).AllergensReviewedAt.ShouldBe(Reviewed);
    }

    [Fact]
    public async Task Import_DryRun_WritesNothing()
    {
        var fresh = await AddAsync("t:fresh");
        var file = File(new AllergenFileProduct("t:fresh", ["milk"], Reviewed));

        await using (var db = database.CreateDbContext())
        {
            var summary = await AllergenTransfer.ImportAsync(db, file, dryRun: true, Now, Token);
            summary.Applied.ShouldBe(1);
        }

        var product = await LoadAsync(fresh);
        product.AllergenStatus.ShouldBe(ClassificationStatus.Unclassified);
        product.Allergens.ShouldBe(Allergen.None);
    }

    [Fact]
    public async Task Import_ASecondRun_IsANoOp()
    {
        await AddAsync("t:a");
        await AddAsync("t:b");
        var file = File(new AllergenFileProduct("t:a", ["milk"], Reviewed), new AllergenFileProduct("t:b", [], Reviewed));

        await using (var db = database.CreateDbContext())
        {
            (await AllergenTransfer.ImportAsync(db, file, false, Now, Token)).Applied.ShouldBe(2);
        }

        await using var again = database.CreateDbContext();
        var second = await AllergenTransfer.ImportAsync(again, file, false, Now.AddDays(1), Token);

        second.Applied.ShouldBe(0);
        second.Unchanged.ShouldBe(2);
        second.Conflicts.ShouldBeEmpty();
    }

    [Fact]
    public async Task ExportThenImport_IntoAnotherDatabaseState_CarriesTheReviewedSet()
    {
        await AddAsync("t:a", ClassificationStatus.Confirmed, Allergen.Macadamia | Allergen.Eggs);
        await using var source = database.CreateDbContext();
        var (file, _) = await AllergenTransfer.ExportAsync(source, Now, Token);
        await database.ResetAsync();
        var target = await AddAsync("t:a", ClassificationStatus.Suggested, Allergen.Fish);

        await using var db = database.CreateDbContext();
        await AllergenTransfer.ImportAsync(db, AllergenTransfer.Deserialize(AllergenTransfer.Serialize(file)), false, Now, Token);

        (await LoadAsync(target)).Allergens.ShouldBe(Allergen.Nuts | Allergen.Macadamia | Allergen.Eggs);
    }
}
