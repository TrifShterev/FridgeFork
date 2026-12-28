using FluentValidation;
using FridgeFork.Application.Abstractions.Auditing;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Abstractions.Retailers;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Application.Suggestions.Local;
using FridgeFork.Domain.Catalogue;
using FridgeFork.Domain.Common;

namespace FridgeFork.Application.Admin.Retailers;

// ---------------------------------------------------------------- Contracts

/// <summary>One language of <see cref="UpdateCatalogueHintsRequest"/>.</summary>
/// <param name="Name">A new product name in this language (1–100 characters of one-line plain text, trimmed), or null to leave it.</param>
/// <param name="ShopSearchTerm">A new shop search term (1–80 characters of one-line plain text, trimmed), or null to leave it.</param>
/// <param name="RemoveShopSearchTerm">Clear the term (not together with <c>shopSearchTerm</c>).</param>
public sealed record LanguageCatalogueHintsRequest(string? Name, string? ShopSearchTerm, bool RemoveShopSearchTerm)
{
    /// <summary>The longest name (<c>ProductTranslations.Name</c>).</summary>
    public const int MaxNameLength = 100;
}

/// <summary>Rules for <see cref="LanguageCatalogueHintsRequest"/>.</summary>
public sealed class LanguageCatalogueHintsRequestValidator : AbstractValidator<LanguageCatalogueHintsRequest>
{
    public LanguageCatalogueHintsRequestValidator()
    {
        RuleFor(r => r.Name).Cascade(CascadeMode.Stop)
            .Must(n => !string.IsNullOrWhiteSpace(n)).WithMessage("'name' must not be empty.")
            .Must(n => n!.Trim().Length <= LanguageCatalogueHintsRequest.MaxNameLength)
            .WithMessage($"'name' must be at most {LanguageCatalogueHintsRequest.MaxNameLength} characters.")
            .PlainTextLine()
            .When(r => r.Name is not null);
        RuleFor(r => r.ShopSearchTerm).Cascade(CascadeMode.Stop)
            .Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("'shopSearchTerm' must not be empty.")
            .Must(t => t!.Trim().Length <= ReviewShopHintsRequestValidator.MaxTermLength)
            .WithMessage($"'shopSearchTerm' must be at most {ReviewShopHintsRequestValidator.MaxTermLength} characters.")
            .PlainTextLine()
            .When(r => r.ShopSearchTerm is not null);
        RuleFor(r => r.RemoveShopSearchTerm).Equal(false)
            .WithMessage("Give either 'shopSearchTerm' or 'removeShopSearchTerm', not both.")
            .When(r => r.ShopSearchTerm is not null);
    }
}

/// <summary>
/// An admin's combined edit of one product from the shop-hint card (<c>PUT /api/v1/admin/products/{id}/catalogue-hints</c>):
/// per language the name and/or the shop search term, plus the typical pack, applied together. Null leaves a part
/// unchanged. At least one part must ask for something.
/// </summary>
/// <param name="Bg">Bulgarian name and/or term, or null to leave Bulgarian alone.</param>
/// <param name="En">English name and/or term, or null.</param>
/// <param name="Fi">Finnish name and/or term, or null.</param>
/// <param name="TypicalPack">A new typical pack: a single amount above 0 in a real unit, or null to leave it.</param>
/// <param name="RemoveTypicalPack">Clear the pack (not together with <c>typicalPack</c>).</param>
/// <param name="Approve">
/// Mark every given term (and, for a given language without a term, its existing term) and the new or existing pack
/// <c>reviewed</c>; without it new terms and packs are stored as <c>draft</c>. Names are always <c>reviewed</c>.
/// </param>
public sealed record UpdateCatalogueHintsRequest(
    LanguageCatalogueHintsRequest? Bg,
    LanguageCatalogueHintsRequest? En,
    LanguageCatalogueHintsRequest? Fi,
    QuantityDto? TypicalPack,
    bool RemoveTypicalPack,
    bool Approve)
{
    /// <summary>The given languages, in language order, with trimmed values.</summary>
    internal IReadOnlyList<LanguageHintsUpdate> ToLanguages()
    {
        var result = new List<LanguageHintsUpdate>(3);
        void Add(Language lang, LanguageCatalogueHintsRequest? entry)
        {
            if (entry is not null)
            {
                result.Add(new LanguageHintsUpdate(lang, entry.Name?.Trim(), entry.ShopSearchTerm?.Trim(), entry.RemoveShopSearchTerm));
            }
        }

        Add(Language.Bg, Bg);
        Add(Language.En, En);
        Add(Language.Fi, Fi);
        return result;
    }
}

/// <summary>Rules for <see cref="UpdateCatalogueHintsRequest"/>.</summary>
public sealed class UpdateCatalogueHintsRequestValidator : AbstractValidator<UpdateCatalogueHintsRequest>
{
    public UpdateCatalogueHintsRequestValidator()
    {
        var language = new LanguageCatalogueHintsRequestValidator();
        RuleFor(r => r.Bg!).SetValidator(language).OverridePropertyName("bg").When(r => r.Bg is not null);
        RuleFor(r => r.En!).SetValidator(language).OverridePropertyName("en").When(r => r.En is not null);
        RuleFor(r => r.Fi!).SetValidator(language).OverridePropertyName("fi").When(r => r.Fi is not null);
        RuleFor(r => r.RemoveTypicalPack).Equal(false)
            .WithMessage("Give either 'typicalPack' or 'removeTypicalPack', not both.")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r.TypicalPack!.Unit).IsInEnum()
            .Must(unit => unit is not (Unit.Unspecified or Unit.ToTaste))
            .WithMessage("'typicalPack.unit' must be a real unit (not unspecified or to taste).")
            .OverridePropertyName("typicalPack.unit")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r.TypicalPack!.Amount).NotNull().GreaterThan(0m).LessThanOrEqualTo(QuantityDtoValidator.MaxAmount)
            .OverridePropertyName("typicalPack.amount")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r.TypicalPack!.AmountMax).Null().WithMessage("'typicalPack' must be a single amount, not a range.")
            .OverridePropertyName("typicalPack.amountMax")
            .When(r => r.TypicalPack is not null);
        RuleFor(r => r)
            .Must(r => r.Approve || r.TypicalPack is not null || r.RemoveTypicalPack
                || new[] { r.Bg, r.En, r.Fi }.Any(e => e is not null && (e.Name is not null || e.ShopSearchTerm is not null || e.RemoveShopSearchTerm)))
            .WithMessage("Nothing to do: give a name, a term, a pack, a removal or 'approve'.")
            .OverridePropertyName("approve");
    }
}

/// <summary>A combined edit: the route's product, the response language and the body.</summary>
/// <param name="ProductId">The product (route).</param>
/// <param name="Lang">The language of <c>name</c> and <c>shopSearchTerm</c> in the response.</param>
/// <param name="Body">The edit.</param>
public sealed record UpdateCatalogueHintsCommand(Guid ProductId, Language Lang, UpdateCatalogueHintsRequest Body);

/// <summary>Rules for <see cref="UpdateCatalogueHintsCommand"/> (the body is validated on its own).</summary>
public sealed class UpdateCatalogueHintsCommandValidator : AbstractValidator<UpdateCatalogueHintsCommand>
{
    public UpdateCatalogueHintsCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.Lang).IsInEnum();
        RuleFor(c => c.Body).NotNull();
    }
}

// ---------------------------------------------------------------- Handler

/// <summary>
/// Use case: correct a product's names and set its shop search terms (every language) and typical pack in one go
/// (Admin and above), in one unit of work. An edited translated name becomes <c>Reviewed</c>, the source name stays
/// <c>Source</c>, a missing language gets a row. Terms and pack follow the shop-hint review rules. The in-memory
/// catalogue is patched right away (product search, the shop-hint queue, recipe ingredient names). 404 unknown product;
/// 409 <c>product-translation-missing</c> when a term is set for a language that has no name and none is given.
/// Audited: <c>products.names-updated</c> when names were given, <c>products.shop-hints-reviewed</c> when terms, the pack
/// or approve were. A changed pack marks the nutrition of the product's recipes stale (the reviewed pack is a calculation
/// input for packets, cans, jars and bottles).
/// </summary>
public sealed class UpdateCatalogueHintsHandler(
    IShopHintStore store,
    CatalogueIndex index,
    IAuditLogWriter audit,
    ICurrentUser caller,
    TimeProvider timeProvider,
    NutritionStaleMarker? nutrition = null)
{
    public async Task<ShopHintDto> HandleAsync(UpdateCatalogueHintsCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var body = command.Body;
        var languages = body.ToLanguages();
        var pack = body.TypicalPack is { Amount: { } amount } dto ? new Quantity(amount, null, dto.Unit) : null;
        var result = await store.UpdateCatalogueHintsAsync(
            new CatalogueHintsUpdate(
                command.ProductId,
                command.Lang,
                languages,
                pack,
                body.RemoveTypicalPack,
                body.Approve,
                timeProvider.GetUtcNow().UtcDateTime),
            cancellationToken);

        switch (result.Outcome)
        {
            case CatalogueHintsUpdateOutcome.Done when result.Hints is not null:
                break;
            case CatalogueHintsUpdateOutcome.TranslationMissing:
                throw new StateConflictException(
                    RetailerProblemCodes.ProductTranslationMissing,
                    $"The product has no {(result.MissingLanguage ?? command.Lang).ToCode()} name to hold the search term; give one in the same request.");
            default:
                throw new EntityNotFoundException("Product", command.ProductId.ToString());
        }

        if (nutrition is not null && ShopHintPacks.MayHaveChanged(pack, body.RemoveTypicalPack, body.Approve, result.Hints.TypicalPack))
        {
            await nutrition.MarkByProductsAsync([command.ProductId]);
        }

        if (result.NameChanges.Count > 0)
        {
            index.ApplyProductNames(command.ProductId, result.NamesAfter);
            var names = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var change in result.NameChanges)
            {
                names[change.Lang.ToCode()] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["old"] = change.OldName,
                    ["new"] = change.NewName,
                    ["oldStatus"] = change.OldStatus?.ToString(),
                    ["newStatus"] = change.NewStatus.ToString(),
                };
            }

            await audit.WriteAsync(
                new AuditEntry(
                    actor.ActorId,
                    AuditActions.ProductNamesUpdated,
                    "Product",
                    command.ProductId.ToString(),
                    actor.Ip,
                    System.Text.Json.JsonSerializer.Serialize(names)),
                cancellationToken);
        }

        var touchesHints = body.Approve || pack is not null || body.RemoveTypicalPack
            || languages.Any(l => l.ShopSearchTerm is not null || l.RemoveShopSearchTerm);
        if (touchesHints)
        {
            var details = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var entry in languages.Where(l => l.ShopSearchTerm is not null || l.RemoveShopSearchTerm || body.Approve))
            {
                var after = result.Hints.Terms.FirstOrDefault(t => t.Lang == entry.Lang);
                details[entry.Lang.ToCode()] = new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["shopSearchTerm"] = entry.ShopSearchTerm,
                    ["removeShopSearchTerm"] = entry.RemoveShopSearchTerm,
                    ["shopSearchTermStatus"] = after?.Status.ToString(),
                };
            }

            details["typicalPackAmount"] = pack?.Amount;
            details["typicalPackUnit"] = pack?.Unit.ToString();
            details["removeTypicalPack"] = body.RemoveTypicalPack;
            details["approve"] = body.Approve;
            details["typicalPackStatus"] = result.Hints.TypicalPackStatus?.ToString();
            await audit.WriteAsync(
                new AuditEntry(
                    actor.ActorId,
                    AuditActions.ProductShopHintsReviewed,
                    "Product",
                    command.ProductId.ToString(),
                    actor.Ip,
                    System.Text.Json.JsonSerializer.Serialize(details)),
                cancellationToken);
        }

        string? NameOf(Language lang) =>
            result.NamesAfter.FirstOrDefault(n => n.Lang == lang && !string.IsNullOrWhiteSpace(n.Name))?.Name;
        return ShopHintDto.From(result.Hints, index.Current, command.Lang) with
        {
            Names = new ProductNamesDto(NameOf(Language.Bg), NameOf(Language.En), NameOf(Language.Fi)),
        };
    }
}
