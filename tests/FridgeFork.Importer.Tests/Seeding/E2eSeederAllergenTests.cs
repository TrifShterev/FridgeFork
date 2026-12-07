using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Seeding;
using FridgeFork.Importer.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Seeding;

/// <summary><c>seed --profile e2e</c> and the allergen fixtures the E2E tests rely on; a re-run changes nothing.</summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class E2eSeederAllergenTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task SeedAsync(bool reset = false) =>
        E2eSeeder.RunAsync(new SeedOptions(database.ConnectionString, Reset: reset), TextWriter.Null, Token);

    private async Task<Dictionary<string, Product>> ProductsAsync()
    {
        await using var db = database.CreateDbContext();
        return await db.Products.AsNoTracking().Where(p => p.ExternalId != null && p.ExternalId.StartsWith("e2e:")).ToDictionaryAsync(p => p.ExternalId!, Token);
    }

    [Fact]
    public async Task Seed_WritesTheDocumentedAllergenFixtures()
    {
        await SeedAsync();

        var products = await ProductsAsync();
        void Confirmed(string key, Allergen expected)
        {
            products[$"e2e:{key}"].AllergenStatus.ShouldBe(ClassificationStatus.Confirmed, key);
            products[$"e2e:{key}"].Allergens.ShouldBe(expected, key);
        }

        Confirmed("milk", Allergen.Milk);
        Confirmed("flour", Allergen.Gluten | Allergen.Wheat);
        Confirmed("hazelnut", Allergen.Nuts | Allergen.Hazelnut);
        Confirmed("walnut", Allergen.Nuts | Allergen.Walnut);
        Confirmed("apple", Allergen.None);
        Confirmed("honey", Allergen.None);
        Confirmed("cinnamon", Allergen.None);
        var oats = products["e2e:oats"];
        oats.AllergenStatus.ShouldBe(ClassificationStatus.Suggested);
        oats.Allergens.ShouldBe(Allergen.Gluten | Allergen.Oats);
        oats.AllergenDraftConfidence.ShouldBe("low");
        oats.AllergenDraftReason.ShouldNotBeNullOrWhiteSpace();
        products.Count.ShouldBe(43, "the e2e catalogue is 43 products");
    }

    [Fact]
    public async Task Seed_RecipeCompleteness_BakedApplesComplete_OthersIncomplete()
    {
        await SeedAsync();

        await using var db = database.CreateDbContext();
        var recipes = await db.Recipes.AsNoTracking()
            .Where(r => r.Slug == "baked-apples" || r.Slug == "sweet-pancakes" || r.Slug == "apple-porridge")
            .Select(r => new { r.Slug, Lines = r.Ingredients.Join(db.Products, i => i.ProductId, p => p.Id, (i, p) => new { i.IsOptional, p.Allergens, p.AllergenStatus }).ToList() })
            .ToListAsync(Token);

        var baked = recipes.Single(r => r.Slug == "baked-apples");
        baked.Lines.ShouldAllBe(l => l.AllergenStatus == ClassificationStatus.Confirmed);
        baked.Lines.Where(l => !l.IsOptional).Aggregate(Allergen.None, (acc, l) => acc | l.Allergens).ShouldBe(Allergen.Nuts | Allergen.Walnut);
        recipes.Single(r => r.Slug == "sweet-pancakes").Lines.ShouldContain(l => l.AllergenStatus != ClassificationStatus.Confirmed);
        recipes.Single(r => r.Slug == "apple-porridge").Lines.ShouldContain(l => l.AllergenStatus == ClassificationStatus.Suggested);
    }

    [Fact]
    public async Task Seed_ASecondRun_ChangesNoAllergenRow()
    {
        await SeedAsync();
        var before = await ProductsAsync();

        await SeedAsync();
        var after = await ProductsAsync();

        after.Keys.ShouldBe(before.Keys, ignoreOrder: true);
        foreach (var (key, product) in after)
        {
            product.Allergens.ShouldBe(before[key].Allergens, key);
            product.AllergenStatus.ShouldBe(before[key].AllergenStatus, key);
            product.AllergensReviewedAt.ShouldBe(before[key].AllergensReviewedAt, key);
            product.AllergenDraftReason.ShouldBe(before[key].AllergenDraftReason, key);
        }
    }
}
