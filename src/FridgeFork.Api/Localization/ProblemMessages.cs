namespace FridgeFork.Api.Localization;

/// <summary>
/// Marker for the Problem Details texts in <c>ProblemMessages.resx</c> (English, neutral), <c>.bg.resx</c> and
/// <c>.fi.resx</c>. Resolved with <c>IStringLocalizer&lt;ProblemMessages&gt;</c> in the request's UI culture.
/// </summary>
internal sealed class ProblemMessages
{
    public const string TitleBadRequest = "Title.BadRequest";
    public const string TitleValidation = "Title.Validation";
    public const string TitleUnauthorized = "Title.Unauthorized";
    public const string TitleForbidden = "Title.Forbidden";
    public const string TitleNotFound = "Title.NotFound";
    public const string TitleMethodNotAllowed = "Title.MethodNotAllowed";
    public const string TitleConflict = "Title.Conflict";
    public const string TitlePreconditionFailed = "Title.PreconditionFailed";
    public const string TitlePayloadTooLarge = "Title.PayloadTooLarge";
    public const string TitleUnsupportedMediaType = "Title.UnsupportedMediaType";
    public const string TitleTooManyRequests = "Title.TooManyRequests";
    public const string TitleServerError = "Title.ServerError";
    public const string TitleServiceUnavailable = "Title.ServiceUnavailable";
    public const string TitlePrelaunch = "Title.Prelaunch";
    public const string DetailPrelaunch = "Detail.Prelaunch";
    public const string TitleCatalogueNotReady = "Title.CatalogueNotReady";
    public const string DetailCatalogueNotReady = "Detail.CatalogueNotReady";
    public const string TitleRecipeNotFound = "Title.RecipeNotFound";
    public const string TitleCountMismatch = "Title.CountMismatch";
    public const string DetailCountMismatch = "Detail.CountMismatch";
}
