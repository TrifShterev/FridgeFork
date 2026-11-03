using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using FridgeFork.Application.Abstractions.Persistence;
using FridgeFork.Domain.Common;
using Microsoft.EntityFrameworkCore;

namespace FridgeFork.Infrastructure.Persistence.Stores;

/// <summary>
/// Runs a command in one serializable transaction on a private DbContext (never the request's shared one), inside
/// the provider's execution strategy so transient failures retry the whole unit. EF concurrency failures become
/// <see cref="ConcurrencyConflictException"/>; no EF exception leaves a port.
/// </summary>
internal static class UnitOfWork
{
    public static readonly JsonSerializerOptions Json = CreateJsonOptions();

    public static async Task<T> RunAsync<T>(
        DbContextOptions<FridgeForkDbContext> options,
        Func<FridgeForkDbContext, CancellationToken, Task<T>> work,
        CancellationToken cancellationToken)
    {
        await using var db = new FridgeForkDbContext(options);
        try
        {
            var strategy = db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(
                async token =>
                {
                    // A retried attempt starts from a clean slate: nothing tracked survives the failed one.
                    db.ChangeTracker.Clear();
                    await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                    var result = await work(db, token);
                    await transaction.CommitAsync(token);
                    return result;
                },
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new ConcurrencyConflictException("The resource was changed by someone else.", ex);
        }
    }

    public static string LangCode(Language language) => language.ToString().ToLowerInvariant();

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
