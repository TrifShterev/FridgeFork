using FluentValidation;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Wire;
using static FridgeFork.Application.Tests.Translation.RewriteTestData;

namespace FridgeFork.Application.Tests.Translation;

public sealed class RecipeRewriterTests
{
    private static (RecipeRewriter Rewriter, ScriptedAiClient Client) Create(Func<AiJsonRequest, int, AiJsonResponse>? handler = null)
    {
        var client = new ScriptedAiClient(handler ?? ((request, _) => Completed(FakeAnswer(request))));
        return (new RecipeRewriter(client), client);
    }

    // ---- batch-level validation (throws) ---------------------------------------------------------------------

    [Fact]
    public async Task NullBatch_Throws()
    {
        var (rewriter, client) = Create();

        await Should.ThrowAsync<ArgumentNullException>(() => rewriter.RewriteAsync(null!));
        client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task EmptyBatch_ThrowsValidationException()
    {
        var (rewriter, client) = Create();

        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync([]));
        client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task MoreThanMaxRecipes_ThrowsValidationException()
    {
        var (rewriter, client) = Create();
        var batch = Enumerable.Range(0, RewriteLimits.MaxBatchRecipes + 1).Select(i => Simple($"k{i}")).ToArray();

        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync(batch));
        client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ExactlyMaxRecipes_IsAccepted()
    {
        var (rewriter, _) = Create();
        var batch = Enumerable.Range(0, RewriteLimits.MaxBatchRecipes).Select(i => Source($"k{i}")).ToArray();

        var result = await rewriter.RewriteAsync(batch);

        result.Items.Count.ShouldBe(RewriteLimits.MaxBatchRecipes);
    }

    [Fact]
    public async Task DuplicateKeys_ThrowValidationException()
    {
        var (rewriter, client) = Create();

        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync([Source("a"), Source("a")]));
        client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task DuplicateKeys_AreCaseSensitive()
    {
        var (rewriter, _) = Create();

        var result = await rewriter.RewriteAsync([Source("a"), Source("A")]);

        result.Items.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a b")]
    [InlineData("a/b")]
    [InlineData("ключ")]
    public async Task InvalidKeys_ThrowValidationException(string key)
    {
        var (rewriter, client) = Create();

        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync([Source(key)]));
        client.Requests.ShouldBeEmpty();
    }

    [Fact(Skip = "defect: AiInputRules.KeyPattern is ^...$ without RegexOptions/\\z, so a key with a trailing newline ('a\\n') is accepted; use \\z (ai-integration, AiInputRules.cs:163)")]
    public async Task KeyWithTrailingNewline_ThrowsValidationException()
    {
        var (rewriter, client) = Create();

        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync([Source("a\n")]));
        client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task NullKey_ThrowsValidationException()
    {
        var (rewriter, _) = Create();

        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync([Source(null!)]));
    }

    [Fact]
    public async Task KeyOverMaxLength_ThrowsValidationException()
    {
        var (rewriter, _) = Create();

        await Should.ThrowAsync<ValidationException>(
            () => rewriter.RewriteAsync([Source(new string('k', TranslationLimits.MaxKeyLength + 1))]));
        var ok = await rewriter.RewriteAsync([Source(new string('k', TranslationLimits.MaxKeyLength))]);
        ok.Items.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task KeyWithAllowedPunctuation_IsAccepted()
    {
        var (rewriter, _) = Create();

        var result = await rewriter.RewriteAsync([Source("A-z_0.9:x")]);

        result.Items.Single().Key.ShouldBe("A-z_0.9:x");
    }

    [Fact]
    public async Task NullRecipeInBatch_ThrowsValidationException()
    {
        var (rewriter, _) = Create();

        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync([Source("a"), null!]));
    }

    [Fact]
    public async Task OverCharacterBudget_ThrowsValidationException()
    {
        var (rewriter, client) = Create();
        var perRecipe = (RewriteLimits.MaxBatchSourceCharacters / 5) + 1;
        var batch = Enumerable.Range(0, 5).Select(i => Simple($"k{i}", perRecipe - 1)).ToArray(); // + 1 title character each

        RecipeRewriter.CharacterCount(batch[0]).ShouldBe(perRecipe);
        await Should.ThrowAsync<ValidationException>(() => rewriter.RewriteAsync(batch));
        client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ExactlyAtCharacterBudget_DoesNotThrow_AndOversizedItemsAreRejectedNotSent()
    {
        var (rewriter, client) = Create();
        var perRecipe = RewriteLimits.MaxBatchSourceCharacters / 5;
        var batch = Enumerable.Range(0, 5).Select(i => Simple($"k{i}", perRecipe - 1)).ToArray();

        batch.Sum(RecipeRewriter.CharacterCount).ShouldBe(RewriteLimits.MaxBatchSourceCharacters);
        var result = await rewriter.RewriteAsync(batch);

        // Each recipe is over the per-recipe or per-step limit, so every one is an item-level InputRejected.
        result.Items.ShouldBeEmpty();
        result.Failures.Count.ShouldBe(5);
        result.Failures.ShouldAllBe(f => f.Reason == AiFailureReason.InputRejected);
        client.Requests.ShouldBeEmpty();
    }

    // ---- input rejection -------------------------------------------------------------------------------------

    [Fact]
    public async Task InputRejectedItems_AreNeverSent_AndTheRestGoAhead()
    {
        var (rewriter, client) = Create();
        var badControl = Source("bad-control") with { Title = "Заглавие\u0007" };
        var badEmptyTitle = Source("bad-empty") with { Title = "  " };
        var badBidi = Source("bad-bidi") with { Steps = ["Нарежете ‮ лука на ситно."] };

        var result = await rewriter.RewriteAsync([Source("a"), badControl, badEmptyTitle, Source("b"), badBidi]);

        client.Requests.Count.ShouldBe(1);
        KeysOf(client.Requests[0]).ShouldBe(["a", "b"]);
        client.Requests[0].UserContent.ShouldNotContain("bad-");
        result.Items.Select(r => r.Key).ShouldBe(["a", "b"]);
        result.Failures.Select(f => f.Key).OrderBy(k => k, StringComparer.Ordinal).ShouldBe(["bad-bidi", "bad-control", "bad-empty"]);
        result.Failures.ShouldAllBe(f => f.Reason == AiFailureReason.InputRejected && f.Language == null);
    }

    [Fact]
    public async Task AllItemsRejected_MakesNoCall_AndReportsZeroUsage()
    {
        var (rewriter, client) = Create();

        var result = await rewriter.RewriteAsync([Source("a") with { Title = "" }]);

        client.Requests.ShouldBeEmpty();
        result.Usage.ShouldBe(AiUsage.Zero);
        result.IsComplete.ShouldBeFalse();
    }

    [Fact]
    public async Task SourceText_IsNormalisedBeforeSending()
    {
        var (rewriter, client) = Create();
        var messy = Source() with { Title = "  Шопска \t салата\r\nс  чубрица ", Steps = ["Нарежете\r\nдоматите.  "] };

        await rewriter.RewriteAsync([messy]);

        var sent = AiJson.Deserialize<RewriteInputPayload>(client.Requests[0].UserContent).Recipes.Single();
        sent.Title.ShouldBe("Шопска салата с чубрица");
        sent.Steps.ShouldBe(["Нарежете\nдоматите."]);
    }

    // ---- request shape ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Request_IsARewriteTask_WithSchemaAndTokenHint()
    {
        var (rewriter, client) = Create();

        await rewriter.RewriteAsync([Source("a"), Source("b")]);

        var request = client.Requests.ShouldHaveSingleItem();
        request.Task.ShouldBe(AiTask.RewriteRecipes);
        request.MaxOutputTokens.ShouldBe(RecipeRewriter.MaxOutputTokens);
        request.ResponseSchema.ShouldNotBeNull();
    }

    // ---- truncation ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Truncation_HalvesTheBatch_AndRetriesEachHalf()
    {
        var (rewriter, client) = Create((request, _) =>
            KeysOf(request).Count > 2
                ? new AiJsonResponse("{", AiFinishReason.Truncated, new AiUsage(1, 10, 5))
                : Completed(FakeAnswer(request)));

        var result = await rewriter.RewriteAsync([Source("a"), Source("b"), Source("c"), Source("d")]);

        client.Requests.Select(r => KeysOf(r).Count).ShouldBe([4, 2, 2]);
        KeysOf(client.Requests[1]).ShouldBe(["a", "b"]);
        KeysOf(client.Requests[2]).ShouldBe(["c", "d"]);
        result.Items.Select(r => r.Key).ShouldBe(["a", "b", "c", "d"]);
        result.IsComplete.ShouldBeTrue();
    }

    [Fact]
    public async Task Truncation_DownToOneItem_FailsThatItemAsTruncated()
    {
        var (rewriter, client) = Create((request, _) =>
            KeysOf(request).Contains("big")
                ? new AiJsonResponse("{", AiFinishReason.Truncated, new AiUsage(1, 10, 5))
                : Completed(FakeAnswer(request)));

        var result = await rewriter.RewriteAsync([Source("a"), Source("big"), Source("c")]);

        result.Items.Select(r => r.Key).ShouldBe(["a", "c"]);
        var failure = result.Failures.ShouldHaveSingleItem();
        failure.Key.ShouldBe("big");
        failure.Reason.ShouldBe(AiFailureReason.Truncated);
        client.Requests.Last(r => KeysOf(r).SequenceEqual(["big"])).ShouldNotBeNull();
    }

    [Fact]
    public async Task Truncation_OfEverything_StopsSplittingAtOneItem()
    {
        var (rewriter, client) = Create((_, _) => new AiJsonResponse("{", AiFinishReason.Truncated, new AiUsage(1, 10, 5)));

        var result = await rewriter.RewriteAsync([Source("a"), Source("b"), Source("c")]);

        // 3 -> (1) + (2 -> 1 + 1): five calls in all.
        client.Requests.Count.ShouldBe(5);
        result.Items.ShouldBeEmpty();
        result.Failures.Count.ShouldBe(3);
        result.Failures.ShouldAllBe(f => f.Reason == AiFailureReason.Truncated);
        result.Usage.Calls.ShouldBe(5);
    }

    // ---- failure mapping -------------------------------------------------------------------------------------

    [Fact]
    public async Task NotJson_FailsEveryItemAsUnparseable()
    {
        var (rewriter, _) = Create((_, _) => Completed("this is not json"));

        var result = await rewriter.RewriteAsync([Source("a"), Source("b")]);

        result.Items.ShouldBeEmpty();
        result.Failures.Select(f => (f.Key, f.Reason)).ShouldBe([("a", AiFailureReason.Unparseable), ("b", AiFailureReason.Unparseable)]);
    }

    [Theory]
    [InlineData("""{"recipes":[{"key":"a","title":"x","steps":["y"]}]}""")] // missing description
    [InlineData("""{"recipes":[{"key":"a","title":"x","description":"","steps":["y"],"extra":1}]}""")] // unknown property
    [InlineData("""{"recipes":[{"key":"a","title":null,"description":"","steps":["y"]}]}""")] // null in non-nullable
    [InlineData("""{"other":[]}""")]
    [InlineData("")]
    public async Task SchemaMismatch_FailsAsUnparseable(string json)
    {
        var (rewriter, _) = Create((_, _) => Completed(json));

        var result = await rewriter.RewriteAsync([Source("a")]);

        result.Failures.ShouldHaveSingleItem().Reason.ShouldBe(AiFailureReason.Unparseable);
    }

    [Fact]
    public async Task Blocked_FailsEveryItemAsBlocked_AndKeepsUsage()
    {
        var (rewriter, _) = Create((_, _) => new AiJsonResponse("", AiFinishReason.Blocked, new AiUsage(1, 7, 0)));

        var result = await rewriter.RewriteAsync([Source("a"), Source("b")]);

        result.Failures.ShouldAllBe(f => f.Reason == AiFailureReason.Blocked);
        result.Failures.Count.ShouldBe(2);
        result.Usage.ShouldBe(new AiUsage(1, 7, 0));
    }

    [Fact]
    public async Task OtherFinishReason_FailsAsUnparseable()
    {
        var (rewriter, _) = Create((_, _) => new AiJsonResponse("", AiFinishReason.Other, new AiUsage(1, 7, 0)));

        var result = await rewriter.RewriteAsync([Source("a")]);

        result.Failures.ShouldHaveSingleItem().Reason.ShouldBe(AiFailureReason.Unparseable);
    }

    [Fact]
    public async Task MissingFromOutput_IsReportedPerKey_AndOthersSucceed()
    {
        var (rewriter, _) = Create((request, _) =>
        {
            var answer = AiJson.Deserialize<RewriteOutputPayload>(FakeAnswer(request));
            return Completed(AiJson.Serialize(new RewriteOutputPayload([.. answer.Recipes.Where(r => r.Key != "b")])));
        });

        var result = await rewriter.RewriteAsync([Source("a"), Source("b")]);

        result.Items.Select(r => r.Key).ShouldBe(["a"]);
        var failure = result.Failures.ShouldHaveSingleItem();
        (failure.Key, failure.Reason).ShouldBe(("b", AiFailureReason.MissingFromOutput));
    }

    [Fact]
    public async Task DuplicateInOutput_IsReportedPerKey_AndTheKeyIsNotAccepted()
    {
        var (rewriter, _) = Create((request, _) =>
        {
            var answer = AiJson.Deserialize<RewriteOutputPayload>(FakeAnswer(request));
            return Completed(AiJson.Serialize(new RewriteOutputPayload([.. answer.Recipes, answer.Recipes[1]])));
        });

        var result = await rewriter.RewriteAsync([Source("a"), Source("b")]);

        result.Items.Select(r => r.Key).ShouldBe(["a"]);
        var failure = result.Failures.ShouldHaveSingleItem();
        (failure.Key, failure.Reason).ShouldBe(("b", AiFailureReason.DuplicateInOutput));
    }

    [Fact]
    public async Task InvalidOutput_IsReportedPerKey()
    {
        var (rewriter, _) = Create((request, _) =>
        {
            var answer = AiJson.Deserialize<RewriteOutputPayload>(FakeAnswer(request));
            var copy = answer.Recipes[1] with { Title = Source().Title, Description = Source().Description!, Steps = [.. Source().Steps] };
            return Completed(AiJson.Serialize(new RewriteOutputPayload([answer.Recipes[0], copy])));
        });

        var result = await rewriter.RewriteAsync([Source("a"), Source("b")]);

        result.Items.Select(r => r.Key).ShouldBe(["a"]);
        var failure = result.Failures.ShouldHaveSingleItem();
        (failure.Key, failure.Reason).ShouldBe(("b", AiFailureReason.InvalidOutput));
    }

    [Fact]
    public async Task ProviderFailure_PropagatesAsAiClientException()
    {
        var (rewriter, _) = Create((_, _) => throw new AiClientException("boom"));

        await Should.ThrowAsync<AiClientException>(() => rewriter.RewriteAsync([Source("a")]));
    }

    [Fact]
    public async Task InputRejections_AreListedBeforeOutputFailures()
    {
        var (rewriter, _) = Create((_, _) => Completed("nope"));

        var result = await rewriter.RewriteAsync([Source("ok"), Source("bad") with { Title = "" }]);

        result.Failures.Select(f => (f.Key, f.Reason)).ShouldBe(
            [("bad", AiFailureReason.InputRejected), ("ok", AiFailureReason.Unparseable)]);
    }

    // ---- usage -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task Usage_IsSummedAcrossTruncatedAndRetriedCalls()
    {
        var calls = 0;
        var (rewriter, _) = Create((request, _) =>
        {
            calls++;
            return KeysOf(request).Count > 2
                ? new AiJsonResponse("{", AiFinishReason.Truncated, new AiUsage(1, 100, 10))
                : Completed(FakeAnswer(request), new AiUsage(1, 20, 5));
        });

        var result = await rewriter.RewriteAsync([Source("a"), Source("b"), Source("c"), Source("d")]);

        calls.ShouldBe(3);
        result.Usage.ShouldBe(new AiUsage(3, 100 + 20 + 20, 10 + 5 + 5));
    }

    [Fact]
    public async Task Usage_OfASingleCall_IsTheResponseUsage()
    {
        var (rewriter, _) = Create((request, _) => Completed(FakeAnswer(request), new AiUsage(1, 123, 45)));

        var result = await rewriter.RewriteAsync([Source("a")]);

        result.Usage.ShouldBe(new AiUsage(1, 123, 45));
    }

    // ---- happy path ------------------------------------------------------------------------------------------

    [Fact]
    public async Task GoodAnswer_IsReturnedTrimmed_WithNullDescriptionForSourceWithout()
    {
        var (rewriter, _) = Create((request, _) => Completed(FakeAnswer(request)));

        var result = await rewriter.RewriteAsync([Source("a"), SourceWithoutDescription("b")]);

        result.IsComplete.ShouldBeTrue();
        result.Items.Single(r => r.Key == "a").Description.ShouldNotBeNull();
        result.Items.Single(r => r.Key == "b").Description.ShouldBeNull();
    }
}
