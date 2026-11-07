using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Glossary;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// The photo picker's fallback rules over a stub client that answers each tier (primary, fallback) on its own: a cut-off or
/// unusable primary answer goes once to the fallback, a valid answer with bad, duplicated or missing recipes goes in one
/// follow-up call, and every degraded follow-up keeps what the primary answered. Plus the fake client's switches.
/// </summary>
public sealed class PhotoPickFallbackTests
{
    private static readonly AiUsage Usage = new(1, 10, 5);

    private static readonly Func<AiJsonRequest, AiJsonResponse> NoFallback =
        _ => throw new AiFallbackUnavailableException("No fallback model is configured for this task.");

    /// <summary>Answers the primary tier and the fallback tier from two delegates, and records every call with its tier.</summary>
    private sealed class TierAnsweringClient(Func<AiJsonRequest, AiJsonResponse> primary, Func<AiJsonRequest, AiJsonResponse> fallback)
        : IStructuredAiClient
    {
        public List<AiJsonRequest> Calls { get; } = [];

        public Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default)
        {
            Calls.Add(request);
            var answer = request.Tier == AiModelTier.Fallback ? fallback(request) : primary(request);
            return Task.FromResult(answer);
        }
    }

    private static PhotoPickRequest Req(string recipeRef, params string[] slugs) =>
        new(recipeRef, "Pizza " + recipeRef, "Main", slugs.Select(s => new PhotoCandidate(s, s.Replace('-', ' '))).ToArray());

    /// <summary>r1, r2, r3 and r4, each with the same two candidates.</summary>
    private static List<PhotoPickRequest> Four() =>
        new[] { "r1", "r2", "r3", "r4" }.Select(r => Req(r, "pizza-a", "pizza-b")).ToList();

    private static string Answer(params (string Ref, string Slug)[] picks) =>
        AiJson.Serialize(new RecipePhotoOutputPayload(picks.Select(p => new RecipePhotoPickPayload(p.Ref, p.Slug)).ToArray()));

    private static AiJsonResponse Ok(string json, bool fromFallback = false) =>
        new(json, AiFinishReason.Completed, Usage, fromFallback);

    private static AiJsonResponse Cut(AiFinishReason reason, bool fromFallback = false) =>
        new(string.Empty, reason, Usage, fromFallback);

    private static IReadOnlyList<string> RefsOf(AiJsonRequest request)
    {
        AiJson.TryDeserialize<RecipePhotoInputPayload>(request.UserContent, out var input, out _).ShouldBeTrue();
        return input!.Recipes.Select(r => r.RecipeRef).ToList();
    }

    private static RecipePhotoPicker Picker(IStructuredAiClient client) =>
        new(client, NullLogger<RecipePhotoPicker>.Instance);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ---------------------------------------------------------------- 1. the whole chunk on the fallback model

    [Fact]
    public async Task TruncatedPrimary_IsRetriedOnceOnTheFallback_ForTheSameRecipes()
    {
        var client = new TierAnsweringClient(
            _ => Cut(AiFinishReason.Truncated),
            _ => Ok(Answer(("r1", "pizza-a"), ("r2", "pizza-b"))));
        var batch = new[] { Req("r1", "pizza-a", "pizza-b"), Req("r2", "pizza-a", "pizza-b") };

        var picks = await Picker(client).PickAsync(batch, Token);

        client.Calls.Count.ShouldBe(2);
        client.Calls[0].Tier.ShouldBe(AiModelTier.Primary);
        client.Calls[1].Tier.ShouldBe(AiModelTier.Fallback);
        RefsOf(client.Calls[1]).ShouldBe(RefsOf(client.Calls[0]));
        picks.ShouldBe([new PhotoPick("r1", "pizza-a"), new PhotoPick("r2", "pizza-b")]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task UnusablePrimary_IsRetriedOnTheFallback(int variant)
    {
        // 0: blocked by the provider; 1: a completed answer that is not valid JSON.
        var broken = variant == 0 ? Cut(AiFinishReason.Blocked) : Ok("this is not json");
        var client = new TierAnsweringClient(_ => broken, _ => Ok(Answer(("r1", "pizza-a"))));

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(2);
        client.Calls[1].Tier.ShouldBe(AiModelTier.Fallback);
        picks.ShouldBe([new PhotoPick("r1", "pizza-a")]);
    }

    [Fact]
    public async Task TruncatedThenTruncatedOnTheFallback_Throws()
    {
        var client = new TierAnsweringClient(_ => Cut(AiFinishReason.Truncated), _ => Cut(AiFinishReason.Truncated));

        await Should.ThrowAsync<AiClientException>(() => Picker(client).PickAsync([Req("r1", "pizza-a")], Token));

        client.Calls.Count.ShouldBe(2);
    }

    [Fact]
    public async Task TruncatedPrimary_WithNoFallbackModel_Throws()
    {
        var client = new TierAnsweringClient(_ => Cut(AiFinishReason.Truncated), NoFallback);

        await Should.ThrowAsync<AiClientException>(() => Picker(client).PickAsync([Req("r1", "pizza-a")], Token));

        client.Calls.Count.ShouldBe(2);
        client.Calls[1].Tier.ShouldBe(AiModelTier.Fallback);
    }

    [Fact]
    public async Task OtherWithAnEmptyBody_Throws_WithoutASecondCall()
    {
        var client = new TierAnsweringClient(_ => new AiJsonResponse(string.Empty, AiFinishReason.Other, Usage), NoFallback);

        await Should.ThrowAsync<AiClientException>(() => Picker(client).PickAsync([Req("r1", "pizza-a")], Token));

        client.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AnUnusableAnswerThatAlreadyCameFromTheFallback_Throws_WithNoFurtherCall()
    {
        var client = new TierAnsweringClient(_ => Cut(AiFinishReason.Truncated, fromFallback: true), _ => Ok(Answer(("r1", "pizza-a"))));

        await Should.ThrowAsync<AiClientException>(() => Picker(client).PickAsync([Req("r1", "pizza-a")], Token));

        client.Calls.Count.ShouldBe(1);
    }

    [Fact]
    public async Task AProviderError_OnThePrimary_IsNotAnswerFailure_AndPropagates()
    {
        var client = new TierAnsweringClient(_ => throw new AiClientException("HTTP 503") { StatusCode = 503 }, NoFallback);

        var ex = await Should.ThrowAsync<AiClientException>(() => Picker(client).PickAsync([Req("r1", "pizza-a")], Token));

        ex.StatusCode.ShouldBe(503);
        client.Calls.Count.ShouldBe(1);
    }

    // ---------------------------------------------------------------- 2. a valid answer with bad, duplicated or missing recipes

    [Fact]
    public async Task MixedValidAndOutOfList_OneFollowUp_WithOnlyTheBadRecipes()
    {
        // r1 is fine, r2 is outside its candidates, r3 has no entry at all.
        var client = new TierAnsweringClient(
            _ => Ok(Answer(("r1", "pizza-a"), ("r2", "not-in-list"))),
            _ => Ok(Answer(("r2", "pizza-b"), ("r3", "pizza-a"))));
        var batch = new[] { Req("r1", "pizza-a", "pizza-b"), Req("r2", "pizza-a", "pizza-b"), Req("r3", "pizza-a", "pizza-b") };

        var picks = await Picker(client).PickAsync(batch, Token);

        client.Calls.Count.ShouldBe(2);
        client.Calls[1].Tier.ShouldBe(AiModelTier.Fallback);
        RefsOf(client.Calls[1]).ShouldBe(["r2", "r3"]);
        picks.ShouldBe([new PhotoPick("r1", "pizza-a"), new PhotoPick("r2", "pizza-b"), new PhotoPick("r3", "pizza-a")]);
    }

    [Fact]
    public async Task AValidEmptySlug_IsANoMatchDecision_AndIsNotRetried()
    {
        var client = new TierAnsweringClient(_ => Ok(Answer(("r1", ""))), NoFallback);

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a")], Token);

        client.Calls.Count.ShouldBe(1);
        picks.ShouldBe([new PhotoPick("r1", null)]);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("Pizza-A")]
    [InlineData("pizza a")]
    [InlineData("pizza\u0001a")]
    [InlineData("pizza-z")]
    public async Task MalformedOrWrongSlugs_TriggerTheFollowUp_ForThatRecipe(string slug)
    {
        var client = new TierAnsweringClient(
            _ => Ok(Answer(("r1", slug))),
            _ => Ok(Answer(("r1", "pizza-b"))));

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(2);
        RefsOf(client.Calls[1]).ShouldBe(["r1"]);
        picks.ShouldBe([new PhotoPick("r1", "pizza-b")]);
    }

    [Fact]
    public async Task ASlugOver150Characters_TriggersTheFollowUp()
    {
        var tooLong = new string('a', 151);
        var client = new TierAnsweringClient(_ => Ok(Answer(("r1", tooLong))), _ => Ok(Answer(("r1", "pizza-b"))));

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(2);
        picks.ShouldBe([new PhotoPick("r1", "pizza-b")]);
    }

    [Fact]
    public async Task ADuplicateEntry_EvenAnIdenticalOne_TriggersTheFollowUp()
    {
        var client = new TierAnsweringClient(
            _ => Ok(Answer(("r1", "pizza-a"), ("r1", "pizza-a"))),
            _ => Ok(Answer(("r1", "pizza-b"))));

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(2);
        RefsOf(client.Calls[1]).ShouldBe(["r1"]);
        picks.ShouldBe([new PhotoPick("r1", "pizza-b")]);
    }

    [Fact]
    public async Task AMissingRecipe_TriggersTheFollowUp_AndStaysUndecidedIfStillMissing()
    {
        var client = new TierAnsweringClient(_ => Ok(Answer()), _ => Ok(Answer(("r1", "pizza-a"))));

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b"), Req("r2", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(2);
        RefsOf(client.Calls[1]).ShouldBe(["r1", "r2"]);
        picks.ShouldBe([new PhotoPick("r1", "pizza-a")]);
    }

    [Fact]
    public async Task AFollowUpThatIsStillInvalid_BecomesNoMatch()
    {
        var client = new TierAnsweringClient(_ => Ok(Answer(("r1", "nope"))), _ => Ok(Answer(("r1", "also-nope"))));

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(2);
        picks.ShouldBe([new PhotoPick("r1", null)]);
    }

    // ---------------------------------------------------------------- 3. a follow-up that cannot give a good answer

    /// <summary>r1 valid; r2 out of list; r3 duplicated (first entry pizza-b); r4 missing.</summary>
    private static AiJsonResponse MixedPrimary() =>
        Ok(Answer(("r1", "pizza-a"), ("r2", "nope"), ("r3", "pizza-b"), ("r3", "pizza-a")));

    [Fact]
    public async Task FollowUpUnavailable_KeepsThePrimaryGoodPicks_InvalidIsNoMatch_DuplicateKeepsTheFirst_MissingIsUndecided()
    {
        var client = new TierAnsweringClient(_ => MixedPrimary(), NoFallback);

        var picks = await Picker(client).PickAsync(Four(), Token);

        client.Calls.Count.ShouldBe(2);
        picks.ShouldBe([new PhotoPick("r1", "pizza-a"), new PhotoPick("r2", null), new PhotoPick("r3", "pizza-b")]);
    }

    [Fact]
    public async Task FollowUpProviderError_DegradesTheSameWay()
    {
        var client = new TierAnsweringClient(_ => MixedPrimary(), _ => throw new AiClientException("HTTP 503") { StatusCode = 503 });

        var picks = await Picker(client).PickAsync(Four(), Token);

        client.Calls.Count.ShouldBe(2);
        picks.ShouldBe([new PhotoPick("r1", "pizza-a"), new PhotoPick("r2", null), new PhotoPick("r3", "pizza-b")]);
    }

    [Fact]
    public async Task FollowUpTruncated_LeavesTheRecipesItWasAskedAboutUndecided()
    {
        var client = new TierAnsweringClient(_ => MixedPrimary(), _ => Cut(AiFinishReason.Truncated));

        var picks = await Picker(client).PickAsync(Four(), Token);

        client.Calls.Count.ShouldBe(2);
        picks.ShouldBe([new PhotoPick("r1", "pizza-a")]);
    }

    [Fact]
    public async Task FollowUpBudgetExceeded_Propagates()
    {
        var client = new TierAnsweringClient(_ => MixedPrimary(), _ => throw new AiBudgetExceededException("Daily budget used up."));

        await Should.ThrowAsync<AiBudgetExceededException>(() => Picker(client).PickAsync(Four(), Token));
    }

    [Fact]
    public async Task AnAnswerFlaggedFromFallback_IsNeverSentAgain_BadSlugsBecomeNoMatch()
    {
        var client = new TierAnsweringClient(
            _ => Ok(Answer(("r1", "nope"), ("r2", "pizza-a")), fromFallback: true),
            _ => Ok(Answer(("r1", "pizza-b"))));

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b"), Req("r2", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(1);
        picks.ShouldBe([new PhotoPick("r1", null), new PhotoPick("r2", "pizza-a")]);
    }

    [Fact]
    public async Task AValidPrimaryAnswer_MakesNoFallbackCall()
    {
        var client = new TierAnsweringClient(_ => Ok(Answer(("r1", "pizza-a"), ("r2", "pizza-b"))), NoFallback);

        var picks = await Picker(client).PickAsync([Req("r1", "pizza-a", "pizza-b"), Req("r2", "pizza-a", "pizza-b")], Token);

        client.Calls.Count.ShouldBe(1);
        client.Calls.ShouldAllBe(call => call.Tier == AiModelTier.Primary);
        picks.Count.ShouldBe(2);
    }
}

/// <summary>The fake client's switches for the picker: a failing primary and out-of-list slugs, answered by the fallback tier.</summary>
public sealed class PhotoPickFakeFallbackTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static FakeGeminiClient Fake(Action<FakeAiOptions> configure)
    {
        var options = new AiOptions();
        configure(options.Fake);
        return new FakeGeminiClient(TranslationGlossary.Default, NullLogger<FakeGeminiClient>.Instance, Options.Create(options));
    }

    private static PhotoPickRequest Req(string recipeRef) =>
        new(recipeRef, "Pizza " + recipeRef, "Main", [new PhotoCandidate("pizza-a", "pizza a"), new PhotoCandidate("pizza-b", "pizza b")]);

    [Fact]
    public async Task TruncatedPrimaryOnTheFake_IsAnsweredByTheFallbackTier()
    {
        var fake = Fake(f => f.PrimaryFailure = FakePrimaryFailure.Truncated);

        var picks = await new RecipePhotoPicker(fake, NullLogger<RecipePhotoPicker>.Instance).PickAsync([Req("r1")], Token);

        fake.FallbackCallCount.ShouldBe(1);
        fake.LastRequestedTier.ShouldBe(AiModelTier.Fallback);
        picks.ShouldBe([new PhotoPick("r1", "pizza-a")]);
    }

    [Fact]
    public async Task OutOfListSlugOnTheFake_OnlyTheBadRecipeGoesToTheFallback()
    {
        var fake = Fake(f =>
        {
            f.PrimaryFailure = FakePrimaryFailure.OutOfListPhotoSlug;
            f.PhotoPickBadSlugRefs = ["r1"];
        });

        var picks = await new RecipePhotoPicker(fake, NullLogger<RecipePhotoPicker>.Instance).PickAsync([Req("r1"), Req("r2")], Token);

        fake.FallbackCallCount.ShouldBe(1);
        fake.RequestedTiers.Count(tier => tier == AiModelTier.Fallback).ShouldBe(1);
        picks.Select(p => p.RecipeRef).ShouldBe(["r1", "r2"]);
        picks.ShouldAllBe(p => p.Slug == "pizza-a");
    }
}
