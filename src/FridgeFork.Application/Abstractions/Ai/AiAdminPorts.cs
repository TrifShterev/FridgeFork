namespace FridgeFork.Application.Abstractions.Ai;

/// <summary>
/// Which AI provider this deployment runs (<c>Ai:Provider</c>) and whether its API key is configured. The key itself is never
/// exposed: it stays in user-secrets, environment variables or Container Apps secrets. Implemented by the composition root
/// (it reads the AI options); no network or database call.
/// </summary>
public interface IAiProviderStatus
{
    AiProviderInfo Get();
}

/// <summary>The provider banner of SuperAdmin → AI Management.</summary>
/// <param name="Provider"><c>Fake</c> (no real calls), <c>OpenRouter</c> or <c>Gemini</c> (legacy).</param>
/// <param name="ApiKeyConfigured">True when the provider's API key is set (for <c>Fake</c>: whether an OpenRouter key is set at all).</param>
/// <param name="RealCalls">True when AI calls reach a real provider (<c>OpenRouter</c> or <c>Gemini</c>).</param>
public sealed record AiProviderInfo(string Provider, bool ApiKeyConfigured, bool RealCalls);

/// <summary>
/// Deletes old <c>AiCallLogs</c> rows (no personal data; kept 400 days). Implemented by domain-data with a bounded
/// <c>ExecuteDelete</c>. Optional: until it is registered the retention job skips its run.
/// </summary>
public interface IAiCallLogRetention
{
    /// <summary>Deletes at most <paramref name="maxRows"/> rows with <c>CreatedAt</c> before <paramref name="cutoff"/> (oldest first); returns how many were deleted.</summary>
    Task<int> DeleteOlderThanAsync(DateTimeOffset cutoff, int maxRows, CancellationToken cancellationToken = default);
}
