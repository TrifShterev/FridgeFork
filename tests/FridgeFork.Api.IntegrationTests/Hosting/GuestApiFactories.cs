using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Abstractions.Comments;
using FridgeFork.Application.Abstractions.Companies;
using FridgeFork.Application.Abstractions.Features;
using FridgeFork.Application.Abstractions.Ratings;
using FridgeFork.Application.Abstractions.Recipes;
using Microsoft.Extensions.Hosting;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// The API pipeline with an in-memory catalogue instead of a database: the <see cref="CatalogueIndex"/> is loaded
/// from <see cref="GuestCatalogue"/> before the first request, and the persistence ports are fakes. Nothing here
/// needs Docker. <paramref name="launchPublic"/> sets <c>Launch:Public</c> (null leaves the environment default).
/// </summary>
public abstract class GuestApiFactory(string environment, string? launchPublic) : ApiFactory(environment)
{
    /// <summary>When true the index is loaded with classified products (diets are computed). Default: unclassified.</summary>
    protected virtual bool ClassifyDiets => false;

    /// <summary>The snapshot the index loads at start-up (the detail reader and reload reader keep <see cref="GuestCatalogue.Snapshot"/>).</summary>
    protected virtual CatalogueSnapshot BuildSnapshot() => GuestCatalogue.Snapshot(ClassifyDiets);

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        if (launchPublic is not null)
        {
            builder.UseSetting("Launch:Public", launchPublic);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<CatalogueIndex>();
            services.AddSingleton(_ =>
            {
                var index = new CatalogueIndex(TimeProvider.System);
                index.Load(BuildSnapshot());
                return index;
            });
            services.RemoveAll<ICatalogueReader>();
            services.AddScoped<ICatalogueReader, GuestCatalogue.Reader>();
            services.RemoveAll<IRecipeDetailReader>();
            services.AddScoped<IRecipeDetailReader, GuestCatalogue.DetailReader>();

            // Other DB-backed ports the guest endpoints may resolve: empty in-memory fakes.
            services.RemoveAll<IRecipeCommentCountReader>();
            services.AddScoped<IRecipeCommentCountReader, NoCommentCountReader>();
            services.RemoveAll<IRecipeRatingStore>();
            services.AddScoped<IRecipeRatingStore, NoRatingStore>();
            // NutritionAccess (the recipe page, cards and SEO feeds) reads the "nutrition" switch through IFeatureAvailability, whose store is
            // the database: no saved switches here, so the configuration value (Nutrition:Enabled) decides.
            services.RemoveAll<IFeatureSwitchStore>();
            services.AddScoped<IFeatureSwitchStore, NoFeatureSwitchStore>();
            services.RemoveAll<ICompanyDirectory>();
            services.AddScoped<ICompanyDirectory, NoCompanyDirectory>();

            // This host has no database: drop every hosted service except the catalogue warm-up (which reads the fake
            // reader). A future DB-backed worker then cannot break these hosts.
            foreach (var descriptor in services
                         .Where(d => d.ServiceType == typeof(IHostedService)
                             && d.ImplementationType?.Name != "StartupWarmup")
                         .ToList())
            {
                services.Remove(descriptor);
            }
        });
    }
}

internal sealed class NoRatingStore : IRecipeRatingStore
{
    public Task UpsertAsync(Guid userId, Guid recipeId, byte stars, DateTime nowUtc, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<bool> DeleteAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<byte?> GetMineAsync(Guid userId, Guid recipeId, CancellationToken cancellationToken) => Task.FromResult<byte?>(null);
    public Task<RatingTotals> GetTotalsAsync(Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(RatingTotals.None);
    public Task<IReadOnlyDictionary<Guid, RatingTotals>> GetAllTotalsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, RatingTotals>>(new Dictionary<Guid, RatingTotals>());
}

internal sealed class NoCommentCountReader : IRecipeCommentCountReader
{
    public Task<IReadOnlyDictionary<Guid, int>> GetAllCountsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(new Dictionary<Guid, int>());
    public Task<int> GetCountAsync(Guid recipeId, CancellationToken cancellationToken) => Task.FromResult(0);
}

internal sealed class NoFeatureSwitchStore : IFeatureSwitchStore
{
    public Task<bool?> GetGlobalAsync(string key, CancellationToken cancellationToken) => Task.FromResult<bool?>(null);
    public Task SetGlobalAsync(string key, bool enabled, Guid actorId, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<bool?> GetOrganizationOverrideAsync(Guid organizationId, string key, CancellationToken cancellationToken) => Task.FromResult<bool?>(null);
    public Task<IReadOnlyList<OrganizationFeatureOverrideRecord>> ListOrganizationOverridesAsync(string key, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OrganizationFeatureOverrideRecord>>([]);
    public Task<bool> SetOrganizationOverrideAsync(Guid organizationId, string key, bool? enabled, Guid actorId, CancellationToken cancellationToken) => Task.FromResult(false);
}

internal sealed class NoCompanyDirectory : ICompanyDirectory
{
    public Task<CompanyAdminContext?> GetCompanyAdminContextAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<CompanyAdminContext?>(null);
    public Task<CompanyMembership?> OrganizationOfAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<CompanyMembership?>(null);
    public Task<bool> ShareOrganizationAsync(Guid viewerId, Guid authorId, CancellationToken cancellationToken) => Task.FromResult(false);
    public Task<bool> IsMemberAsync(Guid organizationId, Guid userId, CancellationToken cancellationToken) => Task.FromResult(false);
}

/// <summary>Testing environment, no <c>Launch:Public</c> set: the Testing default is "launched".</summary>
public sealed class GuestTestingApiFactory() : GuestApiFactory(ApiEnvironments.Testing, null);

/// <summary>Testing environment whose index has classified products, so recipes carry diets (soup: see <see cref="GuestCatalogue.SoupDiets"/>).</summary>
public sealed class DietedTestingApiFactory() : GuestApiFactory(ApiEnvironments.Testing, null)
{
    protected override bool ClassifyDiets => true;
}

/// <summary>Testing environment with <c>Launch:Public=false</c>.</summary>
public sealed class PrelaunchTestingApiFactory() : GuestApiFactory(ApiEnvironments.Testing, "false");

/// <summary>Testing environment with <c>Launch:Public=true</c> stated explicitly.</summary>
public sealed class LaunchedTestingApiFactory() : GuestApiFactory(ApiEnvironments.Testing, "true");

/// <summary>Production environment, no <c>Launch:Public</c> set: the default is "not launched".</summary>
public sealed class ProductionDefaultApiFactory() : GuestApiFactory(ApiEnvironments.Production, null);

/// <summary>Production environment with <c>Launch:Public=true</c> (launch day).</summary>
public sealed class ProductionLaunchedApiFactory() : GuestApiFactory(ApiEnvironments.Production, "true");

/// <summary>
/// A tiny catalogue with fixed ids: four products and four recipes (two listed catalogue/user recipes, a catalogue
/// recipe whose English translation is still a draft, and a Pending one).
/// </summary>
public static class GuestCatalogue
{
    public static readonly Guid Tomato = Guid.Parse("10000000-0000-0000-0000-000000000001");
    public static readonly Guid Basil = Guid.Parse("10000000-0000-0000-0000-000000000002");
    public static readonly Guid Garlic = Guid.Parse("10000000-0000-0000-0000-000000000003");
    public static readonly Guid Cheese = Guid.Parse("10000000-0000-0000-0000-000000000004");
    public static readonly Guid Egg = Guid.Parse("10000000-0000-0000-0000-000000000005");
    public static readonly Guid Salt = Guid.Parse("10000000-0000-0000-0000-000000000006");

    public static readonly Guid SoupId = Guid.Parse("20000000-0000-0000-0000-000000000001");
    public static readonly Guid UserPastaId = Guid.Parse("20000000-0000-0000-0000-000000000002");
    public static readonly Guid DraftId = Guid.Parse("20000000-0000-0000-0000-000000000003");
    public static readonly Guid PendingId = Guid.Parse("20000000-0000-0000-0000-000000000004");

    public const string SoupSlug = "tomato-soup";
    public const string UserPastaSlug = "web-pasta";
    public const string DraftSlug = "english-draft";
    public const string PendingSlug = "pending-recipe";

    private static readonly Dictionary<Guid, (string Bg, string En, string Fi, ProductCategory Category, bool Staple, string[] BgSynonyms)> ProductNames = new()
    {
        [Tomato] = ("домат", "tomato", "tomaatti", ProductCategory.Vegetables, false, ["помидор"]),
        [Basil] = ("босилек", "basil", "basilika", ProductCategory.Vegetables, false, []),
        [Garlic] = ("чесън", "garlic", "valkosipuli", ProductCategory.Vegetables, false, []),
        [Cheese] = ("сирене", "cheese", "juusto", ProductCategory.DairyAndEggs, false, []),
        [Egg] = ("яйце", "egg", "kananmuna", ProductCategory.DairyAndEggs, false, []),
        [Salt] = ("сол", "salt", "suola", ProductCategory.Pantry, true, []),
    };

    private static CatalogueProductRow Product(Guid id, (string Bg, string En, string Fi, ProductCategory Category, bool Staple, string[] BgSynonyms) p) =>
        new(
            id,
            p.Category,
            p.Staple,
            ProductStatus.Active,
            [
                new(Language.Bg, p.Bg, p.BgSynonyms, TranslationStatus.Source),
                new(Language.En, p.En, [], TranslationStatus.Reviewed),
                new(Language.Fi, p.Fi, [], TranslationStatus.Reviewed),
            ]);

    private static IReadOnlyList<CatalogueRecipeTextRow> Titles(string bg, string en, string fi, TranslationStatus enStatus = TranslationStatus.Reviewed) =>
    [
        new(Language.Bg, bg, TranslationStatus.Source),
        new(Language.En, en, enStatus),
        new(Language.Fi, fi, TranslationStatus.Reviewed),
    ];

    /// <summary>
    /// The diets of the soup when products are classified (Egg is the only trait; the soup is flagged Mediterranean),
    /// in <c>DietCodes.All</c> order. Vegan is out because of the egg.
    /// </summary>
    public static readonly string[] SoupDiets = ["vegetarian", "glutenFree", "lactoseFree", "keto", "mediterranean", "pescatarian"];

    /// <param name="classifyDiets">Mark every product diet-classified (Egg has the Egg trait) and the soup Mediterranean.</param>
    public static CatalogueSnapshot Snapshot(bool classifyDiets = false) => new(
        [
            new CatalogueRecipeRow(
                SoupId, SoupSlug, Origin.Catalogue, Visibility.Public, Course.Main, "italian", 30, Difficulty.Easy, 4, null,
                [new(Tomato, false), new(Egg, false), new(Salt, false), new(Basil, true)],
                Titles("Доматена супа", "Tomato soup", "Tomaattikeitto")) { IsMediterranean = classifyDiets ? true : null, ContentSource = ContentSource.Kaggle },
            new CatalogueRecipeRow(
                UserPastaId, UserPastaSlug, Origin.User, Visibility.Public, Course.Main, "italian", 40, Difficulty.Easy, 2, null,
                [new(Tomato, false), new(Cheese, false)],
                [new(Language.Bg, "Паста от мрежата", TranslationStatus.Source), new(Language.En, "Pasta from the web", TranslationStatus.Machine)]) { ContentSource = ContentSource.User },
            new CatalogueRecipeRow(
                DraftId, DraftSlug, Origin.Catalogue, Visibility.Public, Course.Main, "greek", 50, Difficulty.Easy, 4, null,
                [new(Garlic, false), new(Cheese, false)],
                Titles("Чернова", "Draft", "Luonnos", TranslationStatus.Draft)) { ContentSource = ContentSource.Kaggle },
            new CatalogueRecipeRow(
                PendingId, PendingSlug, Origin.Catalogue, Visibility.Pending, Course.Main, "greek", 50, Difficulty.Easy, 4, null,
                [new(Garlic, false)],
                Titles("Чакащо", "Pending", "Odottaa")) { ContentSource = ContentSource.Kaggle },
        ],
        [.. ProductNames.Select(p => classifyDiets
            ? Product(p.Key, p.Value) with { IsDietClassified = true, DietTraits = p.Key == Egg ? ProductDietTraits.Egg : ProductDietTraits.None }
            : Product(p.Key, p.Value))]);

    /// <summary>Stands in for the database reader; returns <see cref="Snapshot"/>.</summary>
    public sealed class Reader : ICatalogueReader
    {
        public Task<CatalogueSnapshot> ReadAllAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot());

        public Task<CatalogueSnapshot> ReadRecipesAsync(IReadOnlyCollection<Guid> recipeIds, CancellationToken cancellationToken) =>
            Task.FromResult(Snapshot());
    }

    /// <summary>Stands in for the database reader of the recipe page.</summary>
    public sealed class DetailReader : IRecipeDetailReader
    {
        public Task<RecipeDetailRecord?> GetBySlugAsync(string slug, Language language, CancellationToken cancellationToken)
        {
            var row = Snapshot().Recipes.FirstOrDefault(r => r.Slug == slug);
            if (row is null)
            {
                return Task.FromResult<RecipeDetailRecord?>(null);
            }

            var statuses = row.Translations.ToDictionary(t => t.Lang, t => t.Status);
            var text = row.Translations.FirstOrDefault(t => t.Lang == language) is { } translation
                ? new RecipeDetailText(
                    language,
                    translation.Title,
                    null,
                    [.. Ingredients(row, language)],
                    [new RecipeDetailStep(1, "Cook it."), new RecipeDetailStep(2, "Serve it.")])
                : null;

            return Task.FromResult<RecipeDetailRecord?>(new RecipeDetailRecord(
                row.Id, row.Slug, row.Origin, row.Visibility, row.Course, row.Cuisine, row.Minutes, 10, 20, row.Difficulty,
                row.BaseServings, row.ImageKey, null, statuses, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), text)
            {
                ContentSource = row.ContentSource,
            });
        }

        private static IEnumerable<RecipeDetailIngredient> Ingredients(CatalogueRecipeRow row, Language language)
        {
            var position = 1;
            foreach (var ingredient in row.Ingredients)
            {
                var names = ProductNames[ingredient.ProductId];
                var name = language switch { Language.En => names.En, Language.Fi => names.Fi, _ => names.Bg };
                var quantity = ingredient.ProductId switch
                {
                    _ when ingredient.ProductId == Tomato => Quantity.Of(400, Unit.Gram),
                    _ when ingredient.ProductId == Egg => Quantity.Of(2, Unit.Piece),
                    _ when ingredient.ProductId == Salt => Quantity.ToTaste,
                    _ when ingredient.ProductId == Basil => Quantity.Range(2, 3, Unit.Tablespoon),
                    _ => Quantity.Unspecified,
                };
                yield return new RecipeDetailIngredient(
                    position++, ingredient.ProductId, name, names.Category, names.Staple, quantity, ingredient.IsOptional, null);
            }
        }
    }
}

/// <summary>
/// Testing environment whose index also holds recipes for the SEO feeds: a gotvach.bg recipe, a Private one, several
/// Kaggle ones across cuisines and courses, and a User recipe shown in English only. Slugs are in <see cref="SeoCatalogue"/>.
/// </summary>
public sealed class SeoTestingApiFactory() : GuestApiFactory(ApiEnvironments.Testing, null)
{
    protected override CatalogueSnapshot BuildSnapshot() => SeoCatalogue.Snapshot();
}

/// <summary>The SEO catalogue: <see cref="GuestCatalogue"/> plus extra rows, all with the same product ids.</summary>
public static class SeoCatalogue
{
    public const string GotvachSlug = "gotvach-soup";
    public const string PrivateSlug = "private-soup";
    public const string ItalianMainSlug = "italian-main";
    public const string ItalianDessertSlug = "italian-dessert";
    public const string GreekMainSlug = "greek-main";
    public const string EnOnlySlug = "english-only-pie";

    private static IReadOnlyList<CatalogueRecipeTextRow> Titles(string key) =>
    [
        new(Language.Bg, key + " bg", TranslationStatus.Source),
        new(Language.En, key + " en", TranslationStatus.Reviewed),
        new(Language.Fi, key + " fi", TranslationStatus.Reviewed),
    ];

    private static CatalogueRecipeRow Row(
        int n, string slug, Visibility visibility, Course course, string cuisine, ContentSource source,
        Origin origin = Origin.Catalogue, IReadOnlyList<CatalogueRecipeTextRow>? texts = null) =>
        new(
            Guid.Parse($"30000000-0000-0000-0000-{n:D12}"), slug, origin, visibility, course, cuisine, 30, Difficulty.Easy, 4, null,
            [new(GuestCatalogue.Tomato, false)],
            texts ?? Titles(slug))
        {
            ContentSource = source,
            UpdatedAt = new DateTime(2026, 3, n, 0, 0, 0, DateTimeKind.Utc),
        };

    public static CatalogueSnapshot Snapshot()
    {
        var baseSnapshot = GuestCatalogue.Snapshot();
        CatalogueRecipeRow[] extra =
        [
            Row(1, GotvachSlug, Visibility.Public, Course.Main, "italian", ContentSource.Gotvach),
            Row(2, PrivateSlug, Visibility.Private, Course.Main, "italian", ContentSource.Kaggle),
            Row(3, ItalianMainSlug, Visibility.Public, Course.Main, "italian", ContentSource.Kaggle),
            Row(4, ItalianDessertSlug, Visibility.Public, Course.Dessert, "italian", ContentSource.Kaggle),
            Row(5, GreekMainSlug, Visibility.Public, Course.Main, "greek", ContentSource.Kaggle),
            Row(6, EnOnlySlug, Visibility.Public, Course.Dessert, "greek", ContentSource.User, Origin.User,
                [new(Language.En, "Pie", TranslationStatus.Machine)]),
        ];
        return new CatalogueSnapshot([.. baseSnapshot.Recipes, .. extra], baseSnapshot.Products);
    }
}
