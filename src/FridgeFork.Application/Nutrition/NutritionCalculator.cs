using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;

namespace FridgeFork.Application.Nutrition;

/// <summary>
/// The deterministic, versioned nutrition calculation of one recipe (nutrition plan sections 5.2 to 5.5). Pure: no I/O,
/// no AI, no clock. Every rule of the plan's section 5 lives here; bump <see cref="Version"/> whenever a rule, a factor
/// or a default changes (here or in <see cref="UnitToGrams"/>), so the worker recalculates every stored row.
/// <para><b>Per line</b> (the recipe's own, unscaled amounts):</para>
/// <list type="bullet">
/// <item>Optional lines are never counted (<see cref="NutritionLineOutcome.Optional"/>).</item>
/// <item>A line is <see cref="NutritionLineOutcome.Calculated"/> when it converts to grams (<see cref="UnitToGrams"/>) and
/// its product maps to a usable food: the profile is Suggested or Confirmed and has a food that is not retired, not
/// energy-flagged, has an energy value, and is not a dish unless the mapping is Confirmed. Its values are
/// grams ÷ 100 × the food's value per 100 g.</item>
/// <item>A line <b>without an amount</b> ("to taste", unspecified, a null amount) converts through the product's
/// <b>default amount per line</b> (<see cref="NutritionProductInput.DefaultAmountGrams"/>, the whole line's grams at base
/// servings) when it has one: <see cref="ConversionPath.DefaultAmount"/>, quality <see cref="ConversionQuality.Assumed"/>.
/// A real amount always wins, and the default applies <b>before</b> the negligible rule: a negligible product with a
/// default amount and a usable mapping is calculated. A line with an amount whose conversion fails is not helped by it.</item>
/// <item>Otherwise a <b>negligible</b> product (<c>IsNegligible</c>) counts as 0 and costs nothing
/// (<see cref="NutritionLineOutcome.Negligible"/>), whatever the reason: no amount (and no default amount), no mapping or
/// no conversion.</item>
/// <item>Otherwise the line is <see cref="NutritionLineOutcome.Excluded"/>. The reason is <c>NoAmount</c> when there is no
/// amount and no default amount, else the mapping problem, else the conversion problem.</item>
/// <item><b>Whole products</b>: a product with <see cref="NutritionProductInput.PortionGramsPerServing"/> (a whole fish)
/// counted in pieces or without an amount weighs base servings × that (<see cref="ConversionPath.PortionPerServing"/>,
/// <see cref="ConversionQuality.Assumed"/>; see <see cref="UnitToGrams.Convert"/>).</item>
/// <item><b>Frying fat</b> (<see cref="IsFryingFat"/>: a usable food with at least <see cref="FatFoodGPer100G"/> g fat
/// per 100 g, and a note that mentions frying or a volume of at least <see cref="FryingOilMinMl"/> ml) counts at most base
/// servings × <see cref="FryingOilMlPerServing"/> ml × density (the profile's, else
/// <see cref="FryingOilDensityGPerMl"/>): the smaller of that and the line's own grams; a frying line without an amount
/// gets exactly that and is calculated. When the per-serving amount is used the conversion is
/// <see cref="ConversionPath.FryingOilPerServing"/>, <see cref="ConversionQuality.Assumed"/>; otherwise the line keeps its
/// own conversion.</item>
/// </list>
/// <para><b>Totals:</b> sums over calculated lines. A nutrient is null for the recipe when a calculated line with more than
/// 10 % of the recipe's energy has that nutrient null; a null on a smaller line is ignored, and that caps the status at
/// Medium.</para>
/// <para><b>Status</b> (required lines only):</para>
/// <list type="bullet">
/// <item><see cref="NutritionStatus.Unavailable"/>: base servings below 1, no calculated line, a total that does not fit
/// the stored precision, or more excluded lines than Low allows.</item>
/// <item><see cref="NutritionStatus.High"/>: nothing excluded; every calculated and negligible line's mapping is Confirmed;
/// every conversion is <see cref="ConversionQuality.Exact"/>, <see cref="ConversionQuality.Source"/> or
/// <see cref="ConversionQuality.Admin"/> (so an <see cref="ConversionQuality.Assumed"/> default amount is never High); no
/// null nutrient was ignored.</item>
/// <item><see cref="NutritionStatus.Medium"/>: nothing excluded, but not High.</item>
/// <item><see cref="NutritionStatus.Low"/>: 1 or 2 excluded lines that are at most 25 % of the required lines.</item>
/// </list>
/// <para><b>Plausibility</b> (any status but Unavailable) sets <see cref="NutritionResult.NeedsReview"/>; see
/// <see cref="PlausibilityRule"/>. The dominant-line rule applies only above
/// <see cref="DominantLineExemptKcalPerServing"/> kcal per serving: vinaigrettes, vegetables roasted in oil, jam and
/// lemonade are normal food. An Admin's acceptance is not known here (<see cref="RecipeReviewPolicy"/>).</para>
/// <para><b>Per 100 g</b> (final-weight plan section 2): an entered <c>FinalWeightGrams</c> above 0 always wins
/// (<see cref="Per100GSource.Entered"/>, no estimate is made). Otherwise the <b>estimated final weight</b> is used when
/// there is one (<see cref="Per100GSource.Estimated"/>, <see cref="NutritionResult.EstimatedFinalWeightGrams"/>).
/// "Counted" lines below are the <see cref="NutritionLineOutcome.Calculated"/> ones, at the grams this calculation gives
/// them (frying fat at its per-serving grams). When there is no estimate, <see cref="NutritionResult.EstimateSkipReason"/>
/// says why (the first check that applies; an entered weight is <see cref="EstimateSkipReason.EnteredWeight"/>).</para>
/// <list type="bullet">
/// <item><b>No estimate</b> when: no <see cref="CookingYieldTable"/> or no <see cref="NutritionRecipeInput.DishType"/>
/// (so without them the result is exactly as before); the status is not High or Medium; the dish type is
/// <see cref="DishType.Soup"/>, <see cref="DishType.Stew"/> or <see cref="DishType.Sauce"/>; a counted line's product has
/// no <see cref="NutritionProductInput.YieldGroup"/>; the dish type is <see cref="DishType.NoCook"/> and a counted line's
/// group is a dry starch (<see cref="CookingYieldTable.IsDryStarch"/>, <see cref="YieldGroup.Meal"/> included: it is
/// boiled or soaked first, so ×1.00 is wrong; negligible lines do not count); the dish type uses the ingredient method,
/// a counted line is <see cref="YieldGroup.Meal"/> and any line (counted, negligible or optional, with or without an
/// amount) is <see cref="YieldGroup.CookingLiquid"/> (a porridge: the meal absorbs the water the method leaves out); a
/// (group, method) has no factor after the Cooked/Any fallbacks; the estimate is 0 or less; estimate ÷ raw weight is
/// outside <see cref="MinEstimatedYieldRatio"/> to <see cref="MaxEstimatedYieldRatio"/>; or the estimate gives
/// <see cref="MaxKcalPer100GEstimated"/> kcal per 100 g or more.</item>
/// <item><b>Ingredient method</b> (dish types 1 to 7, the cooking method with the same number): Σ counted grams × the
/// factor of the line's group and that method (<see cref="YieldGroup.Meal"/> takes <see cref="YieldGroup.NoChange"/>'s
/// 1.00). <see cref="YieldGroup.CookingLiquid"/> lines are left out of the estimate and the raw weight (Bognár measures
/// without the cooking water); uncounted (negligible) lines add nothing.</item>
/// <item><b>Dish method</b> (dish types 20 to 38): (Σ counted grams, liquids included, + the grams of negligible
/// <see cref="YieldGroup.CookingLiquid"/> lines such as water) × the dish factor. In a dough or a no-cook dish the liquids
/// are ingredients, so a <see cref="YieldGroup.CookingLiquid"/> line (counted or negligible) without its own amount, or
/// whose grams did not convert, means no estimate.</item>
/// <item>The raw weight for the ratio check is the same set of lines without factors.</item>
/// </list>
/// </summary>
public static class NutritionCalculator
{
    /// <summary>
    /// The calculation version. Bump on every change of a rule, a factor or a default.
    /// <list type="bullet">
    /// <item>1: the first rules (nutrition plan section 5).</item>
    /// <item>2: a line without an amount uses the product's default amount per line
    /// (<see cref="NutritionProductInput.DefaultAmountGrams"/>, <see cref="ConversionQuality.Assumed"/>) before the
    /// negligible rule.</item>
    /// <item>3: frying fat counts per serving (<see cref="FryingOilMlPerServing"/> ml,
    /// <see cref="ConversionPath.FryingOilPerServing"/>), and a product bought whole counts per serving in pieces or
    /// without an amount (<see cref="NutritionProductInput.PortionGramsPerServing"/>,
    /// <see cref="ConversionPath.PortionPerServing"/>); both <see cref="ConversionQuality.Assumed"/>.</item>
    /// <item>4: the estimated final weight (final-weight plan, phases E1 to E3): a recipe with a dish type and yield
    /// groups gets an estimated cooked weight and per-100 g values from it. Bumped in phase E4 (decision F9) so every
    /// recipe is recalculated once; the E4 review fixes (the <see cref="YieldGroup.Meal"/> group, the porridge rule
    /// <see cref="EstimateSkipReason.MealCookedInLiquid"/>, the ≥ <see cref="MaxKcalPer100GEstimated"/> limit) ship in the
    /// same version.</item>
    /// <item>5: a dominant line is not flagged at <see cref="DominantLineExemptKcalPerServing"/> kcal per serving or less
    /// (recipe review plan section 3.1). Only the plausibility flags change, never a nutrition value.</item>
    /// </list>
    /// </summary>
    public const int Version = 5;

    /// <summary>Frying fat counted per serving, ml (the product owner's 20–30 ml a portion, midpoint).</summary>
    public const decimal FryingOilMlPerServing = 25m;

    /// <summary>A fat line of at least this volume is frying fat even when its note does not say so, ml.</summary>
    public const decimal FryingOilMinMl = 400m;

    /// <summary>Density of frying fat when the product's profile has none, g/ml (vegetable oil).</summary>
    public const decimal FryingOilDensityGPerMl = 0.92m;

    /// <summary>Plausibility: lowest believable energy per serving, kcal.</summary>
    public const decimal MinKcalPerServing = 15m;

    /// <summary>Plausibility: highest believable energy per serving, kcal.</summary>
    public const decimal MaxKcalPerServing = 2500m;

    /// <summary>Plausibility: highest believable energy per 100 g of summed ingredient mass, kcal.</summary>
    public const decimal MaxKcalPer100GIngredients = 900m;

    /// <summary>Plausibility: largest believable share of the energy from one line that is not the main one.</summary>
    public const decimal MaxDominantShare = 0.80m;

    /// <summary>
    /// Plausibility: the dominant-line rule does not apply to a recipe with this much energy per serving or less (the limit
    /// itself is exempt; the unrounded value is compared), kcal.
    /// </summary>
    public const decimal DominantLineExemptKcalPerServing = 500m;

    /// <summary>A food with at least this much fat per 100 g counts as a fat (oil, butter, lard) for the dominant-line rule.</summary>
    public const decimal FatFoodGPer100G = 80m;

    /// <summary>A calculated line above this share of the energy makes a nutrient it lacks null for the whole recipe.</summary>
    public const decimal NullNutrientEnergyShare = 0.10m;

    /// <summary>Low allows at most this many excluded required lines ...</summary>
    public const int MaxExcludedLinesForLow = 2;

    /// <summary>... and at most this share of the required lines.</summary>
    public const decimal MaxExcludedShareForLow = 0.25m;

    /// <summary>The largest total that fits <c>decimal(9,3)</c> with margin.</summary>
    public const decimal MaxStoredValue = 999_999m;

    /// <summary>
    /// Estimated final weight: the lowest believable estimate ÷ raw weight; below it the estimate is dropped. The lowest
    /// single factor in the table is 0.54 (deep-fried potatoes), so a lower ratio points to a data error.
    /// </summary>
    public const decimal MinEstimatedYieldRatio = 0.4m;

    /// <summary>
    /// Estimated final weight: the highest believable estimate ÷ raw weight. Rice and pasta dishes legitimately go above 2
    /// (rice ×2.94, oats ×4.10 on their own), so this is wider than the original plan's 1.3.
    /// </summary>
    public const decimal MaxEstimatedYieldRatio = 3.0m;

    /// <summary>
    /// Estimated final weight: an estimate giving this many kcal per 100 g or more is dropped (900 is essentially pure
    /// fat, so no real dish reaches it).
    /// </summary>
    public const decimal MaxKcalPer100GEstimated = 900m;

    /// <summary>
    /// Calculates <paramref name="recipe"/>. <paramref name="products"/> holds the products of its lines; a missing
    /// product counts as one without a profile. <paramref name="yields"/> enables the estimated final weight (see the
    /// class summary); without it, or without a dish type, the result is the same as before the estimate existed.
    /// </summary>
    public static NutritionResult Calculate(
        NutritionRecipeInput recipe,
        IReadOnlyDictionary<Guid, NutritionProductInput> products,
        CookingYieldTable? yields = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(products);

        var hash = NutritionInputHash.Compute(recipe, products, yields);
        var work = new List<LineWork>();
        var optional = new List<NutritionExcludedLine>();
        var excluded = new List<NutritionExcludedLine>();

        foreach (var line in recipe.Lines.OrderBy(l => l.Position))
        {
            var product = products.GetValueOrDefault(line.ProductId) ?? NutritionProductInput.Unprofiled(line.ProductId);
            if (line.IsOptional)
            {
                optional.Add(new NutritionExcludedLine(line.Position, line.ProductId, NutritionExclusionReason.Optional));
                work.Add(new LineWork(line, product, NutritionLineOutcome.Optional, NutritionExclusionReason.Optional, null, null));
                continue;
            }

            var conversion = UnitToGrams.Convert(line.Quantity, product, recipe.BaseServings);
            var mappingProblem = MappingProblem(product);
            if (mappingProblem is null && FryingFat(line, product, conversion, recipe.BaseServings) is { } frying)
            {
                conversion = frying;
            }

            if (conversion.Succeeded && mappingProblem is null)
            {
                var nutrients = Scale(product.Food!.Per100G, conversion.Grams!.Value);
                work.Add(new LineWork(line, product, NutritionLineOutcome.Calculated, null, conversion, nutrients));
            }
            else if (product.IsNegligible)
            {
                work.Add(new LineWork(line, product, NutritionLineOutcome.Negligible, null, conversion, null));
            }
            else
            {
                var reason = conversion.Failure == ConversionFailure.NoAmount
                    ? NutritionExclusionReason.NoAmount
                    : mappingProblem ?? ReasonOf(conversion.Failure!.Value);
                excluded.Add(new NutritionExcludedLine(line.Position, line.ProductId, reason));
                work.Add(new LineWork(line, product, NutritionLineOutcome.Excluded, reason, conversion, null));
            }
        }

        var calculated = work.Where(w => w.Outcome == NutritionLineOutcome.Calculated).ToList();
        var totalEnergy = calculated.Sum(w => w.Nutrients!.EnergyKcal!.Value);
        var totalGrams = calculated.Sum(w => w.Conversion!.Grams!.Value);
        decimal ShareOf(LineWork w) => totalEnergy > 0m ? w.Nutrients!.EnergyKcal!.Value / totalEnergy : 0m;

        var ignoredMissing = false;
        decimal? SumOf(Func<NutrientValues, decimal?> pick)
        {
            var sum = 0m;
            var ignoredHere = false;
            foreach (var w in calculated)
            {
                if (pick(w.Nutrients!) is { } value)
                {
                    sum += value;
                }
                else if (ShareOf(w) > NullNutrientEnergyShare)
                {
                    return null;
                }
                else
                {
                    ignoredHere = true;
                }
            }

            ignoredMissing |= ignoredHere;
            return sum;
        }

        var rawTotal = new NutrientValues(
            totalEnergy,
            SumOf(n => n.ProteinG),
            SumOf(n => n.CarbohydrateG),
            SumOf(n => n.FatG),
            SumOf(n => n.FibreG),
            SumOf(n => n.SugarsG),
            SumOf(n => n.SaltG));

        var required = work.Count(w => w.Outcome != NutritionLineOutcome.Optional);
        var negligible = work.Where(w => w.Outcome == NutritionLineOutcome.Negligible).ToList();
        var issues = new List<PlausibilityIssue>();

        NutritionStatus status;
        if (recipe.BaseServings < 1 || calculated.Count == 0)
        {
            status = NutritionStatus.Unavailable;
        }
        else if (excluded.Count == 0)
        {
            var highGrade = calculated.All(w => w.Product.MatchStatus == NutritionMatchStatus.Confirmed && w.Conversion!.IsHighGrade)
                && negligible.All(w => w.Product.MatchStatus == NutritionMatchStatus.Confirmed)
                && !ignoredMissing;
            status = highGrade ? NutritionStatus.High : NutritionStatus.Medium;
        }
        else if (excluded.Count <= MaxExcludedLinesForLow && excluded.Count <= required * MaxExcludedShareForLow)
        {
            status = NutritionStatus.Low;
        }
        else
        {
            status = NutritionStatus.Unavailable;
        }

        if (status != NutritionStatus.Unavailable && Values(rawTotal).Any(v => v is > MaxStoredValue))
        {
            issues.Add(new PlausibilityIssue(PlausibilityRule.OutOfRange, null, Math.Round(totalEnergy, 3, MidpointRounding.AwayFromZero)));
            status = NutritionStatus.Unavailable;
        }

        NutrientValues? total = null, perServing = null, per100G = null;
        decimal? estimatedFinalWeight = null;
        Per100GSource? per100GSource = null;
        EstimateSkipReason? skipReason;
        if (recipe.FinalWeightGrams is > 0)
        {
            skipReason = EstimateSkipReason.EnteredWeight;
        }
        else
        {
            (estimatedFinalWeight, skipReason) = EstimateFinalWeight(recipe.DishType, yields, status, work, totalEnergy);
        }

        if (status != NutritionStatus.Unavailable)
        {
            total = Round(rawTotal);
            perServing = Round(Divide(rawTotal, recipe.BaseServings));
            if (recipe.FinalWeightGrams is > 0)
            {
                per100G = Round(Divide(rawTotal, recipe.FinalWeightGrams.Value / 100m));
                per100GSource = Per100GSource.Entered;
            }
            else if (estimatedFinalWeight is { } estimate)
            {
                per100G = Round(Divide(rawTotal, estimate / 100m));
                per100GSource = Per100GSource.Estimated;
            }

            issues.AddRange(Plausibility(calculated, totalEnergy, totalGrams, recipe.BaseServings, ShareOf));
        }

        var lines = work.Select(w => new NutritionLineResult(
            w.Line.Position,
            w.Line.ProductId,
            w.Outcome,
            w.Reason,
            w.Conversion,
            w.Product.MatchStatus,
            w.Outcome == NutritionLineOutcome.Calculated ? w.Product.Food!.FoodId : null,
            w.Nutrients,
            w.Outcome == NutritionLineOutcome.Calculated ? Math.Round(ShareOf(w), 4, MidpointRounding.AwayFromZero) : null))
            .ToList();

        var sources = calculated
            .Select(w => w.Product.Food!.SourceCode)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        return new NutritionResult(
            recipe.RecipeId,
            Version,
            hash,
            status,
            total,
            perServing,
            per100G,
            recipe.BaseServings,
            Math.Round(totalGrams, 3, MidpointRounding.AwayFromZero),
            required,
            calculated.Count + negligible.Count,
            issues.Count > 0,
            issues,
            lines,
            excluded,
            optional,
            sources,
            estimatedFinalWeight,
            per100GSource,
            skipReason);
    }

    /// <summary>
    /// The estimated final weight in grams (rounded to 3 decimals), or null with the reason when the rules give none. See
    /// the class summary, "Per 100 g", and <see cref="EstimateSkipReason"/> for the order of the checks. Exactly one of
    /// the two is null.
    /// </summary>
    private static (decimal? Estimate, EstimateSkipReason? Reason) EstimateFinalWeight(
        DishType? dishType,
        CookingYieldTable? yields,
        NutritionStatus status,
        List<LineWork> work,
        decimal totalEnergy)
    {
        if (yields is null)
        {
            return Skip(EstimateSkipReason.NoTable);
        }

        if (dishType is not { } type)
        {
            return Skip(EstimateSkipReason.NoDishType);
        }

        if (CookingYieldTable.IsLiquidDish(type))
        {
            return Skip(EstimateSkipReason.LiquidDish);
        }

        if (status is not (NutritionStatus.High or NutritionStatus.Medium))
        {
            return Skip(EstimateSkipReason.StatusTooLow);
        }

        if (work.Any(w => w.Outcome == NutritionLineOutcome.Calculated && w.Product.YieldGroup is null))
        {
            return Skip(EstimateSkipReason.MissingYieldGroup);
        }

        // A no-cook salad with rice, bulgur or lentils: the dry starch is boiled or soaked first, so ×1.00 is wrong.
        if (type == DishType.NoCook
            && work.Any(w => w.Outcome == NutritionLineOutcome.Calculated && CookingYieldTable.IsDryStarch(w.Product.YieldGroup!.Value)))
        {
            return Skip(EstimateSkipReason.NoCookDryStarch);
        }

        // Kachamak, semolina porridge: the meal absorbs the cooking water, which the ingredient method leaves out. Any
        // liquid line counts, with or without an amount. Dish-method types are not affected: their factor covers the
        // whole dough or batter, liquids included.
        if (CookingYieldTable.IsIngredientMethod(type)
            && work.Any(w => w.Outcome == NutritionLineOutcome.Calculated && w.Product.YieldGroup == YieldGroup.Meal)
            && work.Any(w => w.Product.YieldGroup == YieldGroup.CookingLiquid))
        {
            return Skip(EstimateSkipReason.MealCookedInLiquid);
        }

        decimal raw = 0m, estimate = 0m;
        if (CookingYieldTable.IsIngredientMethod(type))
        {
            var method = (CookingMethod)(int)type;
            foreach (var w in work.Where(w => w.Outcome == NutritionLineOutcome.Calculated))
            {
                var group = w.Product.YieldGroup!.Value;
                if (group == YieldGroup.CookingLiquid)
                {
                    continue;
                }

                if (!yields.TryGetIngredientFactor(group, method, out var factor))
                {
                    return Skip(EstimateSkipReason.MissingFactor);
                }

                var grams = w.Conversion!.Grams!.Value;
                raw += grams;
                estimate += grams * factor;
            }
        }
        else if (CookingYieldTable.IsDishMethod(type) && yields.TryGetDishFactor(type, out var dishFactor))
        {
            foreach (var w in work)
            {
                var isLiquid = w.Product.YieldGroup == YieldGroup.CookingLiquid;
                if (w.Outcome == NutritionLineOutcome.Calculated)
                {
                    if (isLiquid && !HasOwnAmount(w.Line.Quantity))
                    {
                        return Skip(EstimateSkipReason.LiquidWithoutAmount);
                    }

                    raw += w.Conversion!.Grams!.Value;
                }
                else if (w.Outcome == NutritionLineOutcome.Negligible && isLiquid)
                {
                    // Negligible lines keep their conversion; only the dish method reads its grams (nutrients stay 0).
                    if (!HasOwnAmount(w.Line.Quantity))
                    {
                        return Skip(EstimateSkipReason.LiquidWithoutAmount);
                    }

                    if (w.Conversion?.Grams is not { } liquidGrams)
                    {
                        return Skip(EstimateSkipReason.NotConvertible);
                    }

                    raw += liquidGrams;
                }
            }

            estimate = raw * dishFactor;
        }
        else
        {
            // A dish-method type without a dish factor in the table (or a type that fits neither method).
            return Skip(EstimateSkipReason.MissingFactor);
        }

        estimate = Math.Round(estimate, 3, MidpointRounding.AwayFromZero);
        if (estimate <= 0m || raw <= 0m)
        {
            return Skip(EstimateSkipReason.NonPositive);
        }

        var ratio = estimate / raw;
        if (ratio is < MinEstimatedYieldRatio or > MaxEstimatedYieldRatio)
        {
            return Skip(EstimateSkipReason.RatioOutOfRange);
        }

        return totalEnergy * 100m / estimate >= MaxKcalPer100GEstimated
            ? Skip(EstimateSkipReason.KcalTooHigh)
            : (estimate, null);

        static (decimal?, EstimateSkipReason?) Skip(EstimateSkipReason reason) => (null, reason);
    }

    /// <summary>True when the line states an amount of its own (not "to taste", unspecified or a null amount).</summary>
    private static bool HasOwnAmount(Quantity quantity) =>
        UnitToGrams.FamilyOf(quantity.Unit) != UnitFamily.NoAmount && UnitToGrams.Midpoint(quantity) is not null;

    /// <summary>Why the product's mapping cannot be used, or null when it can.</summary>
    public static NutritionExclusionReason? MappingProblem(NutritionProductInput product)
    {
        ArgumentNullException.ThrowIfNull(product);
        if (product.MatchStatus == NutritionMatchStatus.NoMatch)
        {
            return NutritionExclusionReason.NoMatch;
        }

        if (product.MatchStatus is not (NutritionMatchStatus.Suggested or NutritionMatchStatus.Confirmed) || product.Food is not { } food)
        {
            return NutritionExclusionReason.NotMapped;
        }

        if (food.IsRetired)
        {
            return NutritionExclusionReason.FoodRetired;
        }

        if (food.IsEnergyFlagged)
        {
            return NutritionExclusionReason.FoodEnergyFlagged;
        }

        if (food.IsDish && product.MatchStatus != NutritionMatchStatus.Confirmed)
        {
            return NutritionExclusionReason.DishNotConfirmed;
        }

        return food.Per100G.EnergyKcal is null ? NutritionExclusionReason.FoodWithoutEnergy : null;
    }

    private static List<PlausibilityIssue> Plausibility(
        List<LineWork> calculated,
        decimal totalEnergy,
        decimal totalGrams,
        int baseServings,
        Func<LineWork, decimal> shareOf)
    {
        var issues = new List<PlausibilityIssue>();
        var kcalPerServing = totalEnergy / baseServings;
        if (kcalPerServing is < MinKcalPerServing or > MaxKcalPerServing)
        {
            issues.Add(new PlausibilityIssue(PlausibilityRule.EnergyPerServing, null, Math.Round(kcalPerServing, 3, MidpointRounding.AwayFromZero)));
        }

        if (totalGrams > 0m)
        {
            var density = totalEnergy * 100m / totalGrams;
            if (density > MaxKcalPer100GIngredients)
            {
                issues.Add(new PlausibilityIssue(PlausibilityRule.EnergyDensity, null, Math.Round(density, 3, MidpointRounding.AwayFromZero)));
            }
        }

        // A light dish may well get most of its energy from one line (a vinaigrette, vegetables roasted in oil).
        if (kcalPerServing <= DominantLineExemptKcalPerServing)
        {
            return issues;
        }

        // The "main" line is the heaviest calculated line (first by position on a tie). A dominant line that is not the
        // main one, or that is a fat while other lines are calculated too (1 l of frying oil), goes to review.
        var main = calculated.OrderByDescending(w => w.Conversion!.Grams).ThenBy(w => w.Line.Position).First();
        foreach (var w in calculated)
        {
            var share = shareOf(w);
            if (share <= MaxDominantShare)
            {
                continue;
            }

            var isFat = w.Product.Food!.Per100G.FatG is >= FatFoodGPer100G;
            if (!ReferenceEquals(w, main) || (isFat && calculated.Count > 1))
            {
                issues.Add(new PlausibilityIssue(PlausibilityRule.DominantLine, w.Line.Position, Math.Round(share, 4, MidpointRounding.AwayFromZero)));
            }
        }

        return issues;
    }

    /// <summary>
    /// True when <paramref name="line"/> of <paramref name="product"/> is frying fat: the food is a fat
    /// (<see cref="FatFoodGPer100G"/>) and the note mentions frying (<see cref="FryingNote"/>) or the line is a volume of at
    /// least <see cref="FryingOilMinMl"/> ml. False when the product has no food. Used by <see cref="Calculate"/>.
    /// </summary>
    public static bool IsFryingFat(NutritionLineInput line, NutritionProductInput product)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(product);
        if (product.Food?.Per100G.FatG is not >= FatFoodGPer100G)
        {
            return false;
        }

        return FryingNote.Mentions(line.Note) || LineMillilitres(line.Quantity) is >= FryingOilMinMl;
    }

    /// <summary>
    /// The frying-oil rule: the per-serving conversion that replaces <paramref name="conversion"/> for a frying-fat line,
    /// or null to keep it. The per-serving grams are base servings × <see cref="FryingOilMlPerServing"/> ml × the
    /// profile's density (else <see cref="FryingOilDensityGPerMl"/>).
    /// <list type="bullet">
    /// <item>No amount: only when the note mentions frying; the per-serving grams (replaces the default amount).</item>
    /// <item>With an amount: the per-serving grams when they are less than the line's own grams; otherwise the line is
    /// kept as it is. A volume line that did not convert (no density) gets its own grams from the fallback density.</item>
    /// </list>
    /// </summary>
    private static GramsConversion? FryingFat(NutritionLineInput line, NutritionProductInput product, GramsConversion conversion, int baseServings)
    {
        if (baseServings < 1 || !IsFryingFat(line, product))
        {
            return null;
        }

        var density = product.DensityGPerMl is { } d && d > 0m ? d : FryingOilDensityGPerMl;
        var perServing = baseServings * FryingOilMlPerServing * density;
        var hasAmount = UnitToGrams.FamilyOf(line.Quantity.Unit) != UnitFamily.NoAmount && UnitToGrams.Midpoint(line.Quantity) is not null;
        if (!hasAmount)
        {
            // Without an amount, IsFryingFat can only be true through the note.
            return GramsConversion.Ok(perServing, ConversionPath.FryingOilPerServing, ConversionQuality.Assumed);
        }

        var ownGrams = conversion.Grams ?? LineMillilitres(line.Quantity) * density;
        return ownGrams > perServing
            ? GramsConversion.Ok(perServing, ConversionPath.FryingOilPerServing, ConversionQuality.Assumed)
            : null;
    }

    /// <summary>The line's volume in ml (midpoint of a range), or null when it is not a volume or has no amount.</summary>
    private static decimal? LineMillilitres(Quantity quantity) =>
        UnitToGrams.MillilitresPer(quantity.Unit) is { } perUnit && UnitToGrams.Midpoint(quantity) is { } amount ? amount * perUnit : null;

    private static NutritionExclusionReason ReasonOf(ConversionFailure failure) => failure switch
    {
        ConversionFailure.NoDensity => NutritionExclusionReason.NoDensity,
        ConversionFailure.NoUnitWeight => NutritionExclusionReason.NoUnitWeight,
        _ => NutritionExclusionReason.NoAmount,
    };

    private static NutrientValues Scale(NutrientValues per100G, decimal grams)
    {
        var factor = grams / 100m;
        return new NutrientValues(
            per100G.EnergyKcal * factor,
            per100G.ProteinG * factor,
            per100G.CarbohydrateG * factor,
            per100G.FatG * factor,
            per100G.FibreG * factor,
            per100G.SugarsG * factor,
            per100G.SaltG * factor);
    }

    private static NutrientValues Divide(NutrientValues values, decimal divisor) => new(
        values.EnergyKcal / divisor,
        values.ProteinG / divisor,
        values.CarbohydrateG / divisor,
        values.FatG / divisor,
        values.FibreG / divisor,
        values.SugarsG / divisor,
        values.SaltG / divisor);

    private static NutrientValues Round(NutrientValues values) => new(
        Round3(values.EnergyKcal),
        Round3(values.ProteinG),
        Round3(values.CarbohydrateG),
        Round3(values.FatG),
        Round3(values.FibreG),
        Round3(values.SugarsG),
        Round3(values.SaltG));

    private static decimal? Round3(decimal? value) => value is { } v ? Math.Round(v, 3, MidpointRounding.AwayFromZero) : null;

    private static IEnumerable<decimal?> Values(NutrientValues values) =>
        [values.EnergyKcal, values.ProteinG, values.CarbohydrateG, values.FatG, values.FibreG, values.SugarsG, values.SaltG];

    private sealed record LineWork(
        NutritionLineInput Line,
        NutritionProductInput Product,
        NutritionLineOutcome Outcome,
        NutritionExclusionReason? Reason,
        GramsConversion? Conversion,
        NutrientValues? Nutrients);
}
