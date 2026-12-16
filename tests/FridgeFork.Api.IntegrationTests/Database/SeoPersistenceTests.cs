using FridgeFork.Api.IntegrationTests.Hosting;
using FridgeFork.Domain.Comments;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using FridgeFork.Infrastructure.Persistence;
using FridgeFork.Infrastructure.Persistence.Stores;

namespace FridgeFork.Api.IntegrationTests.Database;

/// <summary>
/// The persistence side of the SEO round: <see cref="CatalogueReader"/> projects <c>ContentSource</c> and the
/// <c>UpdatedAt</c> max rule, and <see cref="RecipeCommentCountReader"/> counts public comments.
/// </summary>
[Collection(DatabaseCollection.B)]
[Trait("DbGroup", "B")]
[Trait("Category", "Database")]
public sealed class SeoPersistenceTests(SqlServerFixture database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static Recipe NewRecipe(
        string slug,
        ContentSource source,
        DateTime recipeUpdatedAt,
        DateTime?[] translationUpdatedAts,
        DateTime? deletedAt = null)
    {
        var id = Guid.NewGuid();
        Language[] langs = [Language.En, Language.Bg, Language.Fi];
        return new Recipe
        {
            Id = id,
            Slug = slug,
            Minutes = 10,
            BaseServings = 2,
            Difficulty = Difficulty.Easy,
            Course = Course.Main,
            Cuisine = "italian",
            ClassificationStatus = ClassificationStatus.Confirmed,
            Origin = Origin.Catalogue,
            Visibility = Visibility.Public,
            ContentSource = source,
            CreatedAt = T0,
            UpdatedAt = recipeUpdatedAt,
            DeletedAt = deletedAt,
            Translations =
            [
                .. translationUpdatedAts.Select((at, i) => new RecipeTranslation
                {
                    RecipeId = id,
                    Lang = langs[i],
                    Title = $"{slug} {i}",
                    Description = "d",
                    Status = i == 0 ? TranslationStatus.Source : TranslationStatus.Reviewed,
                    UpdatedAt = at ?? T0,
                }),
            ],
        };
    }

    // ---- CatalogueReader

    [Fact]
    public async Task CatalogueReader_UpdatedAt_IsTheMaxOfRecipeAndTranslations_AndContentSourceIsProjected()
    {
        await database.ResetAsync(Token);
        var newerTranslation = NewRecipe("newer-translation", ContentSource.Kaggle, T0.AddDays(1), [T0, T0.AddDays(5), T0.AddDays(2)]);
        var newerRecipe = NewRecipe("newer-recipe", ContentSource.User, T0.AddDays(9), [T0, T0.AddDays(1), T0.AddDays(2)]);
        var noTranslations = NewRecipe("no-translations", ContentSource.Admin, T0.AddDays(3), []);
        var gotvach = NewRecipe("gotvach", ContentSource.Gotvach, T0, [T0, T0, T0]);
        await using (var db = database.CreateDbContext())
        {
            db.Recipes.AddRange(newerTranslation, newerRecipe, noTranslations, gotvach);
            await db.SaveChangesAsync(Token);
        }

        await using var read = database.CreateDbContext();
        var reader = new CatalogueReader(read);
        var all = (await reader.ReadAllAsync(Token)).Recipes.ToDictionary(r => r.Slug);
        var some = (await reader.ReadRecipesAsync([newerTranslation.Id, noTranslations.Id], Token)).Recipes.ToDictionary(r => r.Slug);

        all["newer-translation"].UpdatedAt.ShouldBe(T0.AddDays(5));
        all["newer-recipe"].UpdatedAt.ShouldBe(T0.AddDays(9));
        all["no-translations"].UpdatedAt.ShouldBe(T0.AddDays(3));
        all["newer-translation"].ContentSource.ShouldBe(ContentSource.Kaggle);
        all["newer-recipe"].ContentSource.ShouldBe(ContentSource.User);
        all["gotvach"].ContentSource.ShouldBe(ContentSource.Gotvach);
        some.Keys.OrderBy(k => k).ShouldBe(["newer-translation", "no-translations"]);
        some["newer-translation"].UpdatedAt.ShouldBe(T0.AddDays(5));
        some["no-translations"].UpdatedAt.ShouldBe(T0.AddDays(3));
        some["newer-translation"].ContentSource.ShouldBe(ContentSource.Kaggle);
        some["no-translations"].ContentSource.ShouldBe(ContentSource.Admin);
    }

    // ---- comment counts

    private static Comment NewComment(Guid recipeId, DateTime? deletedAt = null, DateTime? hiddenAt = null, Guid? threadId = null) => new()
    {
        Id = Guid.NewGuid(),
        RecipeId = recipeId,
        ThreadId = threadId,
        Body = "text",
        CreatedAt = T0,
        DeletedAt = deletedAt,
        HiddenAt = hiddenAt,
    };

    [Fact]
    public async Task CommentCounts_ExcludeDeletedHiddenAndSoftDeletedRecipes_IncludeReplies()
    {
        await database.ResetAsync(Token);
        var live = NewRecipe("live", ContentSource.Kaggle, T0, [T0]);
        var gone = NewRecipe("gone", ContentSource.Kaggle, T0, [T0], deletedAt: T0.AddDays(1));
        var silent = NewRecipe("silent", ContentSource.Kaggle, T0, [T0]);
        var unknown = Guid.NewGuid();
        await using (var db = database.CreateDbContext())
        {
            db.Recipes.AddRange(live, gone, silent);
            var root = NewComment(live.Id);
            db.Comments.AddRange(
                root,
                NewComment(live.Id, threadId: root.Id),
                NewComment(live.Id, deletedAt: T0),
                NewComment(live.Id, hiddenAt: T0),
                NewComment(gone.Id));
            await db.SaveChangesAsync(Token);
        }

        await using var read = database.CreateDbContext();
        var reader = new RecipeCommentCountReader(read);
        var all = await reader.GetAllCountsAsync(Token);

        all[live.Id].ShouldBe(2);
        all.ContainsKey(gone.Id).ShouldBeFalse();
        all.ContainsKey(silent.Id).ShouldBeFalse();
        (await reader.GetCountAsync(live.Id, Token)).ShouldBe(2);
        (await reader.GetCountAsync(gone.Id, Token)).ShouldBe(0);
        (await reader.GetCountAsync(silent.Id, Token)).ShouldBe(0);
        (await reader.GetCountAsync(unknown, Token)).ShouldBe(0);
    }
}
