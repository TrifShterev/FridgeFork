using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;

namespace FridgeFork.Application.Tests.Translation;

internal static class AiTestDoubles
{
    public static AiJsonResponse Completed(string json, AiUsage? usage = null) =>
        new(json, AiFinishReason.Completed, usage ?? new AiUsage(1, 10, 5));
}

/// <summary>An <see cref="IStructuredAiClient"/> test double: records every request and answers from a delegate.</summary>
internal sealed class ScriptedAiClient(Func<AiJsonRequest, int, AiJsonResponse> handler) : IStructuredAiClient
{
    public List<AiJsonRequest> Requests { get; } = [];

    public Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        return Task.FromResult(handler(request, Requests.Count));
    }
}
