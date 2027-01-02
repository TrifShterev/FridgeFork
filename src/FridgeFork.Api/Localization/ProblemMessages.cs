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
    public const string TitleFridgeFull = "Title.FridgeFull";
    public const string TitlePreconditionFailed = "Title.PreconditionFailed";
    public const string TitlePayloadTooLarge = "Title.PayloadTooLarge";
    public const string TitleUnsupportedMediaType = "Title.UnsupportedMediaType";
    public const string TitleTooManyRequests = "Title.TooManyRequests";
    public const string TitleServerError = "Title.ServerError";
    public const string TitleServiceUnavailable = "Title.ServiceUnavailable";
    public const string TitlePaymentProviderError = "Title.PaymentProviderError";
    public const string TitleBillingBusy = "Title.BillingBusy";
    public const string TitleTaxNotConfigured = "Title.TaxNotConfigured";
    public const string DetailTaxNotConfigured = "Detail.TaxNotConfigured";
    public const string TitleBillingCountryUnsupported = "Title.BillingCountryUnsupported";
    public const string DetailBillingCountryUnsupported = "Detail.BillingCountryUnsupported";
    public const string TitlePrelaunch = "Title.Prelaunch";
    public const string DetailPrelaunch = "Detail.Prelaunch";
    public const string TitleCatalogueNotReady = "Title.CatalogueNotReady";
    public const string DetailCatalogueNotReady = "Detail.CatalogueNotReady";
    public const string TitleRecipeNotFound = "Title.RecipeNotFound";
    public const string TitleCountMismatch = "Title.CountMismatch";
    public const string DetailCountMismatch = "Detail.CountMismatch";
    public const string ValidationUnsupportedValue = "Validation.UnsupportedValue";
    public const string TitleInvalidCredentials = "Title.InvalidCredentials";
    public const string TitleInvalidCode = "Title.InvalidCode";
    public const string TitleInvalidChallenge = "Title.InvalidChallenge";
    public const string TitleTurnstileFailed = "Title.TurnstileFailed";
    public const string TitleSessionExpired = "Title.SessionExpired";
    public const string TitleLockedOut = "Title.LockedOut";
    public const string DetailLockedOut = "Detail.LockedOut";
    public const string TitleInvalidOrigin = "Title.InvalidOrigin";
    public const string TitleInvalidToken = "Title.InvalidToken";
    public const string DetailInvalidToken = "Detail.InvalidToken";
    public const string TitlePreconditionRequired = "Title.PreconditionRequired";
    public const string DetailPreconditionRequired = "Detail.PreconditionRequired";
    public const string TitleUnsupportedLanguage = "Title.UnsupportedLanguage";
    public const string DetailUnsupportedLanguage = "Detail.UnsupportedLanguage";
    public const string TitleUserRecipeLimit = "Title.UserRecipeLimit";
    public const string DetailUserRecipeLimit = "Detail.UserRecipeLimit";
    public const string TitleTranslationFailed = "Title.TranslationFailed";
    public const string DetailTranslationFailed = "Detail.TranslationFailed";
    public const string TitleCommentLimit = "Title.CommentLimit";
    public const string DetailCommentLimit = "Detail.CommentLimit";
    public const string TitleCommentUnavailable = "Title.CommentUnavailable";
    public const string TitleWrongPassword = "Title.WrongPassword";
    public const string TitleWrongCode = "Title.WrongCode";
    public const string TitleSmsSendLimit = "Title.SmsSendLimit";
    public const string DetailSmsSendLimit = "Detail.SmsSendLimit";
    public const string DetailTwoFactorSmsNotAllowedForRole = "Detail.TwoFactorSmsNotAllowedForRole";
    public const string TitleEmailUnavailable = "Title.EmailUnavailable";
    public const string DetailEmailUnavailable = "Detail.EmailUnavailable";
    public const string TitleScanQuotaExceeded = "Title.ScanQuotaExceeded";
    public const string DetailScanQuotaExceeded = "Detail.ScanQuotaExceeded";
    public const string TitleScanUnavailable = "Title.ScanUnavailable";
    public const string DetailScanUnavailable = "Detail.ScanUnavailable";
    public const string TitleScanAlreadyConfirmed = "Title.ScanAlreadyConfirmed";
    public const string TitleScanNotConfirmable = "Title.ScanNotConfirmable";
    public const string TitleInvalidImage = "Title.InvalidImage";
    public const string DetailFeatureRequiresPro = "Detail.FeatureRequiresPro";
    public const string DetailFeatureDisabled = "Detail.FeatureDisabled";
    public const string TitleFeatureInBeta = "Title.FeatureInBeta";
    public const string DetailFeatureInBeta = "Detail.FeatureInBeta";
    public const string TitleSpinQuotaExceeded = "Title.SpinQuotaExceeded";
    public const string DetailSpinQuotaExceeded = "Detail.SpinQuotaExceeded";
    public const string TitleSavedLimitReached = "Title.SavedLimitReached";
    public const string TitleCompanyUserLimitReached = "Title.CompanyUserLimitReached";
    public const string TitlePlannerHorizonExceeded = "Title.PlannerHorizonExceeded";
    public const string TitleMealPlanDayFull = "Title.MealPlanDayFull";
    public const string TitleFridgeNameTaken = "Title.FridgeNameTaken";
    public const string TitleMainFridge = "Title.MainFridge";
    public const string TitleOrganizationSubscription = "Title.OrganizationSubscription";
    public const string TitleNoCompanyAdmin = "Title.NoCompanyAdmin";
    public const string TitleLastOwnerWithSubscription = "Title.LastOwnerWithSubscription";
    public const string DetailLastOwnerWithSubscription = "Detail.LastOwnerWithSubscription";
    public const string TitleBusinessSubscriptionExists = "Title.BusinessSubscriptionExists";
    public const string TitleBusinessSubscriptionEnding = "Title.BusinessSubscriptionEnding";

    /// <summary>{0} = the end (UTC).</summary>
    public const string DetailBusinessSubscriptionEnding = "Detail.BusinessSubscriptionEnding";
    public const string TitleNoBusinessSubscription = "Title.NoBusinessSubscription";
    public const string TitleOrganizationInactive = "Title.OrganizationInactive";
    public const string TitleRatingOwnRecipe = "Title.RatingOwnRecipe";
    public const string TitleUserHasAdminHistory = "Title.UserHasAdminHistory";
    public const string TitleLegalAcceptanceRequired = "Title.LegalAcceptanceRequired";
    public const string DetailLegalAcceptanceRequired = "Detail.LegalAcceptanceRequired";
}
