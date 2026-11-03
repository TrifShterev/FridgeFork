using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Infrastructure.Ai;

/// <summary>
/// An overall deadline for one logical AI call (all models, retries and delays), for the user-facing path that runs inside a
/// user's HTTP request. When the deadline passes, the call fails with <see cref="AiClientException"/>, which the user-recipe
/// translator reports as Failed (the recipe is saved with its translation missing). A cancellation of the caller's own token
/// is not a timeout: it propagates as <see cref="OperationCanceledException"/>.
/// </summary>
internal static class AiCallBudget
{
    /// <summary>True for the tasks that run inside a user's HTTP request and get the tighter budget.</summary>
    public static bool IsUserFacing(AiTask task) => task == AiTask.TranslateUserRecipe;

    public static async Task<AiJsonResponse> RunAsync(
        TimeSpan total,
        string provider,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<AiJsonResponse>> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(total);
        try
        {
            return await run(deadline.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new AiClientException($"The {provider} request exceeded its {total.TotalSeconds:0} s time budget.", ex);
        }
    }
}
