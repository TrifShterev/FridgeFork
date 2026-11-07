using FridgeFork.Application.Tests.Translation;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using Microsoft.Extensions.Logging.Abstractions;

namespace FridgeFork.Application.Tests.RecipeImages;

/// <summary>Checks on a photo-pick answer: nothing the model returns is trusted (AGENTS rule 9).</summary>
public sealed class PhotoPickOutputValidatorTests
{
    private static PhotoPickRequest Request(string recipeRef, params string[] slugs) =>
        new(recipeRef, "Some Dish", "Main", slugs.Select(s => new PhotoCandidate(s, s.Replace('-', ' '))).ToArray());

    private static RecipePhotoOutputPayload Answer(params (string Ref, string Slug)[] picks) =>
        new(picks.Select(p => new RecipePhotoPickPayload(p.Ref, p.Slug)).ToArray());

    [Fact]
    public void ASlugOutsideTheRecipesOwnCandidates_BecomesNoPhoto()
    {
        var sent = new[] { Request("r1", "pizza-salami", "pizza-margherita") };

        var picks = PhotoPickOutputValidator.Validate(sent, Answer(("r1", "tomato-soup")));

        picks.ShouldHaveSingleItem().ShouldBe(new PhotoPick("r1", null));
    }

    [Fact]
    public void ASlugFromAnotherRecipesList_BecomesNoPhoto()
    {
        var sent = new[] { Request("r1", "pizza-salami"), Request("r2", "tomato-soup") };

        var picks = PhotoPickOutputValidator.Validate(sent, Answer(("r1", "tomato-soup"), ("r2", "tomato-soup")));

        picks.ShouldBe([new PhotoPick("r1", null), new PhotoPick("r2", "tomato-soup")], ignoreOrder: true);
    }

    [Fact]
    public void ASlugThatMatchesOnlyInCase_IsNotACandidate()
    {
        var sent = new[] { Request("r1", "pizza-salami") };

        PhotoPickOutputValidator.Validate(sent, Answer(("r1", "Pizza-Salami"))).ShouldHaveSingleItem().Slug.ShouldBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a/b")]
    public void AnEmptyOrUnusableSlug_BecomesNoPhoto(string slug)
    {
        var sent = new[] { Request("r1", "pizza-salami") };

        PhotoPickOutputValidator.Validate(sent, Answer(("r1", slug))).ShouldHaveSingleItem().Slug.ShouldBeNull();
    }

    [Fact]
    public void AValidCandidateSlug_IsKept()
    {
        var sent = new[] { Request("r1", "pizza-salami", "pizza-margherita") };

        PhotoPickOutputValidator.Validate(sent, Answer(("r1", "pizza-margherita"))).ShouldHaveSingleItem()
            .ShouldBe(new PhotoPick("r1", "pizza-margherita"));
    }

    [Fact]
    public void AnUnknownRecipeRef_IsIgnored()
    {
        var sent = new[] { Request("r1", "pizza-salami") };

        var picks = PhotoPickOutputValidator.Validate(sent, Answer(("ghost", "pizza-salami"), ("r1", "pizza-salami")));

        picks.ShouldHaveSingleItem().RecipeRef.ShouldBe("r1");
    }

    [Fact]
    public void ARecipeTheAnswerDoesNotMention_GetsNoEntry()
    {
        var sent = new[] { Request("r1", "pizza-salami"), Request("r2", "tomato-soup") };

        var picks = PhotoPickOutputValidator.Validate(sent, Answer(("r1", "pizza-salami")));

        picks.ShouldHaveSingleItem().RecipeRef.ShouldBe("r1");
        picks.Select(p => p.RecipeRef).ShouldNotContain("r2");
    }

    [Fact]
    public void ADuplicateEntryForOneRecipe_TheFirstWins()
    {
        var sent = new[] { Request("r1", "pizza-salami", "tomato-soup") };

        var picks = PhotoPickOutputValidator.Validate(sent, Answer(("r1", "pizza-salami"), ("r1", "tomato-soup")));

        picks.ShouldHaveSingleItem().ShouldBe(new PhotoPick("r1", "pizza-salami"));
    }
}

/// <summary>The picker over a scripted client: batching, the failure answers, and where the text goes.</summary>
public sealed class RecipePhotoPickerTests
{
    private static PhotoPickRequest Request(int index, string title = "Dish") =>
        new($"r{index}", $"{title} {index}", "Main", [new PhotoCandidate($"photo-{index}", $"photo {index}")]);

    /// <summary>A client that picks the first candidate of every recipe in the request it is sent.</summary>
    private static ScriptedAiClient PickFirstCandidate() => new((request, _) =>
    {
        AiJson.TryDeserialize<RecipePhotoInputPayload>(request.UserContent, out var input, out var parseError).ShouldBeTrue(parseError);
        var picks = input!.Recipes.Select(r => new RecipePhotoPickPayload(r.RecipeRef, r.Candidates[0].Slug)).ToArray();
        return AiTestDoubles.Completed(AiJson.Serialize(new RecipePhotoOutputPayload(picks)));
    });

    private static RecipePhotoPicker Picker(IStructuredAiClient client) =>
        new(client, NullLogger<RecipePhotoPicker>.Instance);

    [Fact]
    public async Task AnEmptyBatch_MakesNoCall()
    {
        var client = PickFirstCandidate();

        var picks = await Picker(client).PickAsync([], TestContext.Current.CancellationToken);

        picks.ShouldBeEmpty();
        client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task FortyFiveRecipes_AreSentInThreeCalls_AndEveryRecipeIsAnswered()
    {
        var client = PickFirstCandidate();
        var batch = Enumerable.Range(1, 45).Select(i => Request(i)).ToList();

        var picks = await Picker(client).PickAsync(batch, TestContext.Current.CancellationToken);

        client.Requests.Count.ShouldBe(3);
        picks.Count.ShouldBe(45);
        picks.Select(p => p.RecipeRef).ShouldBe(batch.Select(b => b.RecipeRef), ignoreOrder: true);
        picks.ShouldAllBe(p => p.Slug != null);
    }

    [Fact]
    public async Task TwentyRecipes_FitInOneCall()
    {
        var client = PickFirstCandidate();

        await Picker(client).PickAsync(Enumerable.Range(1, 20).Select(i => Request(i)).ToList(), TestContext.Current.CancellationToken);

        client.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task ATruncatedAnswer_IsAClientException_SoTheBatchIsRetriedLater()
    {
        var client = new ScriptedAiClient((_, _) =>
            new AiJsonResponse("{\"picks\":[{\"recipeRef\":\"r1\",\"slug\":\"photo-1\"", AiFinishReason.Truncated, new AiUsage(1, 10, 5)));

        await Should.ThrowAsync<AiClientException>(() =>
            Picker(client).PickAsync([Request(1)], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ABlockedAnswer_IsAClientException()
    {
        var client = new ScriptedAiClient((_, _) =>
            new AiJsonResponse("{}", AiFinishReason.Blocked, new AiUsage(1, 10, 0)));

        await Should.ThrowAsync<AiClientException>(() =>
            Picker(client).PickAsync([Request(1)], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnUnparsableAnswer_IsAClientException()
    {
        var client = new ScriptedAiClient((_, _) =>
            AiTestDoubles.Completed("this is not json"));

        await Should.ThrowAsync<AiClientException>(() =>
            Picker(client).PickAsync([Request(1)], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AProviderFailure_PropagatesAsAnAiClientException()
    {
        var client = new ScriptedAiClient((_, _) => throw new AiClientException("HTTP 503") { StatusCode = 503 });

        var ex = await Should.ThrowAsync<AiClientException>(() =>
            Picker(client).PickAsync([Request(1)], TestContext.Current.CancellationToken));
        ex.StatusCode.ShouldBe(503);
    }

    [Fact]
    public async Task ABudgetExhausted_PropagatesUnchanged()
    {
        var client = new ScriptedAiClient((_, _) => throw new AiBudgetExceededException("Daily budget used up."));

        await Should.ThrowAsync<AiBudgetExceededException>(() =>
            Picker(client).PickAsync([Request(1)], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RecipeAndPhotoText_NeverEntersTheSystemInstruction()
    {
        var client = PickFirstCandidate();
        var batch = new[]
        {
            new PhotoPickRequest(
                "r1",
                "Zebra Quinoa Surprise",
                "Brunchy",
                [new PhotoCandidate("zzz-unique-slug-123", "zzz unique photo title")]),
        };

        await Picker(client).PickAsync(batch, TestContext.Current.CancellationToken);

        var sent = client.Requests.ShouldHaveSingleItem();
        sent.SystemInstruction.ShouldNotContain("Zebra");
        sent.SystemInstruction.ShouldNotContain("Quinoa");
        sent.SystemInstruction.ShouldNotContain("Surprise");
        sent.SystemInstruction.ShouldNotContain("zzz-unique-slug-123");
        sent.SystemInstruction.ShouldNotContain("zzz unique photo title");
        sent.SystemInstruction.ShouldNotContain("Brunchy");

        // The same text does travel, in the user turn.
        sent.UserContent.ShouldContain("Zebra Quinoa Surprise");
        sent.UserContent.ShouldContain("zzz-unique-slug-123");
        sent.Task.ShouldBe(AiTask.PickRecipePhoto);
    }

    [Fact]
    public async Task AnAnswerForAnInvalidRequest_IsNotSentAndGetsNoResult()
    {
        var client = PickFirstCandidate();
        var noCandidates = new PhotoPickRequest("r9", "Dish", "Main", []);
        var badRef = new PhotoPickRequest("bad ref!", "Dish", "Main", [new PhotoCandidate("photo-x", "photo x")]);

        var picks = await Picker(client).PickAsync([noCandidates, badRef, Request(1)], TestContext.Current.CancellationToken);

        picks.ShouldHaveSingleItem().RecipeRef.ShouldBe("r1");
        client.Requests.Count.ShouldBe(1);
    }
}
