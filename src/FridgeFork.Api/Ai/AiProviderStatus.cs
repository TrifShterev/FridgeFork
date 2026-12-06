using FridgeFork.Application.Abstractions.Ai;
using FridgeFork.Infrastructure.Ai;
using Microsoft.Extensions.Options;

namespace FridgeFork.Api.Ai;

/// <summary>
/// <see cref="IAiProviderStatus"/> from the bound <c>Ai</c> options: the provider name and whether its key is set. The key
/// itself never leaves this class. No network or database call.
/// </summary>
internal sealed class AiProviderStatus(IOptions<AiOptions> options) : IAiProviderStatus
{
    public AiProviderInfo Get()
    {
        var ai = options.Value;
        var openRouterKey = !string.IsNullOrWhiteSpace(ai.OpenRouter?.ApiKey);
        return ai.Provider switch
        {
            AiProvider.OpenRouter => new AiProviderInfo(nameof(AiProvider.OpenRouter), openRouterKey, RealCalls: true),
            AiProvider.Gemini => new AiProviderInfo(nameof(AiProvider.Gemini), !string.IsNullOrWhiteSpace(ai.Gemini?.ApiKey), RealCalls: true),
            _ => new AiProviderInfo(nameof(AiProvider.Fake), openRouterKey, RealCalls: false),
        };
    }
}
