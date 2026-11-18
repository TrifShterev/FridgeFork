using System.Text.Json.Nodes;
using FridgeFork.Application.Translation.Ai;
using FridgeFork.Application.Vision;
using FridgeFork.Infrastructure.Ai;
using FridgeFork.Infrastructure.Ai.OpenRouter;

namespace FridgeFork.Application.Tests.Translation;

/// <summary>
/// The OpenRouter body of a vision call: the user parts (text first or image first), the provider block (no training on the
/// photo), temperature 0, the reasoning switch by model prefix, and no tools or plugins. Pure: no HTTP.
/// </summary>
public sealed class OpenRouterVisionRequestTests
{
    private const string Gemma = "google/gemma-4-31b-it";
    private const string Qwen = "qwen/qwen3.5-9b";
    private const string Luna = "openai/gpt-6-luna-pro";
    private const string FlashLite = "google/gemini-3.5-flash-lite";

    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46];
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static AiJsonRequest Detect(params AiImagePart[] images) =>
        new(
            AiTask.DetectFridgeProducts,
            FridgeVisionPrompts.SystemInstruction,
            FridgeVisionPrompts.UserText,
            FridgeVisionPrompts.Schema,
            FridgeVisionPrompts.MaxOutputTokens,
            AiModelTier.Primary,
            images);

    private static AiJsonRequest TextTask(AiTask task) =>
        new(task, "system instruction", "{\"text\":\"hello\"}", AiSchema.ObjectOf(new AiSchemaProperty("text", AiSchema.Text(100))), 1_000);

    private static JsonArray Parts(JsonObject body) => body["messages"]![1]!["content"]!.AsArray();

    // 1. Image parts ----------------------------------------------------------------------------------------------------

    [Fact]
    public void WithAnImage_TheUserContentIsAPartsArray_TextFirstByDefault()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), Gemma);

        var parts = Parts(body);
        parts.Count.ShouldBe(2);
        parts[0]!["type"]!.GetValue<string>().ShouldBe("text");
        parts[0]!["text"]!.GetValue<string>().ShouldBe(FridgeVisionPrompts.UserText);
        parts[1]!["type"]!.GetValue<string>().ShouldBe("image_url");
    }

    [Fact]
    public void WithImageFirst_TheImagePartComesBeforeTheText()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions { VisionImageFirst = true }, Gemma);

        var parts = Parts(body);
        parts[0]!["type"]!.GetValue<string>().ShouldBe("image_url");
        parts[1]!["type"]!.GetValue<string>().ShouldBe("text");
        parts[1]!["text"]!.GetValue<string>().ShouldBe(FridgeVisionPrompts.UserText);
    }

    [Fact]
    public void TheImageUrl_IsADataUri_WithTheContentTypeAndTheBase64OfTheBytes()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), Gemma);

        var url = Parts(body)[1]!["image_url"]!["url"]!.GetValue<string>();
        url.ShouldBe("data:image/jpeg;base64," + Convert.ToBase64String(Jpeg));
    }

    [Fact]
    public void TwoImages_GiveOnePartEach_InOrder_AfterTheText()
    {
        var body = OpenRouterRequestBuilder.BuildChat(
            Detect(new AiImagePart(Jpeg, "image/jpeg"), new AiImagePart(Png, "image/png")),
            new OpenRouterOptions(),
            Gemma);

        var parts = Parts(body);
        parts.Count.ShouldBe(3);
        parts[0]!["type"]!.GetValue<string>().ShouldBe("text");
        parts[1]!["image_url"]!["url"]!.GetValue<string>().ShouldStartWith("data:image/jpeg;base64,");
        parts[2]!["image_url"]!["url"]!.GetValue<string>().ShouldBe("data:image/png;base64," + Convert.ToBase64String(Png));
    }

    [Fact]
    public void WithoutImages_TheUserContentStaysAString()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(), new OpenRouterOptions(), Gemma);

        body["messages"]![1]!["content"]!.GetValue<string>().ShouldBe(FridgeVisionPrompts.UserText);
    }

    [Fact]
    public void TheSystemMessage_IsTextOnly_AndCarriesTheFixedInstruction()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), Gemma);

        var system = body["messages"]![0]!;
        system["role"]!.GetValue<string>().ShouldBe("system");
        system["content"]!.GetValue<string>().ShouldBe(FridgeVisionPrompts.SystemInstruction);
        system["content"]!.GetValueKind().ShouldBe(System.Text.Json.JsonValueKind.String);
    }

    // 2. Provider block and privacy -----------------------------------------------------------------------------------------

    [Fact]
    public void DetectFridgeProducts_Provider_RequiresParameters_AndDeniesDataCollection()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), Gemma);

        var provider = body["provider"]!.AsObject();
        provider["require_parameters"]!.GetValue<bool>().ShouldBeTrue();
        provider["data_collection"]!.GetValue<string>().ShouldBe("deny");
    }

    [Fact]
    public void DetectFridgeProducts_WithStructuredOutputsOff_StillDeniesDataCollection_ButNotRequireParameters()
    {
        var body = OpenRouterRequestBuilder.BuildChat(
            Detect(new AiImagePart(Jpeg, "image/jpeg")),
            new OpenRouterOptions { StructuredOutputs = false },
            Gemma);

        var provider = body["provider"]!.AsObject();
        provider["data_collection"]!.GetValue<string>().ShouldBe("deny");
        provider.ContainsKey("require_parameters").ShouldBeFalse();
    }

    [Theory]
    [InlineData(AiTask.TranslateRecipes)]
    [InlineData(AiTask.ClassifyProducts)]
    [InlineData(AiTask.TranslateUserRecipe)]
    [InlineData(AiTask.PickRecipePhoto)]
    public void OtherTasks_NeverSendDataCollection(AiTask task)
    {
        var body = OpenRouterRequestBuilder.BuildChat(TextTask(task), new OpenRouterOptions(), Gemma);

        body["provider"]!.AsObject().ContainsKey("data_collection").ShouldBeFalse();
    }

    [Fact]
    public void OtherTasks_WithStructuredOutputsOff_HaveNoProviderBlockAtAll()
    {
        var body = OpenRouterRequestBuilder.BuildChat(TextTask(AiTask.ClassifyProducts), new OpenRouterOptions { StructuredOutputs = false }, Gemma);

        body.ContainsKey("provider").ShouldBeFalse();
    }

    // 3. Temperature -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Gemma)]
    [InlineData(Qwen)]
    public void DetectFridgeProducts_TemperatureIsZero(string model)
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), model);

        body["temperature"]!.GetValue<double>().ShouldBe(0d);
    }

    [Theory]
    [InlineData(FlashLite)]
    [InlineData("google/gemini-3.5")]
    [InlineData(Luna)]
    public void DetectFridgeProducts_TemperatureIsOmitted_ForTheOmitPrefixes(string model)
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), model);

        body.ContainsKey("temperature").ShouldBeFalse();
    }

    [Fact]
    public void DefaultGeminiPrimary_HasNoTemperature_NoReasoningSwitch_ButKeepsTheProviderPolicy()
    {
        var options = new OpenRouterOptions();

        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), options, options.VisionModel);

        options.VisionModel.ShouldBe("google/gemini-3.5-flash-lite");
        body.ContainsKey("temperature").ShouldBeFalse();
        body.ContainsKey("reasoning").ShouldBeFalse();
        body["provider"]!["require_parameters"]!.GetValue<bool>().ShouldBeTrue();
        body["provider"]!["data_collection"]!.GetValue<string>().ShouldBe("deny");
    }

    // 4. Reasoning switch: by model prefix, vision only ---------------------------------------------------------------------

    [Theory]
    [InlineData("qwen/qwen3.5-9b", true)]
    [InlineData("qwen/qwen3.6-35b-a3b", true)]
    [InlineData("openai/gpt-6-luna-pro", true)]
    [InlineData("google/gemma-4-31b-it", false)]
    [InlineData("google/gemma-4-26b-a4b-it", false)]
    [InlineData("google/gemini-3.5-flash-lite", false)]
    public void DetectFridgeProducts_ReasoningIsOff_OnlyForTheListedPrefixes(string model, bool expectSwitch)
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), model);

        if (expectSwitch)
        {
            body["reasoning"]!["enabled"]!.GetValue<bool>().ShouldBeFalse();
        }
        else
        {
            body.ContainsKey("reasoning").ShouldBeFalse();
        }
    }

    [Fact]
    public void ReasoningPrefixes_AreCaseInsensitive()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), "QWEN/Qwen3.5-9B");

        body["reasoning"]!["enabled"]!.GetValue<bool>().ShouldBeFalse();
    }

    [Fact]
    public void AnEmptyPrefixList_SendsNoReasoningSwitch_EvenForQwen()
    {
        var body = OpenRouterRequestBuilder.BuildChat(
            Detect(new AiImagePart(Jpeg, "image/jpeg")),
            new OpenRouterOptions { VisionDisableReasoningForModelPrefixes = [] },
            Qwen);

        body.ContainsKey("reasoning").ShouldBeFalse();
    }

    [Theory]
    [InlineData(AiTask.TranslateRecipes)]
    [InlineData(AiTask.ClassifyProducts)]
    [InlineData(AiTask.TranslateUserRecipe)]
    [InlineData(AiTask.PickRecipePhoto)]
    public void ReasoningSwitch_IsNeverSent_ForNonVisionTasks(AiTask task)
    {
        var body = OpenRouterRequestBuilder.BuildChat(TextTask(task), new OpenRouterOptions(), Qwen);

        body.ContainsKey("reasoning").ShouldBeFalse();
    }

    // 5. Shape: no tools, no plugins, strict schema, token cap -----------------------------------------------------------------

    [Fact]
    public void TheVisionBody_HasNoToolsNoPlugins_AndAStrictSchema()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), Gemma);

        body.ContainsKey("tools").ShouldBeFalse();
        body.ContainsKey("plugins").ShouldBeFalse();
        body["response_format"]!["type"]!.GetValue<string>().ShouldBe("json_schema");
        body["response_format"]!["json_schema"]!["strict"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public void MaxTokens_IsTheVisionHint_CappedByTheConfiguredLimit()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), Gemma);

        body["max_tokens"]!.GetValue<int>().ShouldBe(FridgeVisionPrompts.MaxOutputTokens);
    }

    [Fact]
    public void TheModelSlugIsTheOneRequested()
    {
        var body = OpenRouterRequestBuilder.BuildChat(Detect(new AiImagePart(Jpeg, "image/jpeg")), new OpenRouterOptions(), FlashLite);

        body["model"]!.GetValue<string>().ShouldBe(FlashLite);
    }
}
