using System.Text.Json;
using FridgeFork.Application.Translation;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.Fake;
using FridgeFork.Infrastructure.Ai.Gemini;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FridgeFork.Importer.Tests.Ai;

/// <summary>Rule 9: tests and CI make zero real Gemini calls. The importer's default provider is Fake.</summary>
public sealed class FakeProviderTests
{
    private static ServiceProvider Build(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddAi(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void ImporterAppsettings_ShipsWithTheFakeProvider_AndNoApiKey()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        File.Exists(path).ShouldBeTrue("the importer copies appsettings.json next to its output");

        using var document = JsonDocument.Parse(
            File.ReadAllText(path),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var ai = document.RootElement.GetProperty("Ai");

        ai.GetProperty("Provider").GetString().ShouldBe("Fake");
        ai.TryGetProperty("Gemini", out var gemini).ShouldBeFalse(gemini.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Fake")]
    public void AddAi_WithFakeOrNoProvider_ResolvesTheFakeClient_NeverTheGeminiClient(string? provider)
    {
        var settings = new Dictionary<string, string?>();
        if (provider is not null)
        {
            settings["Ai:Provider"] = provider;
        }

        using var services = Build(settings);

        services.GetRequiredService<IOptions<AiOptions>>().Value.Provider.ShouldBe(AiProvider.Fake);
        services.GetRequiredService<IStructuredAiClient>().ShouldBeOfType<FakeGeminiClient>();
        services.GetRequiredService<ITranslationService>().ShouldNotBeNull();
        services.GetRequiredService<ICatalogueClassifier>().ShouldNotBeNull();
        services.GetRequiredService<IRecipeRewriter>().ShouldNotBeNull();
    }

    [Fact]
    public void GeminiProvider_NeedsAnExplicitModelAndKey_SoItCannotBeSelectedByAccident()
    {
        using var services = Build(new() { ["Ai:Provider"] = "Gemini" });

        var options = services.GetRequiredService<IOptions<AiOptions>>();

        Should.Throw<OptionsValidationException>(() => _ = options.Value);
    }
}
