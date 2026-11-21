using FluentValidation;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Admin;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Admin;

/// <summary>
/// The admin screens follow the recipe's SOURCE language, not "bg": which language is the source, which translation
/// an admin may edit, which visibility and statuses an edit stores. Pure: fake store and editor, no database.
/// </summary>
public sealed class AdminRecipeSourceLanguageTests
{
    private static readonly Guid RecipeId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    // ---------------------------------------------------------------- fakes

    private sealed class AdminCaller : ICurrentUser
    {
        public bool IsAuthenticated => true;

        public Guid? UserId { get; } = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

        public Guid? SessionId => null;

        public bool IsInRole(string role) => role is Roles.Admin or Roles.Pro or Roles.User;

        public bool HasMultiFactor => true;

        public bool HasOpsKey => false;

        public string? IpAddress => null;
    }

    private sealed class FakeStore(AdminRecipeRecord record) : IAdminRecipeStore
    {
        public List<TranslationEdit> Saved { get; } = [];

        public Task<AdminRecipeRecord?> GetAsync(Guid recipeId, CancellationToken cancellationToken) =>
            Task.FromResult<AdminRecipeRecord?>(recipeId == record.Id ? record : null);

        public Task<byte[]> SaveTranslationAsync(TranslationEdit edit, CancellationToken cancellationToken)
        {
            Saved.Add(edit);
            return Task.FromResult<byte[]>([9]);
        }

        public Task UpdateClassificationAsync(ClassificationEdit edit, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeEditor : IAdminRecipeEditor
    {
        public List<AdminRecipeUpdate> Updates { get; } = [];

        public Task<IReadOnlySet<Guid>> FindExistingProductsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<Guid>>(productIds.ToHashSet());

        public Task<Guid> CreateAsync(AdminRecipeCreate command, CancellationToken cancellationToken) => Task.FromResult(Guid.NewGuid());

        public Task UpdateAsync(AdminRecipeUpdate command, CancellationToken cancellationToken)
        {
            Updates.Add(command);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RestoreAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<string?> SetPhotoAsync(AdminRecipePhotoSet command, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

        public Task<string> ClearPhotoAsync(AdminRecipeStateChange command, CancellationToken cancellationToken) => Task.FromResult("recipes/x.webp");
    }

    // ---------------------------------------------------------------- builders

    private static AdminRecipeTranslation Row(Language lang, TranslationStatus status) =>
        new(lang, $"Title {lang}", null, status, null, null, null, [(byte)(10 + (int)lang)]);

    private static AdminRecipeRecord Record(
        Origin origin,
        Visibility visibility,
        params AdminRecipeTranslation[] translations) =>
        new(RecipeId, "a-recipe", null, null, ClassificationStatus.Unclassified, null, null, 30, 2, translations, [], [])
        {
            Origin = origin,
            Visibility = visibility,
            RowVersion = [1, 2, 3, 4, 5, 6, 7, 8],
        };

    /// <summary>A catalogue recipe: bg is the source.</summary>
    private static AdminRecipeRecord Catalogue() =>
        Record(Origin.Catalogue, Visibility.Public, Row(Language.Bg, TranslationStatus.Source), Row(Language.En, TranslationStatus.Draft), Row(Language.Fi, TranslationStatus.Draft));

    /// <summary>A user recipe written in <paramref name="source"/>; the other two languages are machine translations.</summary>
    private static AdminRecipeRecord UserRecipe(Language source, Visibility visibility = Visibility.Pending) =>
        Record(
            Origin.User,
            visibility,
            [.. new[] { Language.Bg, Language.En, Language.Fi }.Select(l => Row(l, l == source ? TranslationStatus.Source : TranslationStatus.Machine))]);

    private static SaveTranslationCommand SaveCommand(AdminRecipeRecord record, Language lang) =>
        new(
            RecipeId,
            lang,
            RowVersionTag.Format(record.Translations.Single(t => t.Lang == lang).RowVersion),
            new SaveTranslationRequest("A title", null, null, null, null, false));

    private static SaveTranslationHandler SaveHandler(FakeStore store) =>
        new(store, new CatalogueIndexUpdater(null!, NullLogger<CatalogueIndexUpdater>.Instance), new AdminCaller());

    private static string[] Properties(ValidationException exception) => [.. exception.Errors.Select(e => e.PropertyName)];

    // ---------------------------------------------------------------- AdminRecipeResponse.SourceLanguageOf

    [Theory]
    [InlineData(Language.Bg)]
    [InlineData(Language.En)]
    [InlineData(Language.Fi)]
    public void SourceLanguageOf_IsTheLanguageWithStatusSource(Language source) =>
        AdminRecipeResponse.SourceLanguageOf(UserRecipe(source)).ShouldBe(source);

    [Fact]
    public void SourceLanguageOf_Catalogue_IsBulgarian() =>
        AdminRecipeResponse.SourceLanguageOf(Catalogue()).ShouldBe(Language.Bg);

    [Fact]
    public void SourceLanguageOf_NoSourceRow_FallsBackToBulgarian() =>
        AdminRecipeResponse.SourceLanguageOf(Record(Origin.Web, Visibility.Public, Row(Language.En, TranslationStatus.Machine), Row(Language.Fi, TranslationStatus.Machine)))
            .ShouldBe(Language.Bg);

    [Fact]
    public void Response_CarriesTheSourceLanguage() =>
        AdminRecipeResponse.From(UserRecipe(Language.Fi)).SourceLang.ShouldBe(Language.Fi);

    // ---------------------------------------------------------------- SaveTranslationCommand: the source rule lives in the handler

    [Fact]
    public void SaveValidator_AcceptsEveryLanguage_RejectsAnUndefinedOne()
    {
        var record = Catalogue();
        var validator = new SaveTranslationCommandValidator();

        foreach (var lang in Enum.GetValues<Language>())
        {
            validator.Validate(SaveCommand(record, Language.En) with { Lang = lang }).IsValid.ShouldBeTrue($"{lang} is a language");
        }

        validator.Validate(SaveCommand(record, Language.En) with { Lang = (Language)99 }).Errors.Select(e => e.PropertyName).ShouldContain("Lang");
    }

    [Fact]
    public async Task Save_BulgarianOfACatalogueRecipe_IsRefusedByTheHandler()
    {
        var record = Catalogue();
        var store = new FakeStore(record);

        var failure = await Should.ThrowAsync<ValidationException>(() => SaveHandler(store).HandleAsync(SaveCommand(record, Language.Bg), CancellationToken.None));

        Properties(failure).ShouldContain("lang");
        store.Saved.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Language.En)]
    [InlineData(Language.Fi)]
    public async Task Save_TheSourceLanguageOfAUserRecipe_IsRefusedByTheHandler(Language source)
    {
        var record = UserRecipe(source);
        var store = new FakeStore(record);

        var failure = await Should.ThrowAsync<ValidationException>(() => SaveHandler(store).HandleAsync(SaveCommand(record, source), CancellationToken.None));

        Properties(failure).ShouldContain("lang");
        store.Saved.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Language.En, Language.Bg)]
    [InlineData(Language.En, Language.Fi)]
    [InlineData(Language.Fi, Language.Bg)]
    [InlineData(Language.Fi, Language.En)]
    public async Task Save_AnotherLanguageOfAUserRecipe_ReachesTheStore(Language source, Language edited)
    {
        // Bulgarian is only a machine translation of an en/fi user recipe, so it is editable like any other.
        var record = UserRecipe(source);
        var store = new FakeStore(record);

        var saved = await SaveHandler(store).HandleAsync(SaveCommand(record, edited), CancellationToken.None);

        store.Saved.ShouldHaveSingleItem().Lang.ShouldBe(edited);
        saved.SourceLang.ShouldBe(source);
    }

    [Theory]
    [InlineData(Language.En)]
    [InlineData(Language.Fi)]
    public async Task Save_AnotherLanguageOfACatalogueRecipe_ReachesTheStore(Language edited)
    {
        var record = Catalogue();
        var store = new FakeStore(record);

        await SaveHandler(store).HandleAsync(SaveCommand(record, edited), CancellationToken.None);

        store.Saved.ShouldHaveSingleItem().Lang.ShouldBe(edited);
    }

    // ---------------------------------------------------------------- UpdateAdminRecipeCommand: visibility and statuses

    private static AdminRecipeWriteRequest WriteRequest(AdminRecipeRecord record, Visibility? visibility, Func<AdminRecipeTranslation, AdminRecipeTextRequest>? text = null) =>
        new(
            record.BaseServings,
            record.Minutes,
            null,
            null,
            null,
            null,
            null,
            visibility,
            null,
            [.. record.Translations.Select(t => text?.Invoke(t) ?? new AdminRecipeTextRequest(t.Lang, t.Title, t.Description))],
            [],
            []);

    private static async Task<AdminRecipeUpdate> Update(AdminRecipeRecord record, AdminRecipeWriteRequest body)
    {
        var editor = new FakeEditor();
        var handler = new UpdateAdminRecipeHandler(
            editor,
            new FakeStore(record),
            new CatalogueIndexUpdater(null!, NullLogger<CatalogueIndexUpdater>.Instance),
            new AdminCaller());

        await handler.HandleAsync(new UpdateAdminRecipeCommand(RecipeId, RecipeVersionTag.Format(RecipeVersion.Of(record)), body), CancellationToken.None);

        return editor.Updates.ShouldHaveSingleItem();
    }

    [Theory]
    // Published or private recipes: null or the current value keeps it, private <-> public is allowed.
    [InlineData(Visibility.Public, null, Visibility.Public)]
    [InlineData(Visibility.Public, Visibility.Public, Visibility.Public)]
    [InlineData(Visibility.Public, Visibility.Private, Visibility.Private)]
    [InlineData(Visibility.Private, Visibility.Public, Visibility.Public)]
    // Waiting for approval or rejected: null or echoing the current value keeps it.
    [InlineData(Visibility.Pending, null, Visibility.Pending)]
    [InlineData(Visibility.Pending, Visibility.Pending, Visibility.Pending)]
    [InlineData(Visibility.Rejected, null, Visibility.Rejected)]
    [InlineData(Visibility.Rejected, Visibility.Rejected, Visibility.Rejected)]
    public async Task Update_Visibility_KeptOrChanged(Visibility current, Visibility? requested, Visibility stored)
    {
        var record = UserRecipe(Language.En, current);

        var update = await Update(record, WriteRequest(record, requested));

        update.Content.Visibility.ShouldBe(stored);
    }

    [Theory]
    // Pending and rejected are never a new value.
    [InlineData(Visibility.Public, Visibility.Pending)]
    [InlineData(Visibility.Public, Visibility.Rejected)]
    [InlineData(Visibility.Private, Visibility.Pending)]
    [InlineData(Visibility.Pending, Visibility.Rejected)]
    [InlineData(Visibility.Rejected, Visibility.Pending)]
    // A pending or rejected user recipe cannot be published (or hidden) here: approve and reject move it.
    [InlineData(Visibility.Pending, Visibility.Public)]
    [InlineData(Visibility.Pending, Visibility.Private)]
    [InlineData(Visibility.Rejected, Visibility.Public)]
    [InlineData(Visibility.Rejected, Visibility.Private)]
    public async Task Update_Visibility_RefusedWith400OnVisibility(Visibility current, Visibility requested)
    {
        var record = UserRecipe(Language.En, current);
        var editor = new FakeEditor();
        var handler = new UpdateAdminRecipeHandler(
            editor,
            new FakeStore(record),
            new CatalogueIndexUpdater(null!, NullLogger<CatalogueIndexUpdater>.Instance),
            new AdminCaller());

        var failure = await Should.ThrowAsync<ValidationException>(() =>
            handler.HandleAsync(new UpdateAdminRecipeCommand(RecipeId, RecipeVersionTag.Format(RecipeVersion.Of(record)), WriteRequest(record, requested)), CancellationToken.None));

        Properties(failure).ShouldContain("visibility");
        editor.Updates.ShouldBeEmpty();
    }

    [Theory]
    // A language the recipe does not have yet: reviewed when approved, otherwise machine (user, web) or draft (catalogue).
    [InlineData(null, true, Origin.User, TranslationStatus.Reviewed, true)]
    [InlineData(null, false, Origin.User, TranslationStatus.Machine, false)]
    [InlineData(null, false, Origin.Web, TranslationStatus.Machine, false)]
    [InlineData(null, false, Origin.Catalogue, TranslationStatus.Draft, false)]
    // Machine and draft stay unless approved.
    [InlineData(TranslationStatus.Machine, false, Origin.User, TranslationStatus.Machine, false)]
    [InlineData(TranslationStatus.Machine, true, Origin.User, TranslationStatus.Reviewed, true)]
    [InlineData(TranslationStatus.Draft, false, Origin.Catalogue, TranslationStatus.Draft, false)]
    [InlineData(TranslationStatus.Draft, true, Origin.Catalogue, TranslationStatus.Reviewed, true)]
    // Reviewed stays reviewed; it is re-stamped only when its text changed (checked below with a changed title).
    [InlineData(TranslationStatus.Reviewed, false, Origin.User, TranslationStatus.Reviewed, false)]
    [InlineData(TranslationStatus.Reviewed, true, Origin.User, TranslationStatus.Reviewed, false)]
    public async Task Update_OtherLanguageStatus(TranslationStatus? before, bool approve, Origin origin, TranslationStatus expected, bool stamped)
    {
        // en is the source of the user recipe; bg is the language under test; fi stays machine.
        var rows = new List<AdminRecipeTranslation> { Row(Language.En, origin == Origin.User ? TranslationStatus.Source : TranslationStatus.Draft), Row(Language.Fi, TranslationStatus.Machine) };
        if (before is { } existing)
        {
            rows.Add(Row(Language.Bg, existing));
        }

        var record = Record(origin, Visibility.Public, [.. rows]);
        var body = WriteRequest(record, null, t => new AdminRecipeTextRequest(t.Lang, t.Title, t.Description, approve && t.Lang == Language.Bg));
        if (before is null)
        {
            body = body with { Translations = [.. body.Translations, new AdminRecipeTextRequest(Language.Bg, "Нов език", null, approve)] };
        }

        var update = await Update(record, body);

        var bg = update.Content.Translations.Single(t => t.Lang == Language.Bg);
        bg.Status.ShouldBe(expected);
        bg.StampReview.ShouldBe(stamped);
    }

    [Fact]
    public async Task Update_ReviewedText_ThatChanged_IsRestampedAndStaysReviewed()
    {
        var record = Record(Origin.User, Visibility.Public, Row(Language.En, TranslationStatus.Source), Row(Language.Bg, TranslationStatus.Reviewed), Row(Language.Fi, TranslationStatus.Machine));
        var body = WriteRequest(record, null, t => new AdminRecipeTextRequest(t.Lang, t.Lang == Language.Bg ? "Поправено заглавие" : t.Title, t.Description));

        var update = await Update(record, body);

        var bg = update.Content.Translations.Single(t => t.Lang == Language.Bg);
        bg.Status.ShouldBe(TranslationStatus.Reviewed);
        bg.StampReview.ShouldBeTrue();
    }

    [Theory]
    [InlineData(Language.En)]
    [InlineData(Language.Fi)]
    public async Task Update_TheStoredSourceLanguage_StaysSource_EvenWhenApproveIsSet(Language source)
    {
        var record = UserRecipe(source);
        var body = WriteRequest(record, null, t => new AdminRecipeTextRequest(t.Lang, t.Lang == source ? "An edited source title" : t.Title, t.Description, Approve: true));

        var update = await Update(record, body);

        var sourceRow = update.Content.Translations.Single(t => t.Lang == source);
        sourceRow.Status.ShouldBe(TranslationStatus.Source);
        sourceRow.StampReview.ShouldBeFalse();
        sourceRow.Title.ShouldBe("An edited source title");
        update.Content.Translations.Where(t => t.Lang != source).ShouldAllBe(t => t.Status == TranslationStatus.Reviewed);
    }

    [Fact]
    public async Task Update_Catalogue_BulgarianStaysSource()
    {
        var record = Catalogue();

        var update = await Update(record, WriteRequest(record, null, t => new AdminRecipeTextRequest(t.Lang, t.Title, t.Description, Approve: true)));

        update.Content.Translations.Single(t => t.Lang == Language.Bg).Status.ShouldBe(TranslationStatus.Source);
        update.Content.Translations.Where(t => t.Lang != Language.Bg).ShouldAllBe(t => t.Status == TranslationStatus.Reviewed);
    }

    [Fact]
    public async Task Update_AuditDetails_NameTheOriginAndTheSourceLanguage()
    {
        var record = UserRecipe(Language.Fi);

        var update = await Update(record, WriteRequest(record, null));

        update.AuditDetailsJson.ShouldContain("\"origin\"");
        update.AuditDetailsJson.ShouldContain("\"sourceLang\"");
    }
}
