using FluentValidation;
using FluentValidation.Results;
using FridgeFork.Application.Abstractions.Auth;
using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Common;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Admin.Nutrition;

// Admin → Nutrition (nutrition plan sections 6, 7.2, 9 and 13 N2). Every handler checks the Admin role itself (behind the
// endpoint's admin policy); every write is audited (nutrition.product-reviewed) in the same commit and marks the recipes
// that use the product stale. Reads are not audited. Visible while the public nutrition switch is off.

// ---------------------------------------------------------------- Reads

/// <summary>Use case: the nutrition review queue, most-used products first, with filters. Read-only.</summary>
public sealed class GetNutritionReviewQueueHandler(ICurrentUser caller, INutritionReviewStore? store = null)
{
    public async Task<NutritionReviewPageResponse> HandleAsync(NutritionReviewQueueQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var reviews = NutritionReviewSupport.Require(store);
        var status = query.Status ?? NutritionReviewStatusFilter.All;
        var method = query.Method ?? NutritionMethodFilter.Any;
        var confidence = query.Confidence ?? NutritionConfidenceFilter.Any;
        var search = string.IsNullOrWhiteSpace(query.Q) ? null : query.Q.Trim();
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? NutritionReviewQueueQuery.DefaultPageSize;
        var result = await reviews.ListAsync(
            new NutritionReviewQuery(
                status,
                method,
                confidence,
                query.Source,
                query.HasDensity,
                query.NeedsUnitWeight,
                NutritionReviewRules.CountableUnits,
                search,
                page,
                pageSize),
            cancellationToken);
        return new NutritionReviewPageResponse(
            [.. result.Items.Select(NutritionReviewSupport.Row)],
            status,
            method,
            confidence,
            query.Source,
            query.HasDensity,
            query.NeedsUnitWeight,
            search,
            page,
            pageSize,
            result.TotalCount);
    }
}

/// <summary>
/// Use case: one product for review: its row, its food in full, its unit weights, the top deterministic candidates, every
/// unit it is used with (and how that unit converts now) and example recipes. 404 unknown product. Read-only.
/// </summary>
public sealed class GetNutritionProductHandler(
    ICurrentUser caller,
    INutritionReviewStore? store = null,
    IFoodNutritionSearch? foods = null)
{
    public async Task<NutritionProductDetailResponse> HandleAsync(NutritionProductQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var reviews = NutritionReviewSupport.Require(store);
        var search = NutritionReviewSupport.Require(foods);

        var product = await reviews.GetAsync(query.ProductId, cancellationToken)
            ?? throw new EntityNotFoundException("Product", query.ProductId.ToString());
        var usage = await reviews.GetUsageAsync(query.ProductId, query.Lang, NutritionReviewSupport.MaxExampleRecipes, cancellationToken);
        var candidates = await search.CandidatesForProductAsync(query.ProductId, NutritionReviewSupport.MaxCandidates, cancellationToken);
        var input = product.ToInput();
        var currentFood = product.Profile?.FoodNutritionId;

        return new NutritionProductDetailResponse(
            NutritionReviewSupport.Row(product, usage.Units),
            product.ReviewedTypicalPack is null ? null : QuantityDto.From(product.ReviewedTypicalPack),
            product.Food is null ? null : NutritionFoodDetailDto.From(product.Food),
            [.. product.UnitWeights.Select(NutritionUnitWeightDto.From)],
            [.. candidates.Select(c => new NutritionCandidateDto(
                NutritionFoodSummaryDto.From(c.Food), c.Score, c.Tier, c.Food.FoodId == currentFood))],
            [.. usage.Units.Select(u => new NutritionUnitUsageDto(
                u.Unit, u.HasAmount, u.IsOptional, u.LineCount, NutritionReviewSupport.Conversion(u.Unit, u.HasAmount, input)))],
            [.. usage.Recipes.Select(r => new NutritionRecipeUseDto(
                r.RecipeId,
                r.Slug,
                r.Title,
                r.BaseServings,
                [.. r.Lines.Select(l => new NutritionRecipeLineDto(l.Position, QuantityDto.From(l.Quantity), l.IsOptional))]))]);
    }
}

/// <summary>Use case: search the reference foods by name across sources (the reviewer picks another food). Read-only.</summary>
public sealed class SearchNutritionFoodsHandler(ICurrentUser caller, IFoodNutritionSearch? foods = null)
{
    public async Task<NutritionFoodSearchResponse> HandleAsync(NutritionFoodSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var search = NutritionReviewSupport.Require(foods);
        var text = (query.Q ?? throw new ArgumentException("q is required.", nameof(query))).Trim();
        var includeUnusable = query.IncludeUnusable ?? false;
        var page = query.Page ?? 1;
        var pageSize = query.PageSize ?? NutritionFoodSearchQuery.DefaultPageSize;
        var result = await search.SearchAsync(
            new FoodSearchQuery(text, query.Source, query.Lang, includeUnusable, page, pageSize),
            cancellationToken);
        return new NutritionFoodSearchResponse(
            [.. result.Items.Select(h => new NutritionFoodHitDto(NutritionFoodSummaryDto.From(h.Food), h.MatchedName, h.MatchedLang))],
            text,
            query.Source,
            query.Lang,
            includeUnusable,
            page,
            pageSize,
            result.TotalCount);
    }
}

/// <summary>Use case: the reference data sources (codes for the source filter, names and credits). Read-only.</summary>
public sealed class ListNutritionSourcesHandler(ICurrentUser caller, IFoodNutritionSearch? foods = null)
{
    public async Task<NutritionSourcesResponse> HandleAsync(CancellationToken cancellationToken)
    {
        caller.RequireAdmin();
        var sources = await NutritionReviewSupport.Require(foods).ListSourcesAsync(cancellationToken);
        return new NutritionSourcesResponse(
            [.. sources.Select(s => new NutritionSourceDto(s.Code, s.Name, s.Licence, s.AttributionText, s.Url, s.ReleaseLabel, s.FoodCount))]);
    }
}

/// <summary>
/// Use case: the N2 gate progress over the most-used products: how many are confirmed, reviewed no-match or negligible,
/// and the share of their required lines that convert to grams with the stored data (<see cref="UnitToGrams"/>; a
/// negligible product's lines always count). Read-only.
/// </summary>
public sealed class GetNutritionReviewStatsHandler(ICurrentUser caller, INutritionReviewStore? store = null)
{
    /// <summary>Plan section 13, N2: at least 1,000 top products done ...</summary>
    public const int GateDoneProducts = 1000;

    /// <summary>... and at least 95 % of their lines with a usable conversion.</summary>
    public const decimal GateConvertibleShare = 0.95m;

    public async Task<NutritionReviewStatsResponse> HandleAsync(NutritionReviewStatsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        caller.RequireAdmin();
        var top = query.Top ?? NutritionReviewStatsQuery.DefaultTop;
        var snapshot = await NutritionReviewSupport.Require(store).ReadCoverageAsync(top, cancellationToken);

        int confirmed = 0, noMatch = 0, negligible = 0, done = 0, suggested = 0, noMatchSuggested = 0, unmatched = 0;
        long productLines = 0, required = 0, convertible = 0, noAmount = 0, noDensity = 0, noUnitWeight = 0, optional = 0;
        foreach (var product in snapshot.Products)
        {
            var input = product.Input;
            productLines += product.UsageCount;
            var status = input.MatchStatus;
            var reviewedAt = product.IsReviewed ? DateTime.MinValue : (DateTime?)null;
            confirmed += status == NutritionMatchStatus.Confirmed ? 1 : 0;
            noMatch += status == NutritionMatchStatus.NoMatch && product.IsReviewed ? 1 : 0;
            noMatchSuggested += status == NutritionMatchStatus.NoMatch && !product.IsReviewed ? 1 : 0;
            suggested += status == NutritionMatchStatus.Suggested ? 1 : 0;
            unmatched += status == NutritionMatchStatus.Unmatched ? 1 : 0;
            negligible += input.IsNegligible ? 1 : 0;
            done += NutritionReviewRules.IsDone(status, reviewedAt, input.IsNegligible) ? 1 : 0;

            foreach (var group in product.Lines)
            {
                if (group.IsOptional)
                {
                    optional += group.LineCount;
                    continue;
                }

                required += group.LineCount;
                var conversion = UnitToGrams.Convert(new Quantity(group.HasAmount ? 1m : null, null, group.Unit), input);
                if (conversion.Succeeded || input.IsNegligible)
                {
                    convertible += group.LineCount;
                    continue;
                }

                switch (conversion.Failure)
                {
                    case ConversionFailure.NoAmount:
                        noAmount += group.LineCount;
                        break;
                    case ConversionFailure.NoDensity:
                        noDensity += group.LineCount;
                        break;
                    case ConversionFailure.NoUnitWeight:
                        noUnitWeight += group.LineCount;
                        break;
                }
            }
        }

        var convertibleShare = required == 0 ? 0m : Math.Round((decimal)convertible / required, 4, MidpointRounding.ToZero);
        var lineShare = snapshot.TotalLines == 0 ? 0m : Math.Round((decimal)productLines / snapshot.TotalLines, 4, MidpointRounding.ToZero);
        var doneMet = done >= GateDoneProducts;
        var convertibleMet = required > 0 && (decimal)convertible / required >= GateConvertibleShare;
        return new NutritionReviewStatsResponse(
            top,
            snapshot.Products.Count,
            snapshot.ProductsWithLines,
            snapshot.TotalLines,
            (int)productLines,
            lineShare,
            confirmed,
            noMatch,
            negligible,
            done,
            suggested,
            noMatchSuggested,
            unmatched,
            (int)required,
            (int)convertible,
            convertibleShare,
            (int)noAmount,
            (int)noDensity,
            (int)noUnitWeight,
            (int)optional,
            new NutritionGateDto(GateDoneProducts, GateConvertibleShare, doneMet, convertibleMet, doneMet && convertibleMet));
    }
}

/// <summary>
/// Use case: preview a change before saving it. Runs the pure <see cref="NutritionCalculator"/> on up to 5 recipes that use
/// the product (the detail's example recipes, chosen to cover its most frequent units), once with the stored data and once
/// with the change applied to this product only, and returns both per-serving results and the product's lines. Writes
/// nothing, audits nothing. 404 unknown product; 400 <c>foodId</c> unknown food. Both runs get the
/// <see cref="CookingYieldTable"/> singleton of <c>AddPersistence()</c> (null = no estimate, as before it existed).
/// </summary>
public sealed class PreviewNutritionChangeHandler(
    ICurrentUser caller,
    INutritionInputReader inputReader,
    INutritionReviewStore? store = null,
    IFoodNutritionSearch? foods = null,
    CookingYieldTable? yields = null)
{
    public async Task<NutritionPreviewResponse> HandleAsync(PreviewNutritionCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        caller.RequireAdmin();
        var reviews = NutritionReviewSupport.Require(store);
        var body = command.Body;

        var product = await reviews.GetAsync(command.ProductId, cancellationToken)
            ?? throw new EntityNotFoundException("Product", command.ProductId.ToString());
        FoodDetailRecord? food = null;
        if (body.FoodId is { } foodId)
        {
            food = await NutritionReviewSupport.Require(foods).GetFoodAsync(foodId, cancellationToken)
                ?? throw new ValidationException([new ValidationFailure("foodId", "Unknown food.")]);
        }

        var usage = await reviews.GetUsageAsync(command.ProductId, command.Lang, NutritionReviewSupport.MaxPreviewRecipes, cancellationToken);
        var uses = usage.Recipes.Take(NutritionReviewSupport.MaxPreviewRecipes).ToList();
        if (uses.Count == 0)
        {
            return new NutritionPreviewResponse(command.ProductId, NutritionCalculator.Version, []);
        }

        var batch = await inputReader.ReadAsync([.. uses.Select(u => u.RecipeId)], cancellationToken);
        var current = batch.Products.GetValueOrDefault(command.ProductId) ?? product.ToInput();
        var proposed = Apply(current, body, food);
        var afterProducts = new Dictionary<Guid, NutritionProductInput>(batch.Products) { [command.ProductId] = proposed };
        var recipes = batch.Recipes.ToDictionary(r => r.RecipeId);

        var results = new List<NutritionPreviewRecipeDto>(uses.Count);
        foreach (var use in uses)
        {
            if (!recipes.TryGetValue(use.RecipeId, out var recipe))
            {
                continue;
            }

            var before = NutritionCalculator.Calculate(recipe, batch.Products, yields);
            var after = NutritionCalculator.Calculate(recipe, afterProducts, yields);
            var linesBefore = before.Lines.Where(l => l.ProductId == command.ProductId).ToDictionary(l => l.Position);
            var linesAfter = after.Lines.Where(l => l.ProductId == command.ProductId).ToDictionary(l => l.Position);
            results.Add(new NutritionPreviewRecipeDto(
                use.RecipeId,
                use.Slug,
                use.Title,
                recipe.BaseServings,
                Result(before),
                Result(after),
                [.. recipe.Lines
                    .Where(l => l.ProductId == command.ProductId && linesBefore.ContainsKey(l.Position) && linesAfter.ContainsKey(l.Position))
                    .OrderBy(l => l.Position)
                    .Select(l => new NutritionPreviewLineDto(
                        l.Position,
                        QuantityDto.From(l.Quantity),
                        l.IsOptional,
                        Line(linesBefore[l.Position]),
                        Line(linesAfter[l.Position])))]));
        }

        return new NutritionPreviewResponse(command.ProductId, NutritionCalculator.Version, results);
    }

    /// <summary>The product as it would be after the change (mirrors <see cref="NutritionReviewChanges"/>).</summary>
    internal static NutritionProductInput Apply(NutritionProductInput current, PreviewNutritionRequest body, FoodDetailRecord? food)
    {
        var next = current;
        if (food is not null)
        {
            var foodChanged = current.Food?.FoodId != food.Summary.FoodId;
            next = next with { Food = food.ToInput(), MatchStatus = NutritionMatchStatus.Confirmed };
            if (foodChanged)
            {
                if (next.DensitySource == DensitySource.Portion)
                {
                    next = next with { DensityGPerMl = null, DensitySource = null };
                }

                next = next with
                {
                    UnitWeights = [.. next.UnitWeights.Where(w => !(w.Source == UnitWeightSource.Portion && w.Status == UnitWeightStatus.Suggested))],
                };
            }
        }
        else if (body.NoMatch == true)
        {
            next = next with { Food = null, MatchStatus = NutritionMatchStatus.NoMatch };
        }
        else if (body.Confirm == true && next.MatchStatus == NutritionMatchStatus.Suggested && next.Food is not null)
        {
            next = next with { MatchStatus = NutritionMatchStatus.Confirmed };
        }

        if (body.IsNegligible is { } negligible)
        {
            next = next with { IsNegligible = negligible };
        }

        if (body.DensityGPerMl is { } density)
        {
            next = next with { DensityGPerMl = density, DensitySource = DensitySource.Admin };
        }

        if (body.DefaultAmountGrams is { } defaultAmount)
        {
            next = next with { DefaultAmountGrams = defaultAmount };
        }

        if (body.UnitWeights is { Count: > 0 } weights)
        {
            var units = weights.Select(w => w.Unit).ToHashSet();
            next = next with
            {
                UnitWeights =
                [
                    .. next.UnitWeights.Where(w => !units.Contains(w.Unit)),
                    .. weights.Select(w => new NutritionUnitWeightInput(w.Unit, w.GramsPerUnit, UnitWeightSource.Admin, UnitWeightStatus.Confirmed)),
                ],
            };
        }

        return next;
    }

    private static NutritionPreviewResultDto Result(NutritionResult result) => new(
        result.Status,
        result.NeedsReview,
        [.. result.Plausibility.Select(p => p.Rule)],
        result.PerServing is null ? null : NutritionValuesDto.From(result.PerServing, 1),
        result.LinesTotal,
        result.LinesCalculated);

    private static NutritionPreviewLineResultDto Line(NutritionLineResult line) => new(
        line.Outcome,
        line.Reason,
        line.Conversion?.Grams is { } grams ? Math.Round(grams, 1, MidpointRounding.AwayFromZero) : null,
        line.Conversion?.Path,
        line.Conversion?.Quality,
        line.Nutrients?.EnergyKcal is { } kcal ? Math.Round(kcal, 1, MidpointRounding.AwayFromZero) : null);
}

// ---------------------------------------------------------------- Single-product actions

/// <summary>
/// Use case: confirm the current match (a suggested food → Confirmed; a NoMatch → reviewed NoMatch). 409
/// <c>nutrition-nothing-to-confirm</c> / <c>nutrition-food-unusable</c>; 412 stale version; 404 unknown product.
/// </summary>
public sealed class ConfirmNutritionMatchHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(NutritionReviewCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.RowVersion,
            (product, now) => NutritionReviewChanges.Confirm(product, actor.ActorId, now),
            cancellationToken);
    }
}

/// <summary>
/// Use case: map the product to another food (Confirmed, method Admin). Derived data of the old food goes (a portion
/// density, suggested portion unit weights). 400 <c>foodId</c> unknown food; 409 <c>nutrition-food-unusable</c>; 412; 404.
/// </summary>
public sealed class ChangeNutritionFoodHandler(ICurrentUser caller, NutritionReviewWriter writer, IFoodNutritionSearch? foods = null)
{
    public async Task<NutritionProductStateResponse> HandleAsync(ChangeNutritionFoodCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var food = await NutritionReviewSupport.Require(foods).GetFoodAsync(command.Body.FoodId, cancellationToken)
            ?? throw new ValidationException([new ValidationFailure("foodId", "Unknown food.")]);
        return await writer.ApplyAsync(
            actor, command.ProductId, command.Body.RowVersion,
            (product, now) => NutritionReviewChanges.ChangeFood(product, food, actor.ActorId, now),
            cancellationToken);
    }
}

/// <summary>Use case: mark "no matching reference food" (NoMatch, method Admin, reviewed). 412; 404.</summary>
public sealed class MarkNutritionNoMatchHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(NutritionReviewCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.RowVersion,
            (product, now) => NutritionReviewChanges.NoMatch(product, actor.ActorId, now),
            cancellationToken);
    }
}

/// <summary>Use case: mark or unmark the product as negligible. 412; 404.</summary>
public sealed class SetNutritionNegligibleHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(SetNutritionNegligibleCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.Body.RowVersion,
            (product, _) => NutritionReviewChanges.Negligible(product, command.Body.IsNegligible),
            cancellationToken);
    }
}

/// <summary>Use case: set, confirm (same value) or remove the product's density (source Admin). 412; 404.</summary>
public sealed class SetNutritionDensityHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(SetNutritionDensityCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.Body.RowVersion,
            (product, _) => NutritionReviewChanges.Density(product, command.Body.DensityGPerMl),
            cancellationToken);
    }
}

/// <summary>
/// Use case: set, confirm (same value) or remove the product's default amount per recipe line without an amount (a
/// product without a profile gets one). 412; 404.
/// </summary>
public sealed class SetNutritionDefaultAmountHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(SetNutritionDefaultAmountCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.Body.RowVersion,
            (product, _) => NutritionReviewChanges.DefaultAmount(product, command.Body.DefaultAmountGrams),
            cancellationToken);
    }
}

/// <summary>
/// Use case: set or clear the product's yield group for the estimated final weight (final-weight plan section 2.6). A value
/// is stored as Source Admin, Confidence High; null clears the label. Audited (<c>nutrition.yield-group-updated</c>, also
/// when nothing changed). When it changed, only the recipes using the product that have an effective dish type are marked
/// stale (only their input hash covers yield groups). No rowVersion check; the answer carries the new one. 404 unknown
/// product; 409 <c>nutrition-no-profile</c>.
/// </summary>
public sealed class SetNutritionYieldGroupHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(SetNutritionYieldGroupCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        var yieldGroup = command.Body.YieldGroup;
        if (yieldGroup is { } value && !Enum.IsDefined(value))
        {
            throw new ArgumentException("Unknown yield group.", nameof(command));
        }

        return writer.SetYieldGroupAsync(actor, command.ProductId, yieldGroup, cancellationToken);
    }
}

/// <summary>Use case: add, edit or confirm the product's weight for one unit. 404 unknown product, or no weight to confirm; 412.</summary>
public sealed class SaveNutritionUnitWeightHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(SaveNutritionUnitWeightCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.Body.RowVersion,
            (product, _) => NutritionReviewChanges.SaveUnitWeight(product, command.Unit, command.Body.GramsPerUnit),
            cancellationToken);
    }
}

/// <summary>Use case: delete the product's weight for one unit. 404 unknown product or unit weight; 412.</summary>
public sealed class DeleteNutritionUnitWeightHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(DeleteNutritionUnitWeightCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.RowVersion,
            (product, _) => NutritionReviewChanges.DeleteUnitWeight(product, command.Unit),
            cancellationToken);
    }
}

/// <summary>Use case: reset the match to Unmatched (density, default amount, negligible and unit weights kept). 412; 404.</summary>
public sealed class ResetNutritionMatchHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public Task<NutritionProductStateResponse> HandleAsync(NutritionReviewCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        var actor = caller.RequireAdmin();
        return writer.ApplyAsync(
            actor, command.ProductId, command.RowVersion,
            (product, _) => NutritionReviewChanges.Reset(product),
            cancellationToken);
    }
}

// ---------------------------------------------------------------- Bulk confirm

/// <summary>
/// Use case: confirm a selection of machine suggestions at once (at most 100). For each item, in request order: a suggested,
/// usable food becomes Confirmed and an unreviewed NoMatch becomes a reviewed NoMatch, exactly like the single confirmation,
/// each in its own commit with its own audit row (<c>"bulk": true</c>). Anything else is skipped with a reason (never an
/// error): not suggested, already reviewed, unusable food, or a stale version (conflict). Unknown products go to
/// <c>notFound</c>. The recipes of every confirmed product are marked stale once, at the end.
/// </summary>
public sealed class ConfirmNutritionMatchesBulkHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    public async Task<ConfirmNutritionBulkResponse> HandleAsync(ConfirmNutritionBulkRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireAdmin();
        var items = request.Items ?? throw new ArgumentException("Items are required.", nameof(request));
        if (items.Count is 0 or > ConfirmNutritionBulkRequest.MaxItems
            || items.Any(i => i is null || i.ProductId == Guid.Empty)
            || ConfirmNutritionBulkRequestValidator.DuplicateIds(items).Count > 0)
        {
            // The validator ran at the endpoint; this guards direct callers before anything is written.
            throw new ArgumentException("Invalid bulk nutrition confirmation.", nameof(request));
        }

        var reviews = writer.Store;
        var confirmed = new List<NutritionBulkConfirmedDto>();
        var notFound = new List<Guid>();
        var skipped = new List<NutritionBulkSkippedDto>();
        foreach (var item in items)
        {
            var expected = NutritionRowVersion.DecodeOrNull(item.RowVersion);
            var outcome = await writer.ConfirmForBulkAsync(reviews, actor, item.ProductId, expected, null, cancellationToken);
            if (outcome.Confirmed is { } done)
            {
                confirmed.Add(done);
            }
            else if (outcome.Skipped is { } reason)
            {
                skipped.Add(new NutritionBulkSkippedDto(item.ProductId, reason));
            }
            else
            {
                notFound.Add(item.ProductId);
            }
        }

        var stale = await writer.MarkStaleAsync([.. confirmed.Select(c => c.ProductId)], cancellationToken);
        return new ConfirmNutritionBulkResponse(confirmed, notFound, skipped, stale);
    }
}

// ---------------------------------------------------------------- Confirm all (by filter)

/// <summary>
/// Use case: confirm every product that matches the queue filters and the scope, across all pages, most-used first.
/// Scope <c>suggested</c>: suggested foods only; <c>all</c>: also unreviewed no-matches (an AI "none"). The scope is
/// intersected with the status filter (status <c>confirmed</c> + scope <c>suggested</c> selects nothing). Products whose
/// suggested food is unusable are counted (<c>unusableFood</c>) and never selected, so repeated calls terminate. Each call
/// re-reads the selection with the current versions (no client versions), then confirms up to <c>limit</c> products
/// exactly like the bulk confirmation: one commit and one audit row each (<c>bulk: true</c>, <c>scope</c>). A dry run
/// only counts. Recipes of every confirmed product are marked stale once, at the end (also when the request is aborted).
/// </summary>
public sealed class ConfirmNutritionMatchesAllHandler(ICurrentUser caller, NutritionReviewWriter writer)
{
    /// <summary>The queue page used to read the selection (the port's largest page).</summary>
    private const int ScanPageSize = NutritionReviewQueueQuery.MaxPageSize;

    /// <summary>A guard against a runaway scan (10,000 pages of 100 = a million products).</summary>
    private const int MaxScanPages = 10_000;

    public async Task<ConfirmNutritionAllResponse> HandleAsync(ConfirmNutritionAllRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = caller.RequireAdmin();
        var limit = request.Limit ?? ConfirmNutritionAllRequest.DefaultLimit;
        if (request.Scope is not { } scope || !Enum.IsDefined(scope) || limit is < 1 or > ConfirmNutritionAllRequest.MaxLimit)
        {
            // The validator ran at the endpoint; this guards direct callers before anything is written.
            throw new ArgumentException("Invalid nutrition confirm-all request.", nameof(request));
        }

        var reviews = writer.Store;
        var selection = await SelectAsync(reviews, request, scope, cancellationToken);
        var matched = selection.Candidates.Count;
        var lowConfidence = selection.Candidates.Count(c => c.IsLowConfidence);
        if (request.DryRun == true || matched == 0)
        {
            return new ConfirmNutritionAllResponse(
                scope, request.DryRun == true, matched, lowConfidence, selection.UnusableFood, 0,
                NutritionBulkSkipCountsDto.None, 0, 0, matched);
        }

        var auditDetails = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["scope"] = scope == NutritionConfirmAllScope.All ? "all-filter" : "suggested-filter",
        };
        var confirmedIds = new List<Guid>();
        int notSuggested = 0, alreadyReviewed = 0, foodUnusable = 0, conflict = 0, notFound = 0;
        int? stale;
        try
        {
            foreach (var candidate in selection.Candidates.Take(limit))
            {
                var outcome = await writer.ConfirmForBulkAsync(
                    reviews, actor, candidate.ProductId, candidate.RowVersion, auditDetails, cancellationToken);
                if (outcome.Confirmed is not null)
                {
                    confirmedIds.Add(candidate.ProductId);
                    continue;
                }

                switch (outcome.Skipped)
                {
                    case NutritionBulkSkipReason.NotSuggested: notSuggested++; break;
                    case NutritionBulkSkipReason.AlreadyReviewed: alreadyReviewed++; break;
                    case NutritionBulkSkipReason.FoodUnusable: foodUnusable++; break;
                    case NutritionBulkSkipReason.Conflict: conflict++; break;
                    default: notFound++; break;
                }
            }
        }
        finally
        {
            // Every confirmation already committed: its recipes must be recalculated even when the client went away.
            stale = await writer.MarkStaleAsync(confirmedIds, CancellationToken.None);
        }

        // Confirmed and skipped products left the selection (their state changed); a conflict may still match and is
        // retried by the next call.
        var processed = confirmedIds.Count + notSuggested + alreadyReviewed + foodUnusable + notFound;
        return new ConfirmNutritionAllResponse(
            scope,
            false,
            matched,
            lowConfidence,
            selection.UnusableFood,
            confirmedIds.Count,
            new NutritionBulkSkipCountsDto(notSuggested, alreadyReviewed, foodUnusable, conflict),
            notFound,
            stale,
            Math.Max(0, matched - processed));
    }

    /// <summary>
    /// Reads every queue row matching the filters and the scope (most-used first), page by page. Only the match statuses
    /// the scope can confirm are read (suggested, and no-match for scope <c>all</c>); the status filter is applied on top.
    /// </summary>
    private static async Task<Selection> SelectAsync(
        INutritionReviewStore reviews,
        ConfirmNutritionAllRequest request,
        NutritionConfirmAllScope scope,
        CancellationToken cancellationToken)
    {
        var status = request.Status ?? NutritionReviewStatusFilter.All;
        var method = request.Method ?? NutritionMethodFilter.Any;
        var confidence = request.Confidence ?? NutritionConfidenceFilter.Any;
        var source = string.IsNullOrWhiteSpace(request.Source) ? null : request.Source.Trim();
        var search = string.IsNullOrWhiteSpace(request.Q) ? null : request.Q.Trim();

        NutritionReviewStatusFilter[] targets = scope == NutritionConfirmAllScope.All
            ? [NutritionReviewStatusFilter.Suggested, NutritionReviewStatusFilter.NoMatch]
            : [NutritionReviewStatusFilter.Suggested];

        var candidates = new List<Candidate>();
        var seen = new HashSet<Guid>();
        var unusable = 0;
        foreach (var target in targets.Where(t => StatusFilterAllows(status, t)))
        {
            for (var page = 1; page <= MaxScanPages; page++)
            {
                var result = await reviews.ListAsync(
                    new NutritionReviewQuery(
                        target, method, confidence, source, request.HasDensity, request.NeedsUnitWeight,
                        NutritionReviewRules.CountableUnits, search, page, ScanPageSize),
                    cancellationToken);
                foreach (var item in result.Items)
                {
                    if (item.Profile is not { } profile || !seen.Add(item.ProductId) || !StatusFilterMatches(status, profile))
                    {
                        continue;
                    }

                    if (scope == NutritionConfirmAllScope.Suggested && profile.MatchStatus != NutritionMatchStatus.Suggested)
                    {
                        continue;
                    }

                    switch (NutritionReviewChanges.BulkSkipReason(profile, item.Food))
                    {
                        case null:
                            candidates.Add(new Candidate(
                                item.ProductId,
                                item.UsageCount,
                                profile.RowVersion,
                                NutritionReviewSupport.Confidence(profile.AiConfidence) == NutritionAiConfidence.Low));
                            break;
                        case NutritionBulkSkipReason.FoodUnusable:
                            unusable++;
                            break;
                        default:
                            break;
                    }
                }

                if (result.Items.Count < ScanPageSize || page * ScanPageSize >= result.TotalCount)
                {
                    break;
                }
            }
        }

        // Most-used first, like the queue (a stable sort keeps the store's order between equal counts).
        return new Selection([.. candidates.OrderByDescending(c => c.UsageCount)], unusable);
    }

    /// <summary>Whether rows of <paramref name="target"/> can pass the status filter at all (else the read is skipped).</summary>
    private static bool StatusFilterAllows(NutritionReviewStatusFilter status, NutritionReviewStatusFilter target) => status switch
    {
        NutritionReviewStatusFilter.All or NutritionReviewStatusFilter.Pending or NutritionReviewStatusFilter.Done => true,
        NutritionReviewStatusFilter.Suggested or NutritionReviewStatusFilter.NoMatch => status == target,
        _ => false,
    };

    /// <summary>The status filter on one row (the store's predicate; done/pending depend on the negligible flag too).</summary>
    private static bool StatusFilterMatches(NutritionReviewStatusFilter status, NutritionProfileRecord profile) => status switch
    {
        NutritionReviewStatusFilter.All => true,
        NutritionReviewStatusFilter.Suggested => profile.MatchStatus == NutritionMatchStatus.Suggested,
        NutritionReviewStatusFilter.NoMatch => profile.MatchStatus == NutritionMatchStatus.NoMatch,
        NutritionReviewStatusFilter.Pending => !NutritionReviewSupport.IsDone(profile),
        NutritionReviewStatusFilter.Done => NutritionReviewSupport.IsDone(profile),
        _ => false,
    };

    private sealed record Candidate(Guid ProductId, int UsageCount, byte[] RowVersion, bool IsLowConfidence);

    private sealed record Selection(IReadOnlyList<Candidate> Candidates, int UnusableFood);
}
