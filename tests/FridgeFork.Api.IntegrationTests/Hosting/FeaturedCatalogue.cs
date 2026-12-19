using FridgeFork.Application.Abstractions.Catalogue;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FridgeFork.Api.IntegrationTests.Hosting;

/// <summary>
/// A catalogue for <c>GET /api/v1/recipes/featured</c>: listed recipes with and without a photo, in several language
/// states, plus recipes that must never be featured. Products come from <see cref="GuestCatalogue"/>. No database.
/// </summary>
/// <remarks>
/// Expected pools (the photo recipes that are listed and shown in the language):
/// en: <see cref="SoupSlug"/> only. fi and bg: <see cref="SoupSlug"/>, <see cref="WebPastaSlug"/> and <see cref="WebDraftSlug"/>.
/// </remarks>
public static class FeaturedCatalogue
{
    /// <summary>A well-formed recipe photo key (<c>recipes/{32 lower-case hex}.webp</c>).</summary>
    public const string Photo = "recipes/3f2a9c1e0b7d4e6f8a1b2c3d4e5f6a7b.webp";

    public static readonly Guid Soup = Guid.Parse("30000000-0000-0000-0000-000000000001");
    public static readonly Guid WebPasta = Guid.Parse("30000000-0000-0000-0000-000000000002");
    public static readonly Guid WebDraft = Guid.Parse("30000000-0000-0000-0000-000000000003");
    public static readonly Guid NoPhoto = Guid.Parse("30000000-0000-0000-0000-000000000004");
    public static readonly Guid MalformedPhoto = Guid.Parse("30000000-0000-0000-0000-000000000005");
    public static readonly Guid PrivatePhoto = Guid.Parse("30000000-0000-0000-0000-000000000006");
    public static readonly Guid PendingPhoto = Guid.Parse("30000000-0000-0000-0000-000000000007");
    public static readonly Guid CatalogueDraft = Guid.Parse("30000000-0000-0000-0000-000000000008");
    public static readonly Guid OptionalOnly = Guid.Parse("30000000-0000-0000-0000-000000000009");

    public const string SoupSlug = "featured-soup";
    public const string WebPastaSlug = "featured-web-pasta";
    public const string WebDraftSlug = "featured-web-draft-en";
    public const string NoPhotoSlug = "featured-no-photo";
    public const string MalformedPhotoSlug = "featured-malformed-photo";
    public const string PrivatePhotoSlug = "featured-private";
    public const string PendingPhotoSlug = "featured-pending";
    public const string CatalogueDraftSlug = "featured-catalogue-draft";
    public const string OptionalOnlySlug = "featured-optional-only";

    /// <summary>Every slug that may appear in some language's pool.</summary>
    public static readonly string[] FeaturableSlugs = [SoupSlug, WebPastaSlug, WebDraftSlug];

    public static CatalogueSnapshot Snapshot() => new(
        [
            // Listed in every language: a catalogue recipe with reviewed EN and FI.
            Row(Soup, SoupSlug, Origin.Catalogue, Visibility.Public, Photo, [(Tomato, false)],
                [new(Language.Bg, "Доматена супа", TranslationStatus.Source), new(Language.En, "Tomato soup", TranslationStatus.Reviewed), new(Language.Fi, "Tomaattikeitto", TranslationStatus.Reviewed)]),

            // User recipe with machine translation: no English title, a machine Finnish title. Shown in bg and fi, not in en.
            Row(WebPasta, WebPastaSlug, Origin.User, Visibility.Public, Photo, [(Tomato, false)],
                [new(Language.Bg, "Паста от мрежата", TranslationStatus.Source), new(Language.Fi, "Pasta webista", TranslationStatus.Machine)]),

            // User recipe with machine translation: a draft English title is never shown; the machine Finnish one is.
            Row(WebDraft, WebDraftSlug, Origin.User, Visibility.Public, Photo, [(Cheese, false)],
                [new(Language.Bg, "Гръцка рецепта", TranslationStatus.Source), new(Language.En, "Greek draft", TranslationStatus.Draft), new(Language.Fi, "Kreikkalainen", TranslationStatus.Machine)]),

            // Never featured: no photo, a malformed photo key, a private/pending recipe, a catalogue recipe whose EN is
            // still a draft, and a recipe with only optional ingredients.
            Row(NoPhoto, NoPhotoSlug, Origin.Catalogue, Visibility.Public, null, [(Garlic, false)], Reviewed("Без снимка", "No photo", "Ei kuvaa")),
            Row(MalformedPhoto, MalformedPhotoSlug, Origin.Catalogue, Visibility.Public, "recipes/NOT-A-KEY.jpg", [(Garlic, false)], Reviewed("Грешна", "Malformed", "Virheellinen")),
            Row(PrivatePhoto, PrivatePhotoSlug, Origin.Catalogue, Visibility.Private, Photo, [(Garlic, false)], Reviewed("Частна", "Private", "Yksityinen")),
            Row(PendingPhoto, PendingPhotoSlug, Origin.Catalogue, Visibility.Pending, Photo, [(Garlic, false)], Reviewed("Чакаща", "Pending", "Odottaa")),
            Row(CatalogueDraft, CatalogueDraftSlug, Origin.Catalogue, Visibility.Public, Photo, [(Garlic, false)],
                [new(Language.Bg, "Чернова", TranslationStatus.Source), new(Language.En, "Draft", TranslationStatus.Draft), new(Language.Fi, "Luonnos", TranslationStatus.Reviewed)]),
            Row(OptionalOnly, OptionalOnlySlug, Origin.Catalogue, Visibility.Public, Photo, [(Basil, true)], Reviewed("Незадължителна", "Optional", "Valinnainen")),
        ],
        GuestCatalogue.Snapshot().Products);

    private static IReadOnlyList<CatalogueRecipeTextRow> Reviewed(string bg, string en, string fi) =>
    [
        new(Language.Bg, bg, TranslationStatus.Source),
        new(Language.En, en, TranslationStatus.Reviewed),
        new(Language.Fi, fi, TranslationStatus.Reviewed),
    ];

    private static CatalogueRecipeRow Row(
        Guid id,
        string slug,
        Origin origin,
        Visibility visibility,
        string? imageKey,
        (Guid ProductId, bool IsOptional)[] ingredients,
        IReadOnlyList<CatalogueRecipeTextRow> translations) => new(
            id, slug, origin, visibility, Course.Main, "italian", 30, Difficulty.Easy, 4, imageKey,
            [.. ingredients.Select(i => new CatalogueIngredientRow(i.ProductId, i.IsOptional))],
            translations);

    private static Guid Tomato => GuestCatalogue.Tomato;

    private static Guid Cheese => GuestCatalogue.Cheese;

    private static Guid Garlic => GuestCatalogue.Garlic;

    private static Guid Basil => GuestCatalogue.Basil;
}

/// <summary>
/// The Testing API (launched) on <see cref="FeaturedCatalogue"/> instead of the guest catalogue. The base class replaces the
/// index that <see cref="GuestApiFactory"/> loads, so the featured pool is the only one in play.
/// </summary>
public abstract class FeaturedApiFactory(string? launchPublic) : GuestApiFactory(ApiEnvironments.Testing, launchPublic)
{
    /// <summary>The catalogue the index is loaded with.</summary>
    protected virtual CatalogueSnapshot Catalogue => FeaturedCatalogue.Snapshot();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<CatalogueIndex>();
            services.AddSingleton(_ =>
            {
                var index = new CatalogueIndex(TimeProvider.System);
                index.Load(Catalogue);
                return index;
            });
        });
    }
}

/// <summary>Launched (the Testing default) on <see cref="FeaturedCatalogue"/>.</summary>
public sealed class FeaturedTestingApiFactory() : FeaturedApiFactory(null);

/// <summary>Not launched (<c>Launch:Public=false</c>) on <see cref="FeaturedCatalogue"/>.</summary>
public sealed class FeaturedPrelaunchApiFactory() : FeaturedApiFactory("false");

/// <summary>Launched, with a loaded index that has no listed recipe at all: the featured pool is empty.</summary>
public sealed class FeaturedEmptyApiFactory() : FeaturedApiFactory(null)
{
    protected override CatalogueSnapshot Catalogue => new([], []);
}

/// <summary>Launched, with the catalogue index never loaded (no <c>ICatalogueReader</c>, so start-up never fills it): 503.</summary>
public sealed class UnloadedCatalogueApiFactory() : ApiFactory(ApiEnvironments.Testing)
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<CatalogueIndex>();
            services.AddSingleton(new CatalogueIndex(TimeProvider.System));
            services.RemoveAll<ICatalogueReader>();
            // The featured handler resolves NutritionAccess (feature switch store and company directory = database) before it checks the index.
            services.RemoveAll<FridgeFork.Application.Abstractions.Features.IFeatureSwitchStore>();
            services.AddScoped<FridgeFork.Application.Abstractions.Features.IFeatureSwitchStore, NoFeatureSwitchStore>();
            services.RemoveAll<FridgeFork.Application.Abstractions.Companies.ICompanyDirectory>();
            services.AddScoped<FridgeFork.Application.Abstractions.Companies.ICompanyDirectory, NoCompanyDirectory>();
        });
    }
}
