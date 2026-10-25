using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Translation.Validation;
using FridgeFork.Application.Translation.Wire;
using FridgeFork.Infrastructure.Ai.Fake;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>Shared sample recipes, a genuine rewrite of them, and a scriptable AI client.</summary>
internal static class RewriteTestData
{
    public const string Key = "r-1";

    public static RecipeRewriteSource Source(string key = Key) => new(
        key,
        "Шопска салата с чубрица",
        "Свежа лятна салата, която се приготвя за броени минути и върви към всяко основно ястие.",
        ["домати", "краставици", "сол", "олио"],
        [
            "Нарежете доматите и краставиците на кубчета и ги сложете в голяма купа.",
            "Загрейте фурната до 180°C и печете сместа 25 минути, докато стане златиста.",
            "Добавете 1,5 ч.л. сол и 2 с.л. олио, след което разбъркайте добре.",
            "Сервирайте веднага.",
        ]);

    /// <summary>A real rewrite of <see cref="Source"/>: new wording, every number kept, same step count.</summary>
    public static RewrittenRecipePayload GoodRewrite(string key = Key) => new(
        key,
        "Салата по шопски с чубрица",
        "Лека летническа салата, готова за броени минути, която подхожда на всяко главно блюдо.",
        [
            "В обемна купа подредете начупени кубчета от краставици и домати.",
            "Печете сместа 25 минути във фурна, нагрята предварително до 180°C, докато порумяее.",
            "Сложете 2 с.л. олио и 1,5 ч.л. сол, а накрая внимателно размесете всичко.",
            "Поднесете незабавно.",
        ]);

    public static RecipeRewriteSource SourceWithoutDescription(string key = Key) => Source(key) with { Description = null };

    public static string? Check(RecipeRewriteSource source, RewrittenRecipePayload output) =>
        RewriteOutputValidator.Check(source, output, out _);

    public static RecipeRewriteSource Simple(string key, int stepCharacters = 10) =>
        new(key, "t", null, [], [new string('a', stepCharacters)]);

    public static AiJsonResponse Completed(string json, AiUsage? usage = null) =>
        new(json, AiFinishReason.Completed, usage ?? new AiUsage(1, 10, 5));

    /// <summary>Answers a rewrite request the way a good model would, using the fake's reversible rewrite.</summary>
    public static string FakeAnswer(AiJsonRequest request)
    {
        var input = AiJson.Deserialize<RewriteInputPayload>(request.UserContent);
        return AiJson.Serialize(new RewriteOutputPayload(
            input.Recipes.Select(recipe => new RewrittenRecipePayload(
                recipe.Key,
                FakeGeminiClient.Rewrite(recipe.Title),
                FakeGeminiClient.Rewrite(recipe.Description),
                recipe.Steps.Select(FakeGeminiClient.Rewrite).ToArray())).ToArray()));
    }

    /// <summary>Calls the rewriter with the current test's cancellation token.</summary>
    public static Task<AiBatchResult<RewrittenRecipe>> RewriteAsync(this IRecipeRewriter rewriter, IReadOnlyList<RecipeRewriteSource> recipes) =>
        rewriter.RewriteRecipesAsync(recipes, TestContext.Current.CancellationToken);

    public static IReadOnlyList<string> KeysOf(AiJsonRequest request) =>
        AiJson.Deserialize<RewriteInputPayload>(request.UserContent).Recipes.Select(recipe => recipe.Key).ToArray();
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
