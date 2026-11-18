import type { TFunction } from 'i18next';
import { isApiError, type ApiError } from '../../api/problem';

/** The language name in the UI language ("Swedish", "шведски", "ruotsi"), or null when it cannot be named ("xx" = unknown). */
export function languageDisplayName(uiLang: string, code: string | undefined): string | null {
  if (code === undefined || code === '' || code.toLowerCase() === 'xx') return null;
  try {
    const name = new Intl.DisplayNames([uiLang], { type: 'language', fallback: 'none' }).of(code);
    return name !== undefined && name !== '' ? name : null;
  } catch {
    return null;
  }
}

/** The "we don't support {{language}} yet" sentence for a 422 unsupported-language problem. */
export function describeUnsupportedLanguage(t: TFunction, uiLang: string, error: ApiError): string {
  const name = languageDisplayName(uiLang, error.problem.detectedLanguage);
  return name === null
    ? t('userRecipes.errors.unsupportedLanguageUnknown')
    : t('userRecipes.errors.unsupportedLanguage', { language: name });
}

export function isUnsupportedLanguage(error: unknown): error is ApiError {
  return isApiError(error) && error.kind === 'unsupported-language';
}

export function isDailyLimit(error: unknown): error is ApiError {
  return isApiError(error) && error.kind === 'user-recipe-limit';
}

/** The server's own validation messages (already in the request language), a few at most. */
export function validationMessages(error: unknown): string[] {
  if (!isApiError(error) || error.problem.errors === undefined) return [];
  return Object.values(error.problem.errors).flat().slice(0, 3);
}

/**
 * Translated message for a failed user-recipe or submission call. Branches on the Problem Details
 * `type` (and the 409 `code`), never on `title`.
 */
export function describeUserRecipeError(t: TFunction, uiLang: string, error: unknown): string {
  if (!isApiError(error)) return t('errors.generic');
  // The e-mail must be confirmed before a recipe can be sent (403 code=email-not-confirmed).
  if (error.status === 403 && error.problem.code === 'email-not-confirmed') return t('userRecipes.errors.emailNotConfirmed');
  switch (error.kind) {
    case 'network':
      return t('errors.network');
    case 'unsupported-language':
      return describeUnsupportedLanguage(t, uiLang, error);
    case 'user-recipe-limit':
      return t('userRecipes.errors.limit', { limit: error.problem.limit ?? 0 });
    case 'translation-failed':
      return t('userRecipes.errors.translationFailed');
    case 'precondition-failed':
      return t('userRecipes.errors.stale');
    case 'precondition-required':
      return t('userRecipes.errors.preconditionRequired');
    case 'not-found':
      return t('userRecipes.errors.notFound');
    case 'forbidden':
      return t('userRecipes.errors.forbidden');
    case 'validation':
      return t('userRecipes.errors.validation');
    default:
      break;
  }
  if (error.status === 409) {
    switch (error.problem.code) {
      case 'recipe-not-editable':
        return t('userRecipes.errors.notEditable');
      case 'recipe-not-pending':
        return t('userRecipes.errors.notPending');
      case 'translation-missing':
        return t('userRecipes.errors.translationMissing');
      case 'translation-not-missing':
        return t('userRecipes.errors.translationNotMissing');
      case 'source-language-mismatch':
        return t('userRecipes.errors.sourceLanguageMismatch');
      case 'recipe-not-approved':
        return t('userRecipes.errors.recipeNotApproved');
      case 'visibility-unchanged':
        return t('userRecipes.errors.visibilityUnchanged');
      case 'no-visibility-request':
        return t('userRecipes.errors.noVisibilityRequest');
      default:
        return t('userRecipes.errors.conflict');
    }
  }
  if (error.status === 401) return t('errors.sessionExpired');
  if (error.status === 403) return t('userRecipes.errors.forbidden');
  if (error.status === 404) return t('userRecipes.errors.notFound');
  if (error.status === 400) return t('userRecipes.errors.validation');
  if (error.status === 429) return t('errors.rateLimited');
  return t('errors.generic');
}
