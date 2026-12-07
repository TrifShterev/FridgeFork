using System.Text;
using FridgeFork.Application.Translation.Ai.Routing;
using FridgeFork.Domain.Ai;
using FridgeFork.Domain.Moderation;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

public sealed class AiConfigStore(FridgeForkDbContext db, TimeProvider time) : IAiConfigStore
{
    public async Task<AiConfigSnapshot?> LoadAsync(CancellationToken cancellationToken = default)
    {
        var settings = await db.AiSettings.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (settings is null)
        {
            return null;
        }

        var models = await db.AiModels.AsNoTracking().OrderBy(m => m.Slug).ToListAsync(cancellationToken);
        var routes = await db.AiFeatureRoutes.AsNoTracking().OrderBy(r => r.FeatureKey).ToListAsync(cancellationToken);
        return new AiConfigSnapshot(
            AiConfigMapper.ToConfig(settings),
            models.Select(AiConfigMapper.ToConfig).ToList(),
            routes.Select(AiConfigMapper.ToConfig).ToList(),
            settings.ConfigVersion,
            settings.SeededAt,
            settings.UpdatedAt);
    }

    // The SQL Server retrying execution strategy forbids user transactions outside Execute, so every write runs as one retriable unit.
    private Task<T> RunAsync<T>(Func<Task<T>> op, CancellationToken ct) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            return await op();
        });

    public Task<bool> SeedIfEmptyAsync(AiConfigSnapshot seed, CancellationToken cancellationToken = default) =>
        RunAsync(() => SeedIfEmptyCoreAsync(seed, cancellationToken), cancellationToken);

    public Task<AiStoreResult<AiModelConfig>> AddModelAsync(AiModelCreate model, AiAuditEntry? audit, CancellationToken cancellationToken = default) =>
        RunAsync(() => AddModelCoreAsync(model, audit, cancellationToken), cancellationToken);

    public Task<AiStoreResult<AiModelConfig>> UpdateModelAsync(
        Guid modelId, AiModelUpdate update, byte[]? expectedRowVersion, AiAuditEntry? audit, CancellationToken cancellationToken = default) =>
        RunAsync(() => UpdateModelCoreAsync(modelId, update, expectedRowVersion, audit, cancellationToken), cancellationToken);

    public Task<AiStoreResult<bool>> RemoveModelAsync(Guid modelId, AiAuditEntry? audit, CancellationToken cancellationToken = default) =>
        RunAsync(() => RemoveModelCoreAsync(modelId, audit, cancellationToken), cancellationToken);

    public Task<AiStoreResult<AiFeatureRouteConfig>> UpdateRouteAsync(
        string featureKey, AiRouteUpdate update, byte[] expectedRowVersion, AiAuditEntry? audit, CancellationToken cancellationToken = default) =>
        RunAsync(() => UpdateRouteCoreAsync(featureKey, update, expectedRowVersion, audit, cancellationToken), cancellationToken);

    public Task<AiStoreResult<AiGlobalSettings>> UpdateSettingsAsync(AiSettingsUpdate update, AiAuditEntry? audit, CancellationToken cancellationToken = default) =>
        RunAsync(() => UpdateSettingsCoreAsync(update, audit, cancellationToken), cancellationToken);

    public async Task<long?> GetConfigVersionAsync(CancellationToken cancellationToken = default)
    {
        var versions = await db.AiSettings.AsNoTracking().Select(s => (long?)s.ConfigVersion).ToListAsync(cancellationToken);
        return versions.Count == 0 ? null : versions[0];
    }

    private async Task<bool> SeedIfEmptyCoreAsync(AiConfigSnapshot seed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seed);
        if (await db.AiSettings.AnyAsync(cancellationToken))
        {
            return false;
        }

        var s = seed.Settings;
        var models = seed.Models.ToDictionary(m => m.Id);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            db.AiSettings.Add(new AiSettings
            {
                AiEnabled = s.AiEnabled,
                RequestsPerMinute = s.RequestsPerMinute,
                MaxRequestsPerDay = s.MaxRequestsPerDay,
                MaxRetryAttempts = s.MaxRetryAttempts,
                RetryBaseDelay = s.RetryBaseDelay,
                MaxRetryDelay = s.MaxRetryDelay,
                AttemptTimeout = s.AttemptTimeout,
                TotalTimeout = s.TotalTimeout,
                Temperature = s.Temperature,
                MaxOutputTokens = s.MaxOutputTokens,
                BulkMaxOutputTokens = s.BulkMaxOutputTokens,
                StructuredOutputs = s.StructuredOutputs,
                ConfigVersion = 1,
                SeededAt = seed.SeededAt,
                UpdatedAt = seed.UpdatedAt,
            });
            db.AiModels.AddRange(seed.Models.Select(AiConfigMapper.ToEntity));
            db.AiFeatureRoutes.AddRange(seed.Routes.Select(AiConfigMapper.ToEntity));
            db.AuditLogs.Add(new AuditLog
            {
                Action = "ai.config.seeded",
                TargetType = "AiConfig",
                At = time.GetUtcNow().UtcDateTime,
                DetailsJson = Truncate(Summary(seed, models)),
            });
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.UniqueConstraintViolation or SqlErrors.UniqueIndexViolation)
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public Task<int> AddMissingRoutesAsync(IReadOnlyList<AiFeatureRouteConfig> routes, CancellationToken cancellationToken = default) =>
        RunAsync(() => AddMissingRoutesCoreAsync(routes, cancellationToken), cancellationToken);

    private async Task<int> AddMissingRoutesCoreAsync(IReadOnlyList<AiFeatureRouteConfig> routes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(routes);
        if (routes.Count == 0)
        {
            return 0;
        }

        // Not seeded yet: the seeder creates every route, so write nothing.
        if (!await db.AiSettings.AnyAsync(cancellationToken))
        {
            return 0;
        }

        var existing = await db.AiFeatureRoutes.AsNoTracking().Select(r => r.FeatureKey).ToListAsync(cancellationToken);
        var modelIds = (await db.AiModels.AsNoTracking().Select(m => m.Id).ToListAsync(cancellationToken)).ToHashSet();
        var missing = routes.Where(r => !existing.Contains(r.FeatureKey, StringComparer.Ordinal)
                && modelIds.Contains(r.PrimaryModelId) && (r.FallbackModelId is null || modelIds.Contains(r.FallbackModelId.Value)))
            .GroupBy(r => r.FeatureKey, StringComparer.Ordinal).Select(g => g.First()).ToList();
        if (missing.Count == 0)
        {
            return 0;
        }

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            db.AiFeatureRoutes.AddRange(missing.Select(AiConfigMapper.ToEntity));
            db.AuditLogs.Add(new AuditLog
            {
                Action = "ai.config.routes-added",
                TargetType = "AiConfig",
                At = time.GetUtcNow().UtcDateTime,
                DetailsJson = Truncate(System.Text.Json.JsonSerializer.Serialize(missing.Select(r => r.FeatureKey))),
            });
            await db.SaveChangesAsync(cancellationToken);
            if (!await BumpVersionAsync(cancellationToken))
            {
                // No settings row: nothing is seeded yet, so the seeder will create these routes.
                await tx.RollbackAsync(cancellationToken);
                db.ChangeTracker.Clear();
                return 0;
            }

            await tx.CommitAsync(cancellationToken);
            return missing.Count;
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.UniqueConstraintViolation or SqlErrors.UniqueIndexViolation)
        {
            // Another instance added them first.
            db.ChangeTracker.Clear();
            return 0;
        }
    }

    private static string Summary(AiConfigSnapshot seed, Dictionary<Guid, AiModelConfig> models)
    {
        var sb = new StringBuilder("{\"routes\":{");
        var first = true;
        foreach (var r in seed.Routes)
        {
            var p = models.TryGetValue(r.PrimaryModelId, out var pm) ? pm.Slug : "?";
            var f = r.FallbackModelId is { } fid && models.TryGetValue(fid, out var fm) ? fm.Slug : null;
            if (!first)
            {
                sb.Append(',');
            }

            first = false;
            sb.Append(System.Text.Json.JsonSerializer.Serialize(r.FeatureKey)).Append(':')
              .Append(System.Text.Json.JsonSerializer.Serialize(f is null ? p : p + " / " + f));
        }

        return sb.Append("}}").ToString();
    }

    private static string? Truncate(string? s) => s is { Length: > 4000 } ? s[..4000] : s;

    private void Audit(AiAuditEntry? audit)
    {
        if (audit is null)
        {
            return;
        }

        db.AuditLogs.Add(new AuditLog
        {
            ActorId = audit.ActorId,
            Action = audit.Action,
            TargetType = audit.TargetType,
            TargetId = audit.TargetId,
            Ip = audit.Ip,
            At = time.GetUtcNow().UtcDateTime,
            DetailsJson = Truncate(audit.DetailsJson),
        });
    }

    private async Task<bool> BumpVersionAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var rows = await db.AiSettings.Where(s => s.Id == AiSettings.SingletonId)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.ConfigVersion, s => s.ConfigVersion + 1).SetProperty(s => s.UpdatedAt, now), ct);
        return rows > 0;
    }

    private Task<bool> IsUsedAsync(Guid modelId, CancellationToken ct) =>
        db.AiFeatureRoutes.AnyAsync(r => r.PrimaryModelId == modelId || r.FallbackModelId == modelId, ct);

    private async Task<AiStoreResult<AiModelConfig>> AddModelCoreAsync(AiModelCreate model, AiAuditEntry? audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (await db.AiModels.AnyAsync(m => m.Slug == model.Slug, cancellationToken))
        {
            return AiStoreResult<AiModelConfig>.Fail(AiStoreStatus.Duplicate);
        }

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            var entity = new AiModel
            {
                Id = Guid.NewGuid(),
                Provider = model.Provider,
                Slug = model.Slug,
                DisplayName = model.DisplayName,
                Enabled = model.Enabled,
                Source = AiModelSource.Added,
                ContextLength = model.ContextLength,
                InputModalitiesJson = AiConfigMapper.ToJson(model.InputModalities),
                SupportedParametersJson = AiConfigMapper.ToJson(model.SupportedParameters),
                PromptPricePerMillionUsd = model.PromptPricePerMillionUsd,
                CompletionPricePerMillionUsd = model.CompletionPricePerMillionUsd,
                ImagePriceUsd = model.ImagePriceUsd,
                RequestPriceUsd = model.RequestPriceUsd,
                BatchCapable = model.BatchCapable,
                SendsTemperature = model.SendsTemperature,
                DisableReasoning = model.DisableReasoning,
                CreatedAt = time.GetUtcNow(),
            };
            db.AiModels.Add(entity);
            Audit(audit);
            await db.SaveChangesAsync(cancellationToken);
            await BumpVersionAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return AiStoreResult<AiModelConfig>.Ok(AiConfigMapper.ToConfig(entity));
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) is SqlErrors.UniqueConstraintViolation or SqlErrors.UniqueIndexViolation)
        {
            db.ChangeTracker.Clear();
            return AiStoreResult<AiModelConfig>.Fail(AiStoreStatus.Duplicate);
        }
    }

    private async Task<AiStoreResult<AiModelConfig>> UpdateModelCoreAsync(
        Guid modelId, AiModelUpdate update, byte[]? expectedRowVersion, AiAuditEntry? audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var entity = await db.AiModels.FirstOrDefaultAsync(m => m.Id == modelId, cancellationToken);
        if (entity is null)
        {
            return AiStoreResult<AiModelConfig>.Fail(AiStoreStatus.NotFound);
        }

        if (expectedRowVersion is not null)
        {
            if (!entity.RowVersion.AsSpan().SequenceEqual(expectedRowVersion))
            {
                return AiStoreResult<AiModelConfig>.Fail(AiStoreStatus.Conflict);
            }

            db.Entry(entity).Property(m => m.RowVersion).OriginalValue = expectedRowVersion;
        }

        if (update.Enabled == false && entity.Enabled && await IsUsedAsync(modelId, cancellationToken))
        {
            return AiStoreResult<AiModelConfig>.Fail(AiStoreStatus.InUse);
        }

        if (update.DisplayName is not null) { entity.DisplayName = update.DisplayName; }
        if (update.Enabled is { } en) { entity.Enabled = en; }
        if (update.ContextLength is { } cl) { entity.ContextLength = cl; }
        if (update.InputModalities is not null) { entity.InputModalitiesJson = AiConfigMapper.ToJson(update.InputModalities); }
        if (update.SupportedParameters is not null) { entity.SupportedParametersJson = AiConfigMapper.ToJson(update.SupportedParameters); }
        if (update.PromptPricePerMillionUsd is { } pp) { entity.PromptPricePerMillionUsd = pp; }
        if (update.CompletionPricePerMillionUsd is { } cp) { entity.CompletionPricePerMillionUsd = cp; }
        if (update.ImagePriceUsd is { } ip) { entity.ImagePriceUsd = ip; }
        if (update.RequestPriceUsd is { } rp) { entity.RequestPriceUsd = rp; }
        if (update.BatchCapable is { } bc) { entity.BatchCapable = bc; }
        if (update.SendsTemperature is { } st) { entity.SendsTemperature = st; }
        if (update.DisableReasoning is { } dr) { entity.DisableReasoning = dr; }
        if (update.Refreshed) { entity.RefreshedAt = time.GetUtcNow(); }

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            Audit(audit);
            await db.SaveChangesAsync(cancellationToken);
            await BumpVersionAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return AiStoreResult<AiModelConfig>.Ok(AiConfigMapper.ToConfig(entity));
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return AiStoreResult<AiModelConfig>.Fail(AiStoreStatus.Conflict);
        }
    }

    private async Task<AiStoreResult<bool>> RemoveModelCoreAsync(Guid modelId, AiAuditEntry? audit, CancellationToken cancellationToken = default)
    {
        var entity = await db.AiModels.FirstOrDefaultAsync(m => m.Id == modelId, cancellationToken);
        if (entity is null)
        {
            return AiStoreResult<bool>.Fail(AiStoreStatus.NotFound);
        }

        if (await IsUsedAsync(modelId, cancellationToken))
        {
            return AiStoreResult<bool>.Fail(AiStoreStatus.InUse);
        }

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            db.AiModels.Remove(entity);
            Audit(audit);
            await db.SaveChangesAsync(cancellationToken);
            await BumpVersionAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return AiStoreResult<bool>.Ok(true);
        }
        catch (DbUpdateException ex) when (SqlErrors.Number(ex) == SqlErrors.ForeignKeyViolation)
        {
            // A route started using the model between the check and the delete.
            db.ChangeTracker.Clear();
            return AiStoreResult<bool>.Fail(AiStoreStatus.InUse);
        }
    }

    private async Task<AiStoreResult<AiFeatureRouteConfig>> UpdateRouteCoreAsync(
        string featureKey, AiRouteUpdate update, byte[] expectedRowVersion, AiAuditEntry? audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(expectedRowVersion);
        var entity = await db.AiFeatureRoutes.FirstOrDefaultAsync(r => r.FeatureKey == featureKey, cancellationToken);
        if (entity is null)
        {
            return AiStoreResult<AiFeatureRouteConfig>.Fail(AiStoreStatus.NotFound);
        }

        if (!entity.RowVersion.AsSpan().SequenceEqual(expectedRowVersion))
        {
            return AiStoreResult<AiFeatureRouteConfig>.Fail(AiStoreStatus.Conflict);
        }

        db.Entry(entity).Property(r => r.RowVersion).OriginalValue = expectedRowVersion;

        var ids = new List<Guid> { update.PrimaryModelId };
        if (update.FallbackModelId is { } fb)
        {
            ids.Add(fb);
        }

        var found = await db.AiModels.CountAsync(m => ids.Contains(m.Id), cancellationToken);
        if (found != ids.Distinct().Count())
        {
            return AiStoreResult<AiFeatureRouteConfig>.Fail(AiStoreStatus.NotFound);
        }

        if (entity.PrimaryModelId != update.PrimaryModelId || entity.FallbackModelId != update.FallbackModelId)
        {
            entity.Existing = false;
        }

        entity.Enabled = update.Enabled;
        entity.PrimaryModelId = update.PrimaryModelId;
        entity.FallbackModelId = update.FallbackModelId;
        entity.AttemptTimeout = update.AttemptTimeout;
        entity.TotalTimeout = update.TotalTimeout;
        entity.MaxRetries = update.MaxRetries;
        entity.TransientRetries = update.TransientRetries;
        entity.Temperature = update.Temperature;
        entity.MaxOutputTokens = update.MaxOutputTokens;
        entity.StructuredOutputs = update.StructuredOutputs;
        entity.ImageFirst = update.ImageFirst;
        entity.DataCollectionDeny = update.DataCollectionDeny;
        entity.UpdatedAt = time.GetUtcNow();
        entity.UpdatedBy = update.ActorId;

        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
            Audit(audit);
            await db.SaveChangesAsync(cancellationToken);
            await BumpVersionAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
            return AiStoreResult<AiFeatureRouteConfig>.Ok(AiConfigMapper.ToConfig(entity));
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ChangeTracker.Clear();
            return AiStoreResult<AiFeatureRouteConfig>.Fail(AiStoreStatus.Conflict);
        }
    }

    private async Task<AiStoreResult<AiGlobalSettings>> UpdateSettingsCoreAsync(
        AiSettingsUpdate update, AiAuditEntry? audit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        var s = update.Settings;
        var now = time.GetUtcNow();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        var rows = await db.AiSettings.Where(x => x.Id == AiSettings.SingletonId).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.AiEnabled, s.AiEnabled)
            .SetProperty(x => x.RequestsPerMinute, s.RequestsPerMinute)
            .SetProperty(x => x.MaxRequestsPerDay, s.MaxRequestsPerDay)
            .SetProperty(x => x.MaxRetryAttempts, s.MaxRetryAttempts)
            .SetProperty(x => x.RetryBaseDelay, s.RetryBaseDelay)
            .SetProperty(x => x.MaxRetryDelay, s.MaxRetryDelay)
            .SetProperty(x => x.AttemptTimeout, s.AttemptTimeout)
            .SetProperty(x => x.TotalTimeout, s.TotalTimeout)
            .SetProperty(x => x.Temperature, s.Temperature)
            .SetProperty(x => x.MaxOutputTokens, s.MaxOutputTokens)
            .SetProperty(x => x.BulkMaxOutputTokens, s.BulkMaxOutputTokens)
            .SetProperty(x => x.StructuredOutputs, s.StructuredOutputs)
            .SetProperty(x => x.ConfigVersion, x => x.ConfigVersion + 1)
            .SetProperty(x => x.UpdatedAt, now)
            .SetProperty(x => x.UpdatedBy, update.ActorId), cancellationToken);
        if (rows == 0)
        {
            return AiStoreResult<AiGlobalSettings>.Fail(AiStoreStatus.NotFound);
        }

        if (audit is not null)
        {
            Audit(audit);
            await db.SaveChangesAsync(cancellationToken);
        }

        await tx.CommitAsync(cancellationToken);
        return AiStoreResult<AiGlobalSettings>.Ok(s);
    }
}
