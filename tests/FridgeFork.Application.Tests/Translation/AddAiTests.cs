using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static FridgeFork.Application.Tests.Translation.RewriteTestData;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>AddAi() wiring with the default (Fake) provider: offline, no key, no network.</summary>
public sealed class AddAiTests
{
    private static ServiceProvider Build(Dictionary<string, string?>? settings = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? []).Build();
        return new ServiceCollection().AddAi(configuration).BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public void RecipeRewriter_ResolvesWithTheDefaultFakeProvider()
    {
        using var provider = Build();

        var rewriter = provider.GetRequiredService<IRecipeRewriter>();

        rewriter.ShouldBeOfType<RecipeRewriter>();
        provider.GetRequiredService<IStructuredAiClient>().ShouldBeOfType<FakeGeminiClient>();
    }

    [Fact]
    public void AllAiPorts_Resolve_AsSingletons()
    {
        using var provider = Build();

        provider.GetRequiredService<IRecipeRewriter>().ShouldBeSameAs(provider.GetRequiredService<IRecipeRewriter>());
        provider.GetRequiredService<ITranslationService>().ShouldBeOfType<TranslationService>();
        provider.GetRequiredService<ICatalogueClassifier>().ShouldBeOfType<CatalogueClassifier>();
    }

    [Fact]
    public void FakeIsTheDefault_WhenNothingIsConfigured()
    {
        using var provider = Build();

        provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>().Value.Provider.ShouldBe(AiProvider.Fake);
    }

    [Fact]
    public async Task ResolvedRewriter_RunsEndToEndOnTheFake_WithZeroNetwork()
    {
        using var provider = Build();

        var result = await provider.GetRequiredService<IRecipeRewriter>().RewriteAsync([Source()]);

        result.IsComplete.ShouldBeTrue();
        provider.GetRequiredService<FakeGeminiClient>().CallCount.ShouldBe(1);
    }

    [Fact]
    public void ReplacingTheClientBeforeAddAi_IsHonoured()
    {
        var stub = new ScriptedAiClient((request, _) => Completed(FakeAnswer(request)));
        var services = new ServiceCollection();
        services.AddSingleton<IStructuredAiClient>(stub);
        services.AddAi(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IStructuredAiClient>().ShouldBeSameAs(stub);
        provider.GetRequiredService<IRecipeRewriter>().ShouldBeOfType<RecipeRewriter>();
    }
}
