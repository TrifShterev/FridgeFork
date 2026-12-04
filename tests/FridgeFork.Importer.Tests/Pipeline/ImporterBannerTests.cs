using FridgeFork.Importer.Pipeline;
using FridgeFork.Infrastructure.Ai;

namespace FridgeFork.Importer.Tests.Pipeline;

public sealed class ImporterBannerTests
{
    [Fact]
    public void OpenRouterBanner_NamesTheBulkModelAndItsFallback()
    {
        var banner = ImporterLogging.OpenRouterBanner(new AiOptions());

        banner.ShouldContain("bulk model openai/gpt-6-luna-pro:batch (fallback google/gemma-4-31b-it)");
    }

    [Fact]
    public void OpenRouterBanner_SaysNone_WhenTheBulkFallbackIsEmpty()
    {
        var ai = new AiOptions();
        ai.OpenRouter.BulkFallbackModel = "";

        ImporterLogging.OpenRouterBanner(ai).ShouldContain("(fallback none)");
    }
}
