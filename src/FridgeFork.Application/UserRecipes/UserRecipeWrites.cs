using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Admin;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.UserRecipes;
using FridgeFork.Application.Admin.Recipes;
using FridgeFork.Application.Common;
using FridgeFork.Application.Recipes;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Application.Translation;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Recipes;

namespace FridgeFork.Application.UserRecipes;

/// <summary>
/// The pieces the user-recipe use cases share: the daily limit, the product check, the translator input, the stored
/// content (source row plus machine rows) and the DTO mapping.
/// </summary>
internal static class UserRecipeWrites
{
    /// <summary>The statuses a visitor can see on a user recipe (<see cref="RecipeVisibility"/>).</summary>
    private static readonly TranslationStatus[] ShownStatuses = [TranslationStatus.Source, TranslationStatus.Reviewed, TranslationStatus.Machine];

    /// <summary>
    /// The <c>canSubmitRecipes</c> capability, checked on the server from the account (the single rule in
    /// <see cref="Users.Capabilities"/>): a confirmed e-mail is required, else 403 <c>email-not-confirmed</c>.
    /// </summary>
    public static async Task RequireCanSubmitAsync(Abstractions.Auth.IUserAccounts accounts, Guid userId, CancellationToken cancellationToken)
    {
        var account = await accounts.FindByIdAsync(userId, cancellationToken)
            ?? throw new Common.AccessDeniedException(isAuthenticated: false);
        if (!Users.Capabilities.For(account.Level, emailConfirmed: account.EmailConfirmed).CanSubmitRecipes)
        {
            throw account.EmailConfirmed
                ? new Common.AccessDeniedException(isAuthenticated: true)
                : new Common.ActionForbiddenException(Common.ForbiddenCodes.EmailNotConfirmed, "Confirm your e-mail before writing recipes.");
        }
    }

    /// <summary>429 when the user made <see cref="UserRecipesOptions.DailyLimit"/> submissions in the last 24 hours.</summary>
    public static async Task CheckDailyLimitAsync(
        IUserRecipeStore store,
        Guid userId,
        UserRecipesOptions options,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        var limit = Math.Max(0, options.DailyLimit);
        var since = time.GetUtcNow().UtcDateTime - UserRecipesOptions.Window;
        var count = await store.CountSubmissionsSinceAsync(userId, since, cancellationToken);
        if (count >= limit)
        {
            throw new SubmissionLimitException(limit);
        }
    }

    /// <summary>Every product must exist (400 on the offending lines).</summary>
    public static async Task CheckProductsAsync(IAdminRecipeEditor editor, UserRecipeWriteRequest request, CancellationToken cancellationToken)
    {
        var ids = request.Ingredients.Select(i => i.ProductId).Distinct().ToList();
        var existing = await editor.FindExistingProductsAsync(ids, cancellationToken);
        var failures = new List<ValidationFailure>();
        for (var i = 0; i < request.Ingredients.Count; i++)
        {
            if (!existing.Contains(request.Ingredients[i].ProductId))
            {
                failures.Add(new ValidationFailure($"ingredients[{i}].productId", "This product does not exist.", request.Ingredients[i].ProductId));
            }
        }

        if (failures.Count > 0)
        {
            throw new ValidationException(failures);
        }
    }

    public static TranslationLanguage ToAi(Language language) => TranslationLanguages.ParseIsoCode(language.ToCode());

    public static Language ToDomain(TranslationLanguage language) =>
        LanguageCodes.TryParse(language.ToIsoCode(), out var lang) ? lang : throw new ArgumentOutOfRangeException(nameof(language));

    /// <summary>The translator input from a request; product names (context for notes) in the request language.</summary>
    public static UserRecipeTranslationInput Input(UserRecipeWriteRequest request, CatalogueIndex index)
    {
        var products = index.Snapshot?.Products;
        return new UserRecipeTranslationInput(
            request.Title.Trim(),
            Blank(request.Description),
            [.. request.Ingredients.Select((line, i) => new UserRecipeIngredientInput(
                i + 1,
                products is not null && products.TryGetValue(line.ProductId, out var product) ? product.NameIn(request.Lang) : string.Empty,
                Blank(line.Note)))],
            [.. request.Steps.Select(s => s.Trim())]);
    }

    /// <summary>The translator input from a stored recipe's source-language text.</summary>
    public static UserRecipeTranslationInput Input(AdminRecipeRecord record, Language source)
    {
        var text = record.Translations.First(t => t.Lang == source);
        return new UserRecipeTranslationInput(
            text.Title,
            text.Description,
            [.. record.Ingredients.OrderBy(i => i.Position).Select((line, i) => new UserRecipeIngredientInput(
                i + 1,
                ProductName(line, source),
                line.Notes.GetValueOrDefault(source)))],
            [.. record.Steps.OrderBy(s => s.Order).Select(s => s.Texts.GetValueOrDefault(source) ?? string.Empty)]);
    }

    /// <summary>
    /// The content to store: the request's text as the <paramref name="source"/> row (status Source) plus one Machine row per
    /// translation (none when the translation failed: "translation missing").
    /// </summary>
    public static AdminRecipeContent Content(UserRecipeWriteRequest request, Language source, IReadOnlyList<UserRecipeTranslation> translations)
    {
        var machine = translations.Select(t => (Lang: ToDomain(t.Language), Text: t)).Where(t => t.Lang != source).ToList();
        var texts = new List<AdminRecipeTextWrite> { new(source, request.Title.Trim(), Blank(request.Description), TranslationStatus.Source, false) };
        texts.AddRange(machine.Select(m => new AdminRecipeTextWrite(m.Lang, m.Text.Title.Trim(), Blank(m.Text.Description), TranslationStatus.Machine, false)));

        var cuisine = Blank(request.Cuisine);
        return new AdminRecipeContent(
            request.BaseServings,
            request.Minutes,
            request.PrepMinutes,
            request.CookMinutes,
            request.Difficulty,
            request.Course,
            cuisine,
            request.Course is null && cuisine is null ? ClassificationStatus.Unclassified : ClassificationStatus.Confirmed,
            Visibility.Pending,
            null,
            texts,
            [.. request.Ingredients.Select((line, i) =>
            {
                var notes = new Dictionary<Language, string>();
                if (Blank(line.Note) is { } note)
                {
                    notes[source] = note;
                }

                foreach (var (lang, text) in machine)
                {
                    if (text.IngredientNotes.TryGetValue(i + 1, out var translated) && !string.IsNullOrWhiteSpace(translated))
                    {
                        notes[lang] = translated.Trim();
                    }
                }

                return new AdminIngredientWrite(
                    line.ProductId,
                    new Quantity(line.Quantity.Amount, line.Quantity.AmountMax, line.Quantity.Unit),
                    line.IsOptional,
                    notes);
            })],
            [.. request.Steps.Select((step, i) =>
            {
                var stepTexts = new Dictionary<Language, string> { [source] = step.Trim() };
                foreach (var (lang, text) in machine)
                {
                    stepTexts[lang] = text.StepTexts[i].Trim();
                }

                return new AdminStepWrite(stepTexts);
            })],
            request.FinalWeightGrams,
            ServingsSource.Source);
    }

    /// <summary>True when the translator's answer has one step text per step (anything else counts as a failed translation).</summary>
    public static bool Fits(IReadOnlyList<UserRecipeTranslation> translations, int stepCount) =>
        translations.All(t => t.StepTexts.Count == stepCount);

    /// <summary>The translator's answer as the persistence port's machine translations.</summary>
    public static List<UserRecipeMachineTranslation> Machine(IReadOnlyList<UserRecipeTranslation> translations, Language source) =>
        [.. translations
            .Where(t => ToDomain(t.Language) != source)
            .Select(t => new UserRecipeMachineTranslation(
                ToDomain(t.Language),
                t.Title.Trim(),
                Blank(t.Description),
                [.. t.StepTexts.Select(s => s.Trim())],
                t.IngredientNotes))];

    /// <summary>The language with status Source (Bulgarian when an admin edit left none).</summary>
    public static Language SourceOf(IEnumerable<(Language Lang, TranslationStatus Status)> translations)
    {
        var list = translations.ToList();
        return list.Where(t => t.Status == TranslationStatus.Source).Select(t => (Language?)t.Lang).FirstOrDefault()
            ?? list.Select(t => (Language?)t.Lang).OrderBy(l => l).FirstOrDefault()
            ?? Language.Bg;
    }

    /// <summary>True when fewer than three languages are shown.</summary>
    public static bool TranslationMissing(IEnumerable<(Language Lang, TranslationStatus Status)> translations) =>
        translations.Where(t => ShownStatuses.Contains(t.Status)).Select(t => t.Lang).Distinct().Count() < LanguageCodes.All.Count;

    public static bool IsEditable(Visibility visibility) => visibility is Visibility.Pending or Visibility.Rejected;

    /// <summary>The author's view of a visibility: 1:1 (Pending, Public, Private, Rejected).</summary>
    public static MyRecipeStatus StatusOf(Visibility visibility) => visibility switch
    {
        Visibility.Pending => MyRecipeStatus.Pending,
        Visibility.Public => MyRecipeStatus.Public,
        Visibility.Rejected => MyRecipeStatus.Rejected,
        _ => MyRecipeStatus.Private,
    };

    public static MyRecipeDto Detail(AdminRecipeRecord record, Language requestLanguage)
    {
        var statuses = record.Translations.Select(t => (t.Lang, t.Status)).ToList();
        var source = SourceOf(statuses);
        var text = record.Translations.FirstOrDefault(t => t.Lang == source);
        return new MyRecipeDto(
            record.Id,
            record.Slug,
            StatusOf(record.Visibility),
            record.ModerationNote,
            TranslationMissing(statuses),
            IsEditable(record.Visibility),
            source,
            [.. record.Translations.OrderBy(t => t.Lang).Select(t => new RecipeLanguageDto(t.Lang, t.Status))],
            text?.Title ?? record.Slug,
            text?.Description,
            record.BaseServings,
            record.FinalWeightGrams,
            record.Minutes,
            record.PrepMinutes,
            record.CookMinutes,
            record.Difficulty,
            record.Course,
            record.Cuisine,
            [.. record.Ingredients.OrderBy(i => i.Position).Select(i => new MyRecipeIngredientDto(
                i.ProductId,
                ProductName(i, requestLanguage),
                QuantityDto.From(i.Quantity),
                i.IsOptional,
                i.Notes.GetValueOrDefault(source)))],
            [.. record.Steps.OrderBy(s => s.Order).Select(s => s.Texts.GetValueOrDefault(source) ?? string.Empty)],
            Utc.From(record.CreatedAt),
            Utc.From(record.UpdatedAt),
            RecipeVersionTag.Format(RecipeVersion.Of(record)),
            record.RequestedVisibility,
            UserRecipeVisibility.CanRequestChange(record.Visibility, record.RequestedVisibility));
    }

    public static MyRecipeSummaryDto Summary(UserRecipeSummary summary, Language requestLanguage)
    {
        var statuses = summary.Languages.Select(l => (l.Lang, l.Status)).ToList();
        var source = SourceOf(statuses);
        var title = summary.Languages.FirstOrDefault(l => l.Lang == requestLanguage && ShownStatuses.Contains(l.Status))?.Title
            ?? summary.Languages.FirstOrDefault(l => l.Lang == source)?.Title
            ?? summary.Slug;
        return new MyRecipeSummaryDto(
            summary.Id,
            summary.Slug,
            title,
            StatusOf(summary.Visibility),
            summary.ModerationNote,
            TranslationMissing(statuses),
            IsEditable(summary.Visibility),
            source,
            [.. summary.Languages.OrderBy(l => l.Lang).Select(l => new RecipeLanguageDto(l.Lang, l.Status))],
            summary.Minutes,
            summary.Course,
            Utc.From(summary.CreatedAt),
            Utc.From(summary.UpdatedAt),
            RecipeVersionTag.Format(summary.Version),
            summary.RequestedVisibility,
            UserRecipeVisibility.CanRequestChange(summary.Visibility, summary.RequestedVisibility),
            summary.InKitchen);
    }

    /// <summary>
    /// Re-runs the translation of a stored user recipe (the author's or an admin's retry). Pending or Rejected only, and only
    /// while a language is missing. Unsupported language → 422; no usable answer → 503 <c>translation-failed</c>; a detected
    /// supported language other than the stored source → 409 <c>source-language-mismatch</c> (the author edits the recipe).
    /// Nothing is stored unless the translation succeeded. The caller has authorized the author or an admin.
    /// <paramref name="force"/> (admins only) skips the "a language is missing" rule: every non-source language is
    /// translated again from the current source text and its machine row overwritten (the store never touches Source or
    /// Reviewed rows).
    /// </summary>
    public static async Task RetryTranslationAsync(
        IUserRecipeStore store,
        IUserRecipeTranslator translator,
        AdminRecipeRecord record,
        CancellationToken cancellationToken,
        bool force = false)
    {
        if (!IsEditable(record.Visibility))
        {
            throw new StateConflictException(UserRecipeProblemCodes.RecipeNotEditable, "Only a recipe that is waiting for approval or rejected can be translated again.");
        }

        var statuses = record.Translations.Select(t => (t.Lang, t.Status)).ToList();
        if (!force && !TranslationMissing(statuses))
        {
            throw new StateConflictException(UserRecipeProblemCodes.TranslationNotMissing, "The recipe is already in every language.");
        }

        var source = SourceOf(statuses);
        if (record.Translations.All(t => t.Lang != source))
        {
            throw new StateConflictException(UserRecipeProblemCodes.RecipeNotEditable, "The recipe has no source text to translate.");
        }

        var result = await translator.TranslateAsync(Input(record, source), ToAi(source), cancellationToken);
        switch (result)
        {
            case UserRecipeTranslationResult.UnsupportedLanguage unsupported:
                throw UnsupportedLanguageException.For(unsupported.DetectedCode);
            case UserRecipeTranslationResult.Translated translated when ToDomain(translated.Source) != source:
                throw new StateConflictException(UserRecipeProblemCodes.SourceLanguageMismatch, "The recipe is written in another language than its stored source.");
            case UserRecipeTranslationResult.Translated translated when Fits(translated.Translations, record.Steps.Count):
                await store.ReplaceMachineTranslationsAsync(
                    new UserRecipeMachineTranslations(record.Id, Machine(translated.Translations, source)),
                    cancellationToken);
                return;
            default:
                throw new TranslationFailedException();
        }
    }

    private static string ProductName(AdminRecipeIngredient line, Language language) =>
        line.ProductNames.FirstOrDefault(n => n.Lang == language)?.Name
        ?? line.ProductNames.FirstOrDefault(n => n.Lang == Language.Bg)?.Name
        ?? line.ProductNames.FirstOrDefault()?.Name
        ?? string.Empty;

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
