namespace FridgeFork.Domain.Ai;

/// <summary>A model the AI provider offers and the admin may route features to.</summary>
public class AiModel
{
    public Guid Id { get; set; }

    /// <summary>Provider name, for example "OpenRouter" (max 32).</summary>
    public string Provider { get; set; } = "OpenRouter";

    /// <summary>Provider model id (unique, max 140). For batch-only models this is the ":batch" id.</summary>
    public string Slug { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public AiModelSource Source { get; set; } = AiModelSource.Added;

    public int? ContextLength { get; set; }

    /// <summary>JSON array of input modalities, for example ["text","image"].</summary>
    public string InputModalitiesJson { get; set; } = "[]";

    /// <summary>JSON array of supported request parameters.</summary>
    public string SupportedParametersJson { get; set; } = "[]";

    public decimal? PromptPricePerMillionUsd { get; set; }

    public decimal? CompletionPricePerMillionUsd { get; set; }

    public decimal? ImagePriceUsd { get; set; }

    public decimal? RequestPriceUsd { get; set; }

    /// <summary>True when the provider lists a ":batch" id, or the slug is the batch id.</summary>
    public bool BatchCapable { get; set; }

    public bool SendsTemperature { get; set; } = true;

    public bool DisableReasoning { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? RefreshedAt { get; set; }

    public byte[] RowVersion { get; set; } = [];
}
