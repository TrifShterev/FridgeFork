using FridgeFork.Application.Abstractions.Nutrition;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Application.Nutrition;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Moderation;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Domain.Retailers;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// <see cref="INutritionReviewStore"/>: the admin nutrition review queue, detail, usage, the review write (profile + unit weights +
/// audit in one commit, optimistic on the profile's RowVersion) and the N2 gate snapshot. Filtering, ordering and paging run in SQL.
/// </summary>
public sealed class NutritionReviewStore(FridgeForkDbContext db) : INutritionReviewStore
{
    private const string Escape = "\\";

    // Contains() is parameterised; 1,000 ids per query stays well inside SQL Server's 2,100-parameter limit.
    private const int ChunkSize = 1000;

    // ------------------------------------------------------------------ queue

    public async Task<NutritionReviewPage> ListAsync(NutritionReviewQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var q = from p in db.Products.AsNoTracking()
                join pr in db.ProductNutritionProfiles.AsNoTracking() on p.Id equals pr.ProductId into profiles
                from pr in profiles.DefaultIfEmpty()
                select new { p, pr };

        q = query.Status switch
        {
            NutritionReviewStatusFilter.Unmatched => q.Where(x => x.pr == null || x.pr.MatchStatus == NutritionMatchStatus.Unmatched),
            NutritionReviewStatusFilter.Suggested => q.Where(x => x.pr != null && x.pr.MatchStatus == NutritionMatchStatus.Suggested),
            NutritionReviewStatusFilter.Confirmed => q.Where(x => x.pr != null && x.pr.MatchStatus == NutritionMatchStatus.Confirmed),
            NutritionReviewStatusFilter.NoMatch => q.Where(x => x.pr != null && x.pr.MatchStatus == NutritionMatchStatus.NoMatch),
            NutritionReviewStatusFilter.Done => q.Where(x => x.pr != null
                && (x.pr.MatchStatus == NutritionMatchStatus.Confirmed
                    || (x.pr.MatchStatus == NutritionMatchStatus.NoMatch && x.pr.ReviewedAt != null)
                    || x.pr.IsNegligible)),
            NutritionReviewStatusFilter.Pending => q.Where(x => x.pr == null
                || !(x.pr.MatchStatus == NutritionMatchStatus.Confirmed
                    || (x.pr.MatchStatus == NutritionMatchStatus.NoMatch && x.pr.ReviewedAt != null)
                    || x.pr.IsNegligible)),
            _ => q,
        };

        if (query.Method == NutritionMethodFilter.None)
        {
            q = q.Where(x => x.pr == null || x.pr.MatchMethod == null);
        }
        else if (query.Method != NutritionMethodFilter.Any)
        {
            var method = query.Method switch
            {
                NutritionMethodFilter.Exact => NutritionMatchMethod.Exact,
                NutritionMethodFilter.Synonym => NutritionMatchMethod.Synonym,
                NutritionMethodFilter.Fuzzy => NutritionMatchMethod.Fuzzy,
                NutritionMethodFilter.Ai => NutritionMatchMethod.Ai,
                _ => NutritionMatchMethod.Admin,
            };
            q = q.Where(x => x.pr != null && x.pr.MatchMethod == method);
        }

        if (query.Confidence == NutritionConfidenceFilter.High)
        {
            q = q.Where(x => x.pr != null && x.pr.AiConfidence != null && x.pr.AiConfidence.ToLower() == "high");
        }
        else if (query.Confidence == NutritionConfidenceFilter.Low)
        {
            q = q.Where(x => x.pr != null && x.pr.AiConfidence != null && x.pr.AiConfidence.ToLower() == "low");
        }

        if (!string.IsNullOrWhiteSpace(query.SourceCode))
        {
            var source = query.SourceCode.Trim();
            q = q.Where(x => x.pr != null && x.pr.Food != null && x.pr.Food.Source!.Code == source);
        }

        if (query.HasDensity is { } hasDensity)
        {
            q = hasDensity
                ? q.Where(x => x.pr != null && x.pr.DensityGPerMl != null)
                : q.Where(x => x.pr == null || x.pr.DensityGPerMl == null);
        }

        if (query.NeedsUnitWeight is { } needs)
        {
            var countable = query.CountableUnits.ToList();
            q = needs
                ? q.Where(x => db.RecipeIngredients.Any(i => i.ProductId == x.p.Id && !i.IsOptional && countable.Contains(i.Quantity.Unit)
                    && db.Recipes.Any(r => r.Id == i.RecipeId && r.DeletedAt == null)
                    && !db.ProductUnitWeights.Any(w => w.ProductId == i.ProductId && w.Unit == i.Quantity.Unit)))
                : q.Where(x => !db.RecipeIngredients.Any(i => i.ProductId == x.p.Id && !i.IsOptional && countable.Contains(i.Quantity.Unit)
                    && db.Recipes.Any(r => r.Id == i.RecipeId && r.DeletedAt == null)
                    && !db.ProductUnitWeights.Any(w => w.ProductId == i.ProductId && w.Unit == i.Quantity.Unit)));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var pattern = "%" + NutritionFoodRows.EscapeLike(query.Search.Trim()) + "%";
            q = q.Where(x =>
                (x.p.ExternalId != null && EF.Functions.Like(EF.Functions.Collate(x.p.ExternalId, FridgeForkDbContext.DatabaseCollation), pattern, Escape))
                || db.ProductTranslations.Any(t => t.ProductId == x.p.Id && EF.Functions.Like(t.Name, pattern, Escape)));
        }

        var total = await q.CountAsync(cancellationToken);
        var countableUnits = query.CountableUnits.ToList();
        var page = Math.Max(query.Page, 1);
        var rows = await q
            .Select(x => new
            {
                x.p.Id,
                x.p.ExternalId,
                NameBg = db.ProductTranslations.Where(t => t.ProductId == x.p.Id && t.Lang == Language.Bg).Select(t => t.Name).FirstOrDefault(),
                NameEn = db.ProductTranslations.Where(t => t.ProductId == x.p.Id && t.Lang == Language.En).Select(t => t.Name).FirstOrDefault(),
                NameFi = db.ProductTranslations.Where(t => t.ProductId == x.p.Id && t.Lang == Language.Fi).Select(t => t.Name).FirstOrDefault(),
                Usage = db.RecipeIngredients.Count(i => i.ProductId == x.p.Id && db.Recipes.Any(r => r.Id == i.RecipeId && r.DeletedAt == null)),
                Profile = x.pr,
                Suggested = db.ProductUnitWeights.Count(w => w.ProductId == x.p.Id && w.Status == UnitWeightStatus.Suggested),
                Confirmed = db.ProductUnitWeights.Count(w => w.ProductId == x.p.Id && w.Status == UnitWeightStatus.Confirmed),
                NeedsUnitWeight = db.RecipeIngredients.Any(i => i.ProductId == x.p.Id && !i.IsOptional && countableUnits.Contains(i.Quantity.Unit)
                    && db.Recipes.Any(r => r.Id == i.RecipeId && r.DeletedAt == null)
                    && !db.ProductUnitWeights.Any(w => w.ProductId == i.ProductId && w.Unit == i.Quantity.Unit)),
            })
            .OrderByDescending(r => r.Usage).ThenBy(r => r.Id)
            .Skip((page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var foodIds = rows.Where(r => r.Profile?.FoodNutritionId != null).Select(r => r.Profile!.FoodNutritionId!.Value).ToList();
        var foods = foodIds.Count == 0 ? [] : await NutritionFoodRows.LoadAsync(db, foodIds, cancellationToken);

        var items = rows.Select(r => new NutritionReviewListItem(
            r.Id,
            r.ExternalId,
            r.NameBg,
            r.NameEn,
            r.NameFi,
            r.Usage,
            ToRecord(r.Profile),
            r.Profile?.FoodNutritionId is { } foodId && foods.TryGetValue(foodId, out var food) ? food.Summary : null,
            r.Suggested,
            r.Confirmed,
            r.NeedsUnitWeight)).ToList();
        return new NutritionReviewPage(items, total);
    }

    // ------------------------------------------------------------------ one product

    public async Task<NutritionReviewProduct?> GetAsync(Guid productId, CancellationToken cancellationToken)
    {
        var product = await db.Products.AsNoTracking()
            .Where(p => p.Id == productId)
            .Select(p => new { p.Id, p.ExternalId, p.TypicalPack, p.TypicalPackStatus })
            .FirstOrDefaultAsync(cancellationToken);
        if (product is null)
        {
            return null;
        }

        var names = await db.ProductTranslations.AsNoTracking()
            .Where(t => t.ProductId == productId)
            .Select(t => new { t.Lang, t.Name })
            .ToListAsync(cancellationToken);
        string? Name(Language lang) => names.Where(n => n.Lang == lang).Select(n => n.Name).FirstOrDefault();

        var usage = await LiveLines().CountAsync(i => i.ProductId == productId, cancellationToken);
        var profile = await db.ProductNutritionProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.ProductId == productId, cancellationToken);
        var food = profile?.FoodNutritionId is { } foodId ? await NutritionFoodRows.DetailAsync(db, foodId, cancellationToken) : null;

        var weights = (await db.ProductUnitWeights.AsNoTracking()
            .Where(w => w.ProductId == productId)
            .OrderBy(w => w.Unit)
            .Select(w => new
            {
                w.Unit,
                w.GramsPerUnit,
                w.Source,
                w.Status,
                w.FoodPortionId,
                PortionDescription = db.FoodPortions.Where(p => p.Id == w.FoodPortionId).Select(p => p.Description).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken))
            .Select(w => new UnitWeightRecord(w.Unit, w.GramsPerUnit, w.Source, w.Status, w.FoodPortionId, w.PortionDescription))
            .ToList();

        return new NutritionReviewProduct(
            product.Id,
            product.ExternalId,
            Name(Language.Bg),
            Name(Language.En),
            Name(Language.Fi),
            usage,
            product.TypicalPackStatus == ShopHintStatus.Reviewed ? product.TypicalPack : null,
            ToRecord(profile),
            food,
            weights);
    }

    public async Task<NutritionProductUsage> GetUsageAsync(Guid productId, Language lang, int maxRecipes, CancellationToken cancellationToken)
    {
        var lines = LiveLines().Where(i => i.ProductId == productId);
        var groups = await lines
            .GroupBy(i => new { i.Quantity.Unit, HasAmount = i.Quantity.Amount != null, i.IsOptional })
            .Select(g => new { g.Key.Unit, g.Key.HasAmount, g.Key.IsOptional, LineCount = g.Count() })
            .ToListAsync(cancellationToken);
        if (groups.Count == 0)
        {
            return NutritionProductUsage.Empty;
        }

        var units = groups
            .OrderByDescending(g => g.LineCount).ThenBy(g => g.Unit)
            .Select(g => new NutritionUnitUsageRecord(g.Unit, g.HasAmount, g.IsOptional, g.LineCount))
            .ToList();
        if (maxRecipes <= 0)
        {
            return new NutritionProductUsage(units, []);
        }

        // Cover the most frequent units first: per unit (by total lines) the first recipe not chosen yet, then fill by RecipeId.
        var chosen = new List<Guid>();
        foreach (var unit in groups.GroupBy(g => g.Unit).Select(g => (Unit: g.Key, N: g.Sum(x => x.LineCount))).OrderByDescending(g => g.N).ThenBy(g => g.Unit).Select(g => g.Unit))
        {
            if (chosen.Count >= maxRecipes)
            {
                break;
            }

            var candidates = await lines
                .Where(i => i.Quantity.Unit == unit)
                .Select(i => i.RecipeId).Distinct().OrderBy(id => id)
                .Take(maxRecipes)
                .ToListAsync(cancellationToken);
            var first = candidates.Where(id => !chosen.Contains(id)).Cast<Guid?>().FirstOrDefault();
            if (first is { } pick)
            {
                chosen.Add(pick);
            }
        }

        if (chosen.Count < maxRecipes)
        {
            var already = chosen.ToList();
            chosen.AddRange(await lines
                .Where(i => !already.Contains(i.RecipeId))
                .Select(i => i.RecipeId).Distinct().OrderBy(id => id)
                .Take(maxRecipes - chosen.Count)
                .ToListAsync(cancellationToken));
        }

        var recipes = (await db.Recipes.AsNoTracking()
            .Where(r => chosen.Contains(r.Id))
            .Select(r => new { r.Id, r.Slug, r.BaseServings })
            .ToListAsync(cancellationToken)).ToDictionary(r => r.Id);
        var titles = (await db.RecipeTranslations.AsNoTracking()
            .Where(t => chosen.Contains(t.RecipeId))
            .Select(t => new { t.RecipeId, t.Lang, t.Title, t.Status })
            .ToListAsync(cancellationToken))
            .GroupBy(t => t.RecipeId)
            .ToDictionary(
                g => g.Key,
                g => (g.FirstOrDefault(t => t.Lang == lang) ?? g.FirstOrDefault(t => t.Status == TranslationStatus.Source) ?? g.OrderBy(t => t.Lang).First()).Title);
        var recipeLines = (await lines
            .Where(i => chosen.Contains(i.RecipeId))
            .Select(i => new { i.RecipeId, i.Position, i.Quantity, i.IsOptional })
            .ToListAsync(cancellationToken))
            .GroupBy(i => i.RecipeId)
            .ToDictionary(g => g.Key, g => g.OrderBy(i => i.Position).Select(i => new NutritionRecipeLineRecord(i.Position, i.Quantity, i.IsOptional)).ToList());

        var examples = new List<NutritionRecipeUseRecord>(chosen.Count);
        foreach (var id in chosen)
        {
            if (recipes.TryGetValue(id, out var recipe))
            {
                examples.Add(new NutritionRecipeUseRecord(
                    id,
                    recipe.Slug,
                    titles.GetValueOrDefault(id) ?? recipe.Slug,
                    recipe.BaseServings,
                    recipeLines.GetValueOrDefault(id) ?? []));
            }
        }

        return new NutritionProductUsage(units, examples);
    }

    // ------------------------------------------------------------------ write

    public async Task<NutritionReviewSaveResult> SaveAsync(NutritionReviewWrite write, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (!await db.Products.AnyAsync(p => p.Id == write.ProductId, cancellationToken))
        {
            return new NutritionReviewSaveResult(NutritionReviewSaveOutcome.NotFound, null);
        }

        var row = await db.ProductNutritionProfiles.FirstOrDefaultAsync(p => p.ProductId == write.ProductId, cancellationToken);
        if (row is null)
        {
            if (write.ExpectedRowVersion is not null)
            {
                throw new ConcurrencyConflictException("The product's nutrition was changed by someone else.");
            }

            row = new ProductNutritionProfile { ProductId = write.ProductId };
            db.ProductNutritionProfiles.Add(row);
        }
        else
        {
            if (write.ExpectedRowVersion is null)
            {
                throw new ConcurrencyConflictException("The product's nutrition was changed by someone else.");
            }

            db.Entry(row).Property(p => p.RowVersion).OriginalValue = write.ExpectedRowVersion;
        }

        var state = write.Profile;
        row.FoodNutritionId = state.FoodNutritionId;
        row.MatchStatus = state.MatchStatus;
        row.MatchMethod = state.MatchMethod;
        row.MatchScore = state.MatchScore;
        row.AiConfidence = state.AiConfidence;
        row.AiReason = state.AiReason;
        row.IsNegligible = state.IsNegligible;
        row.DensityGPerMl = state.DensityGPerMl;
        row.DensitySource = state.DensitySource;
        row.DefaultAmountGrams = state.DefaultAmountGrams;
        row.PortionGramsPerServing = state.PortionGramsPerServing;
        row.ReviewedBy = state.ReviewedBy;
        row.ReviewedAt = state.ReviewedAt;
        row.UpdatedAt = write.NowUtc;
        if (db.Entry(row).State != EntityState.Added)
        {
            // Always written, also when nothing changed: the RowVersion is the concurrency token of the unit weights too.
            db.Entry(row).Property(p => p.UpdatedAt).IsModified = true;
        }

        if (write.UnitWeights is { } desired)
        {
            var byUnit = desired.GroupBy(w => w.Unit).ToDictionary(g => g.Key, g => g.Last());
            var existing = await db.ProductUnitWeights.Where(w => w.ProductId == write.ProductId).ToListAsync(cancellationToken);
            foreach (var old in existing.Where(w => !byUnit.ContainsKey(w.Unit)))
            {
                db.ProductUnitWeights.Remove(old);
            }

            foreach (var (unit, weight) in byUnit)
            {
                var current = existing.FirstOrDefault(w => w.Unit == unit);
                if (current is null)
                {
                    current = new ProductUnitWeight { ProductId = write.ProductId, Unit = unit };
                    db.ProductUnitWeights.Add(current);
                }

                current.GramsPerUnit = weight.GramsPerUnit;
                current.Source = weight.Source;
                current.Status = weight.Status;
                current.FoodPortionId = weight.FoodPortionId;
            }
        }

        var audit = write.Audit;
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = audit.ActorId,
            Action = audit.Action,
            TargetType = audit.TargetType,
            TargetId = audit.TargetId,
            Ip = audit.Ip,
            DetailsJson = audit.DetailsJson,
            At = write.NowUtc,
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("The product's nutrition was changed by someone else.", ex);
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.UniqueConstraintViolation or SqlErrors.UniqueIndexViolation)
        {
            // A concurrent insert of the same profile (or unit weight).
            throw new ConcurrencyConflictException("The product's nutrition was changed by someone else.", ex);
        }

        return new NutritionReviewSaveResult(NutritionReviewSaveOutcome.Saved, (byte[])row.RowVersion.Clone());
    }

    public async Task<NutritionYieldGroupOutcome> SetYieldGroupAsync(NutritionYieldGroupChange change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (!await db.Products.AnyAsync(p => p.Id == change.ProductId, cancellationToken))
        {
            return NutritionYieldGroupOutcome.NotFound;
        }

        var row = await db.ProductNutritionProfiles.FirstOrDefaultAsync(p => p.ProductId == change.ProductId, cancellationToken);
        if (row is null)
        {
            return NutritionYieldGroupOutcome.NoProfile;
        }

        var changed = row.YieldGroup != change.YieldGroup
            || row.YieldGroupSource != change.Source
            || row.YieldGroupConfidence != change.Confidence;

        // Only these three columns: UpdatedAt is part of the input hash of every recipe using the product.
        row.YieldGroup = change.YieldGroup;
        row.YieldGroupSource = change.Source;
        row.YieldGroupConfidence = change.Confidence;

        var audit = change.Audit;
        db.AuditLogs.Add(new AuditLog
        {
            ActorId = audit.ActorId,
            Action = audit.Action,
            TargetType = audit.TargetType,
            TargetId = audit.TargetId,
            Ip = audit.Ip,
            DetailsJson = audit.DetailsJson,
            At = change.At,
        });

        try
        {
            await db.SaveChangesLastWriterWinsAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("The product's nutrition was changed by someone else.", ex);
        }

        return changed ? NutritionYieldGroupOutcome.Changed : NutritionYieldGroupOutcome.Unchanged;
    }

    // ------------------------------------------------------------------ N2 gate

    public async Task<NutritionCoverageSnapshot> ReadCoverageAsync(int top, CancellationToken cancellationToken)
    {
        var usage = await LiveLines()
            .GroupBy(i => i.ProductId)
            .Select(g => new { ProductId = g.Key, N = g.Count() })
            .OrderByDescending(x => x.N).ThenBy(x => x.ProductId)
            .ToListAsync(cancellationToken);
        var selected = usage.Take(Math.Max(top, 0)).ToList();
        var ids = selected.Select(x => x.ProductId).ToArray();
        if (ids.Length == 0)
        {
            return new NutritionCoverageSnapshot(usage.Count, usage.Sum(x => x.N), []);
        }

        var lineGroups = new Dictionary<Guid, List<NutritionUnitUsageRecord>>();
        var reviewed = new HashSet<Guid>();
        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            var groups = await LiveLines()
                .Where(i => chunk.Contains(i.ProductId))
                .GroupBy(i => new { i.ProductId, i.Quantity.Unit, HasAmount = i.Quantity.Amount != null, i.IsOptional })
                .Select(g => new { g.Key.ProductId, g.Key.Unit, g.Key.HasAmount, g.Key.IsOptional, LineCount = g.Count() })
                .ToListAsync(cancellationToken);
            foreach (var g in groups.OrderByDescending(x => x.LineCount).ThenBy(x => x.Unit))
            {
                if (!lineGroups.TryGetValue(g.ProductId, out var list))
                {
                    lineGroups[g.ProductId] = list = [];
                }

                list.Add(new NutritionUnitUsageRecord(g.Unit, g.HasAmount, g.IsOptional, g.LineCount));
            }

            reviewed.UnionWith(await db.ProductNutritionProfiles.AsNoTracking()
                .Where(p => chunk.Contains(p.ProductId) && p.ReviewedAt != null)
                .Select(p => p.ProductId)
                .ToListAsync(cancellationToken));
        }

        var inputs = await new NutritionInputReader(db).ReadProductsAsync(ids, cancellationToken);
        var products = new List<NutritionCoverageProduct>(selected.Count);
        foreach (var s in selected)
        {
            if (!inputs.TryGetValue(s.ProductId, out var input))
            {
                continue;
            }

            products.Add(new NutritionCoverageProduct(input, s.N, reviewed.Contains(s.ProductId), lineGroups.GetValueOrDefault(s.ProductId) ?? []));
        }

        return new NutritionCoverageSnapshot(usage.Count, usage.Sum(x => x.N), products);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Recipe lines of recipes that are not soft-deleted (any visibility and origin, optional lines included).</summary>
    private IQueryable<FridgeFork.Domain.Recipes.RecipeIngredient> LiveLines() =>
        db.RecipeIngredients.AsNoTracking().Where(i => db.Recipes.Any(r => r.Id == i.RecipeId && r.DeletedAt == null));

    private static NutritionProfileRecord? ToRecord(ProductNutritionProfile? p) => p is null
        ? null
        : new NutritionProfileRecord(
            p.FoodNutritionId,
            p.MatchStatus,
            p.MatchMethod,
            p.MatchScore,
            p.AiConfidence,
            p.AiReason,
            p.IsNegligible,
            p.DensityGPerMl,
            p.DensitySource,
            p.ReviewedBy,
            p.ReviewedAt,
            p.UpdatedAt,
            (byte[])p.RowVersion.Clone(),
            p.DefaultAmountGrams,
            p.PortionGramsPerServing,
            p.YieldGroup,
            p.YieldGroupSource,
            p.YieldGroupConfidence);
}
