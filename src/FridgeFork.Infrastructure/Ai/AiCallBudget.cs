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
    // OpenRouter: the deadline comes from the route (AiRoute.OverallBudget); only user-facing features have one.
    // The legacy Gemini client keeps using the task check below with its own options.

    /// <summary>True for the tasks that run inside a user's HTTP request (the legacy Gemini client uses it).</summary>
    public static bool IsUserFacing(AiTask task) => task is AiTask.TranslateUserRecipe or AiTask.DetectFridgeProducts;

    /// <summary>The options' total deadline of a user-facing task. The OpenRouter clients read it from the route instead (the same value after seeding); kept as a reference for the defaults.</summary>
    public static TimeSpan TotalFor(AiTask task, OpenRouterOptions router) =>
        task == AiTask.DetectFridgeProducts ? router.Vision.TotalTimeout : router.UserRecipe.TotalTimeout;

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
