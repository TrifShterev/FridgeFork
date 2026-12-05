namespace FridgeFork.Application.Translation.Ai;

/// <summary>
/// The one port through which Application talks to a language model for structured (JSON) answers.
/// Implementations live only in <c>Infrastructure/Ai</c>: the Gemini REST client, and the deterministic fake that
/// is registered by default. The model gets no tools and no data access: one system instruction (fixed text plus
/// fixed glossary data), one user turn (the JSON payload with all source text), and a strict response schema.
/// </summary>
public interface IStructuredAiClient
{
    /// <summary>
    /// Sends one request and returns the raw JSON text of the answer. The caller parses and validates it: nothing
    /// in the answer is trusted. Throws <see cref="AiClientException"/> on provider or transport failure after
    /// retries, and <see cref="AiBudgetExceededException"/> when a configured request budget is used up.
    /// </summary>
    Task<AiJsonResponse> GenerateJsonAsync(AiJsonRequest request, CancellationToken cancellationToken = default);
}

/// <summary>What the request is for. Used for logging, and by the fake to know which payload it was sent.</summary>
public enum AiTask
{
    TranslateRecipes = 0,
    TranslateProducts = 1,
    ClassifyRecipes = 2,
    ClassifyProducts = 3,
    ClassifyProductDiets = 4,
    ClassifyRecipeDiets = 5,

    /// <summary>Language detection plus translation of one user recipe into the two other languages, in one call (synchronous, instant model).</summary>
    TranslateUserRecipe = 6,

    /// <summary>Choosing the stock photo that shows each recipe's dish from a short list of candidates, for up to 20 recipes per call (synchronous, classification model).</summary>
    PickRecipePhoto = 7,

    /// <summary>Turning English free-text ingredient lines into structured rows, plus course, cuisine, difficulty, time and servings, for up to 25 recipes per call (synchronous, classification model).</summary>
    StructureRecipes = 8,

    /// <summary>Listing the food products visible in one fridge photo (SnapMyFridge). Sends an image; synchronous, user-facing, vision model.</summary>
    DetectFridgeProducts = 9,

    /// <summary>Drafting web-shop search terms and typical pack sizes for catalogue products (Smart Shopping Basket). Offline batch only, never at request time.</summary>
    DraftShopHints = 10,
}

/// <summary>One image sent with a request (vision tasks). The bytes are never logged.</summary>
public sealed record AiImagePart(ReadOnlyMemory<byte> Bytes, string ContentType);

/// <summary>
/// One structured-output request.
/// <list type="bullet">
/// <item><c>SystemInstruction</c> is built only from fixed templates and fixed data (glossary, vocabulary). It never
/// contains user or source text.</item>
/// <item><c>UserContent</c> is the JSON payload (see <c>Translation.Wire</c>). All source text goes here.</item>
/// <item><c>ResponseSchema</c> is sent to the provider as its response schema.</item>
/// <item><c>MaxOutputTokens</c> is a hint, which the client caps with its own configured limit.</item>
/// <item><c>Tier</c> picks the model. <see cref="AiModelTier.Primary"/> (the default) is the task's own model, with the
/// client's automatic one-shot fallback. <see cref="AiModelTier.Fallback"/> sends the request straight to the configured
/// fallback model, with no further fallback: the caller asks for it when its own check of a valid answer fails.</item>
/// </list>
/// </summary>
public sealed record AiJsonRequest(
    AiTask Task,
    string SystemInstruction,
    string UserContent,
    AiSchema ResponseSchema,
    int MaxOutputTokens,
    AiModelTier Tier = AiModelTier.Primary,
    IReadOnlyList<AiImagePart>? Images = null);

/// <summary>Which model a request asks for. See <see cref="AiJsonRequest"/>.</summary>
public enum AiModelTier
{
    /// <summary>The task's own model. A failed or schema-invalid answer is retried once on the fallback model by the client.</summary>
    Primary = 0,

    /// <summary>
    /// The configured fallback model (<c>Ai:OpenRouter:FallbackModel</c>), straight away. The client throws
    /// <see cref="AiFallbackUnavailableException"/> without sending anything when there is no distinct fallback model.
    /// </summary>
    Fallback = 1,
}

/// <summary>How the model stopped.</summary>
public enum AiFinishReason
{
    /// <summary>A normal stop: the answer is complete.</summary>
    Completed = 0,

    /// <summary>The output-token limit was hit, so the JSON is cut off.</summary>
    Truncated = 1,

    /// <summary>The provider blocked the prompt or the answer (safety, recitation, prohibited content, ...).</summary>
    Blocked = 2,

    /// <summary>Any other reason, or no candidate at all.</summary>
    Other = 3,
}

/// <summary>
/// The raw answer. <c>Json</c> is untrusted text: parse it with <c>AiJson</c> and validate every field.
/// <c>FromFallback</c> is true when the client already had to retry the request on the fallback model (or the request asked
/// for it), so a caller must not send the same work to the fallback model again.
/// </summary>
/// <remarks><c>Model</c> is the model slug the request was sent to (null when unknown). Token counts and the provider's reported cost are in <c>Usage</c>.</remarks>
public sealed record AiJsonResponse(string Json, AiFinishReason FinishReason, AiUsage Usage, bool FromFallback = false, string? Model = null);

/// <summary>The provider or transport failed after retries (HTTP error, timeout, bad envelope, not configured).</summary>
public class AiClientException : Exception
{
    public AiClientException()
    {
    }

    public AiClientException(string message)
        : base(message)
    {
    }

    public AiClientException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>The HTTP status code, when the provider answered with an error.</summary>
    public int? StatusCode { get; init; }
}

/// <summary>
/// <see cref="AiModelTier.Fallback"/> was requested but the client has no fallback model to use (none configured, it
/// equals the primary model, or the provider has no second model). No request was sent.
/// </summary>
public sealed class AiFallbackUnavailableException : AiClientException
{
    public AiFallbackUnavailableException()
    {
    }

    public AiFallbackUnavailableException(string message)
        : base(message)
    {
    }

    public AiFallbackUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// A configured budget (requests per day, or later the monthly web-search cap) is used up. No request was sent.
/// The importer stops and resumes on a later run.
/// </summary>
public sealed class AiBudgetExceededException : AiClientException
{
    public AiBudgetExceededException()
    {
    }

    public AiBudgetExceededException(string message)
        : base(message)
    {
    }

    public AiBudgetExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
