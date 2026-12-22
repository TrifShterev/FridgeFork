using System.Text.Json;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Recipes;
using FridgeFork.Importer.Csv;
using FridgeFork.Importer.Pipeline;
using FridgeFork.Importer.Tests.Nutrition;
using FridgeFork.Importer.Tests.Support;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Tests.Csv;

/// <summary>
/// <c>rematch-csv-lines</c> against a real SQL Server: rename evidence, the kept-row position mapping, <c>--only</c>,
/// admin-edited recipes, dry run, the retrying execution strategy and idempotence.
/// </summary>
[Collection(ImporterDatabaseCollection.Name)]
[Trait("Category", "Database")]
public sealed class RematchCsvLinesCommandTests(ImporterDatabaseFixture database) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime Old = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory _staging = new();
    private readonly TempDirectory _report = new();

    public async ValueTask InitializeAsync() => await database.ResetAsync();

    public ValueTask DisposeAsync()
    {
        _staging.Dispose();
        _report.Dispose();
        return ValueTask.CompletedTask;
    }

    private static StructuredRowRecord Row(string product, bool skip = false) => new(product, 1m, null, "g", false, null, skip);

    private void Stage(string key, params StructuredRowRecord[] rows) =>
        new Staging(_staging.Path).StructuredRecipes.Append([new StructuredRecipeRecord(key, "main", "any", "easy", 30, 4, [.. rows], "h")]);

    private static async Task<Product> AddProductAsync(FridgeForkDbContext db, string ext, string en, params string[] synonyms)
    {
        var p = NutritionTestSeed.Product(ext, bg: "bg-" + ext, en: en, enSynonyms: synonyms);
        db.Products.Add(p);
        await db.SaveChangesAsync(Token);
        return p;
    }

    private static async Task RenamedAsync(FridgeForkDbContext db, Product product, string formerEn)
    {
        db.AuditLogs.Add(new AuditLog
        {
            Action = "products.names-updated",
            TargetType = "Product",
            TargetId = product.Id.ToString(),
            At = Old,
            DetailsJson = JsonSerializer.Serialize(new { en = new { old = formerEn, @new = "x" } }),
        });
        await db.SaveChangesAsync(Token);
    }

    private static async Task<Guid> AddRecipeAsync(FridgeForkDbContext db, string ext, bool adminEdited, params Product[] lineProducts)
    {
        var recipe = new Recipe
        {
            Slug = "r-" + ext.Replace(':', '-'),
            ExternalId = ext,
            BaseServings = 2,
            AdminEditedAt = adminEdited ? Old : null,
            CreatedAt = Old,
            UpdatedAt = Old,
        };
        var pos = 1;
        foreach (var p in lineProducts)
        {
            recipe.Ingredients.Add(new RecipeIngredient { ProductId = p.Id, Position = pos++, Quantity = Quantity.Of(1, Unit.Gram) });
        }

        db.Recipes.Add(recipe);
        await db.SaveChangesAsync(Token);
        return recipe.Id;
    }

    private async Task<string> RunAsync(bool apply, FridgeForkDbContext? db = null, params string[] only)
    {
        var own = db is null;
        db ??= database.CreateDbContext();
        try
        {
            var w = new StringWriter();
            var code = await RematchCsvLinesCommand.RunAsync(db, _staging.Path, _report.Path, apply, new HashSet<string>(only), w, Token);
            Assert.Equal(0, code);
            return w.ToString();
        }
        finally
        {
            if (own)
            {
                await db.DisposeAsync();
            }
        }
    }

    private async Task<Guid?[]> ProductsAsync(Guid recipeId)
    {
        await using var db = database.CreateDbContext();
        return await db.RecipeIngredients.AsNoTracking().Where(i => i.RecipeId == recipeId).OrderBy(i => i.Position).Select(i => (Guid?)i.ProductId).ToArrayAsync(Token);
    }

    private async Task<DateTime> UpdatedAtAsync(Guid recipeId)
    {
        await using var db = database.CreateDbContext();
        return await db.Recipes.AsNoTracking().Where(r => r.Id == recipeId).Select(r => r.UpdatedAt).SingleAsync(Token);
    }

    private string Report() => File.ReadAllText(Path.Combine(_report.Path, "rematch-csv-lines-report.csv"));

    private sealed record Renamed(Product Scallion, Product GreenOnion);

    /// <summary>"scallion" was the former name of the product now called "green onion"; a separate product is named "scallion" today.</summary>
    private static async Task<Renamed> SeedRenameAsync(FridgeForkDbContext db, string suffix = "")
    {
        var scallion = await AddProductAsync(db, "en:scallion" + suffix, "scallion" + suffix);
        var green = await AddProductAsync(db, "en:green-onion" + suffix, "green onion" + suffix);
        await RenamedAsync(db, green, "scallion" + suffix);
        return new Renamed(scallion, green);
    }

    [Fact]
    public async Task Position_maps_to_the_kept_rows_when_skip_and_empty_rows_are_present()
    {
        Guid recipeId;
        Product scallion, tomato;
        await using (var db = database.CreateDbContext())
        {
            var r = await SeedRenameAsync(db);
            scallion = r.Scallion;
            tomato = await AddProductAsync(db, "en:tomato", "tomato");
            recipeId = await AddRecipeAsync(db, "epi:1", false, r.GreenOnion, tomato);
        }

        // Kept rows: "scallion" (position 1) and "tomatoes" (position 2); the section header and the empty row do not count.
        Stage("epi:1", Row("For the sauce", skip: true), Row("scallion"), Row(""), Row("tomatoes"));

        var output = await RunAsync(apply: true);

        Assert.Equal([scallion.Id, tomato.Id], await ProductsAsync(recipeId));
        Assert.Contains("moved: 1", output);
    }

    [Fact]
    public async Task A_line_with_rename_evidence_moves()
    {
        Guid recipeId;
        Product scallion;
        await using (var db = database.CreateDbContext())
        {
            var r = await SeedRenameAsync(db);
            scallion = r.Scallion;
            recipeId = await AddRecipeAsync(db, "epi:1", false, r.GreenOnion);
        }

        Stage("epi:1", Row("Scallion"));
        await RunAsync(apply: true);

        Assert.Equal([scallion.Id], await ProductsAsync(recipeId));
        Assert.Contains("moved", Report());
    }

    [Theory]
    [InlineData("tomato", "tomato", new string[0])]       // exact name
    [InlineData("tomatoes", "tomato", new string[0])]     // singular of the source
    [InlineData("roma", "tomato", new[] { "roma" })]      // synonym of the current product, while another product carries the name
    public async Task A_line_whose_product_still_matches_stays(string source, string productName, string[] synonyms)
    {
        Guid recipeId;
        Product current;
        await using (var db = database.CreateDbContext())
        {
            current = await AddProductAsync(db, "en:current", productName, synonyms);
            if (synonyms.Length > 0)
            {
                await AddProductAsync(db, "en:other", source); // a name match beats the synonym, so the resolved product differs
                await RenamedAsync(db, current, source);        // even with evidence, a still-matching line must not move
            }

            recipeId = await AddRecipeAsync(db, "epi:1", false, current);
        }

        Stage("epi:1", Row(source));
        var output = await RunAsync(apply: true);

        Assert.Equal([current.Id], await ProductsAsync(recipeId));
        Assert.DoesNotContain("moved:", output);
        Assert.DoesNotContain("kept-no-rename-evidence", output);
    }

    [Fact]
    public async Task A_mismatch_without_rename_evidence_is_reported_and_stays()
    {
        Guid recipeId;
        Product herb;
        await using (var db = database.CreateDbContext())
        {
            herb = await AddProductAsync(db, "en:herb", "herb");
            await AddProductAsync(db, "en:chives", "chives");
            recipeId = await AddRecipeAsync(db, "epi:1", false, herb);
        }

        Stage("epi:1", Row("chives"));
        var output = await RunAsync(apply: true);

        Assert.Equal([herb.Id], await ProductsAsync(recipeId));
        Assert.Contains("kept-no-rename-evidence: 1", output);
        Assert.Contains("kept-no-rename-evidence", Report());
    }

    [Fact]
    public async Task Only_limits_the_moves_and_the_other_groups_are_not_selected()
    {
        Guid r1, r2;
        Product s1, g2, g1;
        await using (var db = database.CreateDbContext())
        {
            var a = await SeedRenameAsync(db, " a");
            var b = await SeedRenameAsync(db, " b");
            s1 = a.Scallion;
            g1 = a.GreenOnion;
            g2 = b.GreenOnion;
            r1 = await AddRecipeAsync(db, "epi:1", false, a.GreenOnion);
            r2 = await AddRecipeAsync(db, "epi:2", false, b.GreenOnion);
        }

        Stage("epi:1", Row("scallion a"));
        Stage("epi:2", Row("scallion b"));
        var output = await RunAsync(apply: true, only: "en:green-onion a");

        Assert.Equal([s1.Id], await ProductsAsync(r1));
        Assert.Equal([g2.Id], await ProductsAsync(r2));
        Assert.Contains("not-selected: 1", output);
        Assert.Contains("moved: 1", output);
        Assert.NotEqual(g1.Id, g2.Id);
    }

    [Fact]
    public async Task An_admin_edited_recipe_is_skipped_and_reported()
    {
        Guid recipeId;
        Product green;
        await using (var db = database.CreateDbContext())
        {
            var r = await SeedRenameAsync(db);
            green = r.GreenOnion;
            recipeId = await AddRecipeAsync(db, "epi:1", adminEdited: true, green);
        }

        Stage("epi:1", Row("scallion"));
        var output = await RunAsync(apply: true);

        Assert.Equal([green.Id], await ProductsAsync(recipeId));
        Assert.Contains("skipped-admin-edited: 1", output);
        Assert.Equal(Old, await UpdatedAtAsync(recipeId));
    }

    [Fact]
    public async Task Unresolved_names_are_reported_and_untouched()
    {
        Guid recipeId;
        Product herb;
        await using (var db = database.CreateDbContext())
        {
            herb = await AddProductAsync(db, "en:herb", "herb");
            recipeId = await AddRecipeAsync(db, "epi:1", false, herb);
        }

        Stage("epi:1", Row("zzz unknown thing"));
        var output = await RunAsync(apply: true);

        Assert.Equal([herb.Id], await ProductsAsync(recipeId));
        Assert.Contains("unresolved: 1", output);
        Assert.Equal(Old, await UpdatedAtAsync(recipeId));
    }

    [Fact]
    public async Task A_dry_run_writes_nothing()
    {
        Guid recipeId;
        Product green;
        await using (var db = database.CreateDbContext())
        {
            var r = await SeedRenameAsync(db);
            green = r.GreenOnion;
            recipeId = await AddRecipeAsync(db, "epi:1", false, green);
        }

        Stage("epi:1", Row("scallion"));
        var output = await RunAsync(apply: false);

        Assert.Equal([green.Id], await ProductsAsync(recipeId));
        Assert.Equal(Old, await UpdatedAtAsync(recipeId));
        Assert.Contains("would-move: 1", output);
        Assert.Contains("Dry run", output);
    }

    [Fact]
    public async Task Apply_works_under_the_retrying_execution_strategy_and_a_second_apply_moves_nothing()
    {
        Guid recipeId;
        Product scallion;
        await using (var seed = database.CreateDbContext())
        {
            var r = await SeedRenameAsync(seed);
            scallion = r.Scallion;
            recipeId = await AddRecipeAsync(seed, "epi:1", false, r.GreenOnion);
        }

        Stage("epi:1", Row("scallion"));

        var options = new DbContextOptionsBuilder<FridgeForkDbContext>();
        options.UseFridgeForkSqlServer(database.ConnectionString, enableRetryOnFailure: true);
        await using (var retrying = new FridgeForkDbContext(options.Options))
        {
            Assert.True(retrying.Database.CreateExecutionStrategy().RetriesOnFailure);
            await RunAsync(apply: true, retrying);
        }

        Assert.Equal([scallion.Id], await ProductsAsync(recipeId));

        var second = await RunAsync(apply: true);
        Assert.Equal([scallion.Id], await ProductsAsync(recipeId));
        Assert.Contains("Moved 0 lines", second);
    }

    [Fact]
    public async Task UpdatedAt_is_bumped_only_for_touched_recipes()
    {
        Guid touched, untouched;
        await using (var db = database.CreateDbContext())
        {
            var r = await SeedRenameAsync(db);
            var tomato = await AddProductAsync(db, "en:tomato", "tomato");
            touched = await AddRecipeAsync(db, "epi:1", false, r.GreenOnion);
            untouched = await AddRecipeAsync(db, "epi:2", false, tomato);
        }

        Stage("epi:1", Row("scallion"));
        Stage("epi:2", Row("tomato"));
        await RunAsync(apply: true);

        Assert.True(await UpdatedAtAsync(touched) > Old);
        Assert.Equal(Old, await UpdatedAtAsync(untouched));
    }
}
