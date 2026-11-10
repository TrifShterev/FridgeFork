using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Infrastructure.Ai;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// The client-level fallback (<see cref="AiModelFallback.RunAsync"/>): which failures move a call to the fallback model, which
/// do not, and that an answer from the fallback model is flagged <see cref="AiJsonResponse.FromFallback"/>.
/// </summary>
public sealed class AiModelFallbackTests
{
    private const string Primary = "google/gemma-4-31b-it";
    private const string Fallback = "openai/gpt-6-luna-pro";

    private static readonly AiSchema Schema = AiResponseSchemas.RecipePhotoPicks(1);
    private static readonly AiUsage Usage = new(1, 10, 5);

    private static string ValidAnswer => AiJson.Serialize(new RecipePhotoOutputPayload([new RecipePhotoPickPayload("r1", "pizza-a")]));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Answers each model from a table and records the model of every call.</summary>
    private static Func<string, CancellationToken, Task<AiJsonResponse>> Sender(
        List<string> calls,
        Func<string, AiJsonResponse> answer) =>
        (model, _) =>
        {
            calls.Add(model);
            return Task.FromResult(answer(model));
        };

    private static Task<AiJsonResponse> RunAsync(string? fallback, List<string> calls, Func<string, AiJsonResponse> answer) =>
        AiModelFallback.RunAsync(NullLogger.Instance, AiTask.PickRecipePhoto, Primary, fallback, Schema, Sender(calls, answer), Token);

    [Fact]
    public async Task AValidPrimaryAnswer_IsReturnedAsIs_WithoutAFallbackCall()
    {
        var calls = new List<string>();

        var response = await RunAsync(Fallback, calls, _ => new AiJsonResponse(ValidAnswer, AiFinishReason.Completed, Usage));

        calls.ShouldBe([Primary]);
        response.FromFallback.ShouldBeFalse();
    }

    [Fact]
    public async Task AProviderError_OnThePrimary_IsAnsweredByTheFallback_AndFlaggedFromFallback()
    {
        var calls = new List<string>();

        var response = await RunAsync(Fallback, calls, model => model == Primary
            ? throw new AiClientException("HTTP 503") { StatusCode = 503 }
            : new AiJsonResponse(ValidAnswer, AiFinishReason.Completed, Usage));

        calls.ShouldBe([Primary, Fallback]);
        response.FromFallback.ShouldBeTrue();
        response.Json.ShouldBe(ValidAnswer);
    }

    [Fact]
    public async Task ASchemaInvalidPrimaryAnswer_IsRetriedOnTheFallback_AndFlaggedFromFallback()
    {
        var calls = new List<string>();

        var response = await RunAsync(Fallback, calls, model => model == Primary
            ? new AiJsonResponse("{\"nope\":1}", AiFinishReason.Completed, Usage)
            : new AiJsonResponse(ValidAnswer, AiFinishReason.Completed, Usage));

        calls.ShouldBe([Primary, Fallback]);
        response.FromFallback.ShouldBeTrue();
    }

    [Fact]
    public async Task AFailedFallbackAnswer_IsReturnedFlaggedFromFallback_AndNotRetriedAgain()
    {
        var calls = new List<string>();

        var response = await RunAsync(Fallback, calls, model => model == Primary
            ? new AiJsonResponse("{\"nope\":1}", AiFinishReason.Completed, Usage)
            : new AiJsonResponse("{\"still\":\"wrong\"}", AiFinishReason.Completed, Usage));

        calls.ShouldBe([Primary, Fallback]);
        response.FromFallback.ShouldBeTrue();
    }

    [Fact]
    public async Task ATruncatedPrimaryAnswer_IsNotFellBack_TheCallerDecides()
    {
        // Truncated and blocked answers are the picker's decision (it retries once itself), not the client's.
        var calls = new List<string>();

        var response = await RunAsync(Fallback, calls, _ => new AiJsonResponse(string.Empty, AiFinishReason.Truncated, Usage));

        calls.ShouldBe([Primary]);
        response.FinishReason.ShouldBe(AiFinishReason.Truncated);
        response.FromFallback.ShouldBeFalse();
    }

    [Fact]
    public async Task AnUnauthorizedPrimary_IsNotFellBack_AndPropagates()
    {
        var calls = new List<string>();

        var ex = await Should.ThrowAsync<AiClientException>(() => RunAsync(Fallback, calls, _ => throw new AiClientException("HTTP 401") { StatusCode = 401 }));

        ex.StatusCode.ShouldBe(401);
        calls.ShouldBe([Primary]);
    }

    [Fact]
    public async Task AUsedUpBudget_IsNotFellBack_AndPropagates()
    {
        var calls = new List<string>();

        await Should.ThrowAsync<AiBudgetExceededException>(() => RunAsync(Fallback, calls, _ => throw new AiBudgetExceededException("Daily budget used up.")));

        calls.ShouldBe([Primary]);
    }

    [Fact]
    public async Task WithNoFallbackModel_AFailedPrimary_PropagatesFromOneCall()
    {
        var calls = new List<string>();

        await Should.ThrowAsync<AiClientException>(() => RunAsync(null, calls, _ => throw new AiClientException("HTTP 503") { StatusCode = 503 }));

        calls.ShouldBe([Primary]);
    }

    [Fact]
    public async Task WhenTheFallbackEqualsThePrimary_ThereIsNoSecondCall()
    {
        var calls = new List<string>();

        var response = await RunAsync(Primary, calls, _ => new AiJsonResponse("{\"nope\":1}", AiFinishReason.Completed, Usage));

        calls.ShouldBe([Primary]);
        response.FromFallback.ShouldBeFalse();
    }
}
