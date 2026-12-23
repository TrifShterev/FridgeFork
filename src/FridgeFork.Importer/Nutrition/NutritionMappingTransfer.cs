using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Domain.Common;
using FridgeFork.Domain.Nutrition;
using FridgeFork.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Importer.Nutrition;

internal sealed record NutritionMappingFile(NutritionMappingHeader Header, List<NutritionMappingProduct> Products);

internal sealed record NutritionMappingHeader(int FormatVersion, DateTime ExportedAtUtc, string Note, int Products);

/// <summary>A food by source code and source food id, never a database id.</summary>
internal sealed record NutritionFoodRef(string Source, string SourceFoodId);

internal sealed record NutritionDensity(decimal GPerMl, string Source);

internal sealed record NutritionUnitWeight(string Unit, decimal GramsPerUnit, string Source, string Status, string? PortionDescription);

/// <summary>
/// One product's reviewed nutrition data. <c>Status</c>/<c>Method</c>/<c>Food</c> are present only when the match is Confirmed or an Admin
/// NoMatch; <c>Density</c> only when Confirmed-profile or Admin; <c>UnitWeights</c> only Confirmed or Admin ones. No reviewer id.
/// </summary>
internal sealed record NutritionMappingProduct(
    string ExternalId,
    string? Status,
    string? Method,
    NutritionFoodRef? Food,
    int? MatchScore,
    string? AiConfidence,
    string? AiReason,
    bool? IsNegligible,
    NutritionDensity? Density,
    List<NutritionUnitWeight>? UnitWeights,
    DateTime? ReviewedAt,
    decimal? DefaultAmountGrams = null,
    decimal? PortionGramsPerServing = null,
    string? YieldGroup = null,
    string? YieldGroupSource = null,
    string? YieldGroupConfidence = null);

internal sealed class NutritionMappingImportSummary
{
    public int Applied;
    public int Unchanged;
    public int UnknownProducts;
    public int UnknownFoods;
    public int WeightsApplied;
    public List<string> Unknown { get; } = [];
    public List<string> Conflicts { get; } = [];

    public void Print(TextWriter w, bool dryRun)
    {
        w.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Nutrition mappings {(dryRun ? "(dry run, nothing written)" : "imported")}: {(dryRun ? "would apply" : "applied")} {Applied:N0} products ({WeightsApplied:N0} unit weights), unchanged {Unchanged:N0}, conflicts {Conflicts.Count:N0}, unknown ExternalIds {UnknownProducts:N0}, unknown foods {UnknownFoods:N0}."));
        foreach (var line in Conflicts.Take(20))
        {
            w.WriteLine("  conflict (already Confirmed/Admin and different, kept): " + line);
        }

        foreach (var line in Unknown.Take(20))
        {
            w.WriteLine("  unknown (skipped): " + line);
        }
    }
}

/// <summary>export-nutrition-mappings / import-nutrition-mappings: Confirmed and Admin data only, keyed by Product.ExternalId. Writes no AuditLog rows.</summary>
internal static class NutritionMappingTransfer
{
    public const int FormatVersion = 1;

    public const string HeaderNote =
        "Reviewed (Confirmed) product to food mappings, densities and unit weights, keyed by Product.ExternalId. Foods are identified by source code and source food id. "
        + "Suggested (machine) data is never exported.";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
    };

    public static string DefaultPath() => Path.Combine(ImporterSettings.RepositoryRoot(), "db", "catalogue", "nutrition-mappings.json");

    public static byte[] Serialize(NutritionMappingFile file) =>
        new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(file, Json).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n");

    public static NutritionMappingFile Deserialize(ReadOnlySpan<byte> utf8)
    {
        var file = JsonSerializer.Deserialize<NutritionMappingFile>(utf8, Json) ?? throw new InvalidDataException("Empty nutrition mappings file.");
        if (file.Header.FormatVersion != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported nutrition mappings format version {file.Header.FormatVersion} (expected {FormatVersion}).");
        }

        return file;
    }

    public static async Task<(NutritionMappingFile File, int SkippedNoExternalId)> ExportAsync(FridgeForkDbContext db, DateTime nowUtc, CancellationToken ct)
    {
        var products = await db.Products.AsNoTracking().Where(p => p.ExternalId != null).Select(p => new { p.Id, p.ExternalId }).ToListAsync(ct);
        var externalById = products.ToDictionary(p => p.Id, p => p.ExternalId!);
        var profiles = await db.ProductNutritionProfiles.AsNoTracking().ToListAsync(ct);
        var weightsByProduct = (await db.ProductUnitWeights.AsNoTracking().ToListAsync(ct)).GroupBy(w => w.ProductId).ToDictionary(g => g.Key, g => g.ToList());
        var foodIds = profiles.Where(p => p.FoodNutritionId != null).Select(p => p.FoodNutritionId!.Value).ToHashSet();
        var foods = (await db.FoodNutrition.AsNoTracking().Select(f => new { f.Id, f.SourceId, f.SourceFoodId }).ToListAsync(ct)).Where(f => foodIds.Contains(f.Id)).ToDictionary(f => f.Id);
        var sources = await db.NutritionSources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Code, ct);
        var portionIds = weightsByProduct.Values.SelectMany(x => x).Where(w => w.FoodPortionId != null).Select(w => w.FoodPortionId!.Value).ToHashSet();
        var portions = (await db.FoodPortions.AsNoTracking().Select(p => new { p.Id, p.Description }).ToListAsync(ct)).Where(p => portionIds.Contains(p.Id)).ToDictionary(p => p.Id, p => p.Description);

        var profileById = profiles.ToDictionary(p => p.ProductId);
        var skipped = 0;
        var entries = new List<NutritionMappingProduct>();
        var productIds = profiles.Select(p => p.ProductId).Concat(weightsByProduct.Keys).Distinct();
        foreach (var productId in productIds)
        {
            profileById.TryGetValue(productId, out var profile);
            var matchReviewed = profile is not null && (profile.MatchStatus == NutritionMatchStatus.Confirmed || (profile.MatchStatus == NutritionMatchStatus.NoMatch && profile.MatchMethod == NutritionMatchMethod.Admin));
            var densityKept = profile is { DensityGPerMl: not null } && (profile.DensitySource == DensitySource.Admin || profile.MatchStatus == NutritionMatchStatus.Confirmed);
            var weights = (weightsByProduct.GetValueOrDefault(productId) ?? []).Where(w => w.Status == UnitWeightStatus.Confirmed || w.Source == UnitWeightSource.Admin).OrderBy(w => w.Unit).ToList();
            var negligibleKept = profile is { IsNegligible: true };
            var amountKept = profile is { DefaultAmountGrams: not null } || profile is { PortionGramsPerServing: not null };
            // Ai and Admin yield groups; Rule ones are re-derived by classify-yield-groups.
            var yieldKept = profile is { YieldGroup: not null, YieldGroupSource: LabelSource.Ai or LabelSource.Admin };
            if (!matchReviewed && !densityKept && !negligibleKept && !amountKept && !yieldKept && weights.Count == 0)
            {
                continue;
            }

            if (!externalById.TryGetValue(productId, out var externalId))
            {
                skipped++;
                continue;
            }

            NutritionFoodRef? foodRef = null;
            if (matchReviewed && profile!.FoodNutritionId is { } fid && foods.TryGetValue(fid, out var food))
            {
                foodRef = new NutritionFoodRef(sources.GetValueOrDefault(food.SourceId, "?"), food.SourceFoodId);
            }

            entries.Add(new NutritionMappingProduct(
                externalId,
                matchReviewed ? profile!.MatchStatus.ToString() : null,
                matchReviewed ? profile!.MatchMethod?.ToString() : null,
                foodRef,
                matchReviewed ? profile!.MatchScore : null,
                matchReviewed ? profile!.AiConfidence : null,
                matchReviewed ? profile!.AiReason : null,
                matchReviewed || densityKept || negligibleKept ? profile!.IsNegligible : null,
                densityKept ? new NutritionDensity(profile!.DensityGPerMl!.Value, (profile.DensitySource ?? DensitySource.Portion).ToString()) : null,
                weights.Count == 0 ? null : weights.Select(w => new NutritionUnitWeight(w.Unit.ToString(), w.GramsPerUnit, w.Source.ToString(), w.Status.ToString(), w.FoodPortionId is { } pid ? portions.GetValueOrDefault(pid) : null)).ToList(),
                matchReviewed || densityKept || negligibleKept ? profile!.ReviewedAt : null,
                profile?.DefaultAmountGrams,
                profile?.PortionGramsPerServing,
                yieldKept ? profile!.YieldGroup.ToString() : null,
                yieldKept ? profile!.YieldGroupSource.ToString() : null,
                yieldKept ? profile!.YieldGroupConfidence?.ToString() : null));
        }

        entries = [.. entries.OrderBy(e => e.ExternalId, StringComparer.Ordinal)];
        return (new NutritionMappingFile(new NutritionMappingHeader(FormatVersion, nowUtc, HeaderNote, entries.Count), entries), skipped);
    }

    public static async Task<NutritionMappingImportSummary> ImportAsync(FridgeForkDbContext db, NutritionMappingFile file, bool dryRun, DateTime nowUtc, CancellationToken ct)
    {
        var summary = new NutritionMappingImportSummary();
        var sourceIds = await db.NutritionSources.AsNoTracking().ToDictionaryAsync(s => s.Code, s => s.Id, ct);
        var foodByKey = (await db.FoodNutrition.AsNoTracking().Select(f => new { f.Id, f.SourceId, f.SourceFoodId }).ToListAsync(ct)).ToDictionary(f => (f.SourceId, f.SourceFoodId), f => f.Id);

        foreach (var batch in file.Products.Where(p => !string.IsNullOrWhiteSpace(p.ExternalId)).Chunk(200))
        {
            var ids = batch.Select(b => b.ExternalId).ToList();
            var byExternal = (await db.Products.AsNoTracking().Where(p => p.ExternalId != null && ids.Contains(p.ExternalId)).Select(p => new { p.Id, p.ExternalId }).ToListAsync(ct))
                .ToDictionary(p => p.ExternalId!, p => p.Id, StringComparer.Ordinal);
            var productIds = byExternal.Values.ToList();
            var profiles = await db.ProductNutritionProfiles.Where(p => productIds.Contains(p.ProductId)).ToDictionaryAsync(p => p.ProductId, ct);
            var weights = (await db.ProductUnitWeights.Where(w => productIds.Contains(w.ProductId)).ToListAsync(ct)).ToDictionary(w => (w.ProductId, w.Unit));

            foreach (var entry in batch)
            {
                if (!byExternal.TryGetValue(entry.ExternalId, out var productId))
                {
                    summary.UnknownProducts++;
                    summary.Unknown.Add("product " + entry.ExternalId);
                    continue;
                }

                Guid? foodId = null;
                if (entry.Food is { } fr)
                {
                    if (!sourceIds.TryGetValue(fr.Source, out var sourceId) || !foodByKey.TryGetValue((sourceId, fr.SourceFoodId), out var fid))
                    {
                        summary.UnknownFoods++;
                        summary.Unknown.Add($"food {fr.Source}:{fr.SourceFoodId} of {entry.ExternalId}");
                        continue;
                    }

                    foodId = fid;
                }

                profiles.TryGetValue(productId, out var profile);
                var changed = false;
                if (entry.Status is not null && Enum.TryParse<NutritionMatchStatus>(entry.Status, out var status))
                {
                    var protectedRow = profile is not null && (profile.MatchStatus == NutritionMatchStatus.Confirmed || profile.MatchMethod == NutritionMatchMethod.Admin);
                    if (protectedRow && (profile!.FoodNutritionId != foodId || profile.MatchStatus != status))
                    {
                        summary.Conflicts.Add($"{entry.ExternalId}: database {profile.MatchStatus} food {profile.FoodNutritionId} vs file {status}");
                    }
                    else if (profile is null || profile.MatchStatus != status || profile.FoodNutritionId != foodId)
                    {
                        profile ??= Add(db, profiles, productId, nowUtc);
                        profile.MatchStatus = status;
                        profile.MatchMethod = Enum.TryParse<NutritionMatchMethod>(entry.Method, out var method) ? method : NutritionMatchMethod.Admin;
                        profile.FoodNutritionId = foodId;
                        profile.MatchScore = entry.MatchScore;
                        profile.AiConfidence = entry.AiConfidence;
                        profile.AiReason = entry.AiReason;
                        profile.ReviewedAt = entry.ReviewedAt ?? nowUtc;
                        profile.UpdatedAt = nowUtc;
                        changed = true;
                    }
                }

                if (entry.IsNegligible is { } negligible && (profile is null || profile.IsNegligible != negligible))
                {
                    profile ??= Add(db, profiles, productId, nowUtc);
                    profile.IsNegligible = negligible;
                    profile.UpdatedAt = nowUtc;
                    changed = true;
                }

                if (entry.Density is { } density && Enum.TryParse<DensitySource>(density.Source, out var densitySource)
                    && (profile is null || profile.DensityGPerMl != density.GPerMl || profile.DensitySource != densitySource))
                {
                    if (profile is { DensitySource: DensitySource.Admin } && profile.DensityGPerMl != density.GPerMl)
                    {
                        summary.Conflicts.Add($"{entry.ExternalId}: Admin density {profile.DensityGPerMl} vs file {density.GPerMl}");
                    }
                    else
                    {
                        profile ??= Add(db, profiles, productId, nowUtc);
                        profile.DensityGPerMl = density.GPerMl;
                        profile.DensitySource = densitySource;
                        profile.UpdatedAt = nowUtc;
                        changed = true;
                    }
                }

                if (entry.DefaultAmountGrams is { } amount && (profile is null || profile.DefaultAmountGrams != amount))
                {
                    var amountProtected = profile is { DefaultAmountGrams: not null } && (profile.MatchStatus == NutritionMatchStatus.Confirmed || profile.MatchMethod == NutritionMatchMethod.Admin || profile.ReviewedBy != null);
                    if (amountProtected)
                    {
                        summary.Conflicts.Add($"{entry.ExternalId}: reviewed default amount {profile!.DefaultAmountGrams} vs file {amount}");
                    }
                    else
                    {
                        profile ??= Add(db, profiles, productId, nowUtc);
                        profile.DefaultAmountGrams = amount;
                        profile.UpdatedAt = nowUtc;
                        changed = true;
                    }
                }

                if (entry.PortionGramsPerServing is { } portion && (profile is null || profile.PortionGramsPerServing != portion))
                {
                    var portionProtected = profile is { PortionGramsPerServing: not null } && (profile.MatchStatus == NutritionMatchStatus.Confirmed || profile.MatchMethod == NutritionMatchMethod.Admin || profile.ReviewedBy != null);
                    if (portionProtected)
                    {
                        summary.Conflicts.Add($"{entry.ExternalId}: reviewed portion per serving {profile!.PortionGramsPerServing} vs file {portion}");
                    }
                    else
                    {
                        profile ??= Add(db, profiles, productId, nowUtc);
                        profile.PortionGramsPerServing = portion;
                        profile.UpdatedAt = nowUtc;
                        changed = true;
                    }
                }

                if (entry.YieldGroup is not null)
                {
                    if (!Enum.TryParse<YieldGroup>(entry.YieldGroup, out var group) || !Enum.IsDefined(group) || !Enum.TryParse<LabelSource>(entry.YieldGroupSource, out var groupSource))
                    {
                        summary.Unknown.Add($"yield group {entry.YieldGroup} of {entry.ExternalId}");
                    }
                    else
                    {
                        LabelConfidence? groupConfidence = Enum.TryParse<LabelConfidence>(entry.YieldGroupConfidence, out var parsed) ? parsed : null;
                        var current = new Label<YieldGroup>(profile?.YieldGroup, profile?.YieldGroupSource, profile?.YieldGroupConfidence);
                        var incoming = Label<YieldGroup>.Of(group, groupSource, groupConfidence);
                        var next = LabelPolicy.AfterImport(current, incoming);
                        if (next != current)
                        {
                            profile ??= Add(db, profiles, productId, nowUtc);
                            profile.YieldGroup = next.Value;
                            profile.YieldGroupSource = next.Source;
                            profile.YieldGroupConfidence = next.Confidence;
                            profile.UpdatedAt = nowUtc;
                            changed = true;
                        }
                        else if (current.Source == LabelSource.Admin && current.Value != group)
                        {
                            summary.Conflicts.Add($"{entry.ExternalId}: Admin yield group {current.Value} vs file {group}");
                        }
                    }
                }

                foreach (var w in entry.UnitWeights ?? [])
                {
                    if (!Enum.TryParse<Unit>(w.Unit, out var unit) || !Enum.TryParse<UnitWeightSource>(w.Source, out var source) || !Enum.TryParse<UnitWeightStatus>(w.Status, out var wStatus))
                    {
                        summary.Unknown.Add($"unit weight {w.Unit} of {entry.ExternalId}");
                        continue;
                    }

                    weights.TryGetValue((productId, unit), out var current);
                    if (current is not null && current.GramsPerUnit == w.GramsPerUnit && current.Source == source && current.Status == wStatus)
                    {
                        continue;
                    }

                    if (current is not null && (current.Status == UnitWeightStatus.Confirmed || current.Source == UnitWeightSource.Admin) && current.GramsPerUnit != w.GramsPerUnit)
                    {
                        summary.Conflicts.Add($"{entry.ExternalId}: {unit} {current.GramsPerUnit} g vs file {w.GramsPerUnit} g");
                        continue;
                    }

                    if (current is null)
                    {
                        current = new ProductUnitWeight { ProductId = productId, Unit = unit };
                        db.ProductUnitWeights.Add(current);
                        weights[(productId, unit)] = current;
                    }

                    current.GramsPerUnit = w.GramsPerUnit;
                    current.Source = source;
                    current.Status = wStatus;
                    current.FoodPortionId = null;
                    summary.WeightsApplied++;
                    changed = true;
                }

                if (changed)
                {
                    summary.Applied++;
                }
                else
                {
                    summary.Unchanged++;
                }
            }

            if (dryRun)
            {
                db.ChangeTracker.Clear();
            }
            else if (db.ChangeTracker.HasChanges())
            {
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }
        }

        return summary;
    }

    private static ProductNutritionProfile Add(FridgeForkDbContext db, Dictionary<Guid, ProductNutritionProfile> profiles, Guid productId, DateTime now)
    {
        var row = new ProductNutritionProfile { ProductId = productId, UpdatedAt = now };
        db.ProductNutritionProfiles.Add(row);
        profiles[productId] = row;
        return row;
    }

    public static async Task WriteFileAsync(string path, NutritionMappingFile file, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllBytesAsync(path, Serialize(file), ct);
    }

    public static async Task<NutritionMappingFile> ReadFileAsync(string path, CancellationToken ct) =>
        Deserialize(await File.ReadAllBytesAsync(path, ct));
}
