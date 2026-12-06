namespace FridgeFork.Domain.Ai;

public enum AiExecutionMode { Sync = 1, Batch = 2 }

public enum AiModelSource { Seeded = 1, Added = 2 }

public enum AiCallTier { Primary = 1, Fallback = 2, Test = 3 }

public enum AiCallOutcome
{
    Success = 1,
    HttpError = 2,
    Timeout = 3,
    SchemaInvalid = 4,
    Truncated = 5,
    Blocked = 6,
    Budget = 7,
    Disabled = 8,
    TransportError = 9,
}

public enum AiCallSource { Api = 1, Importer = 2 }
