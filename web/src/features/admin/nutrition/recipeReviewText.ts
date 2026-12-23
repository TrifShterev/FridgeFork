import type { TFunction } from 'i18next';
import type { AdminRecipeReviewReasonDto } from '../../../api/generated/model/adminRecipeReviewReasonDto';
import { isApiError } from '../../../api/problem';
import type { Language } from '../../../i18n/languages';
import { describeAdminError } from '../adminErrors';
import { formatNumber } from './nutritionHelpers';

/** One plausibility reason in words. The details are null while the recipe waits for a recalculation: no numbers then. */
export function reviewReasonText(t: TFunction, lang: Language, reason: AdminRecipeReviewReasonDto, servings: number | null): string {
  const { value } = reason;
  switch (reason.rule) {
    case 'dominantLine': {
      if (value === null) return t('admin.nutrition.review.reason.dominantUnknown');
      const share = new Intl.NumberFormat(lang, { style: 'percent', maximumFractionDigits: 0 }).format(value);
      return reason.productName
        ? t('admin.nutrition.review.reason.dominant', { name: reason.productName, share })
        : t('admin.nutrition.review.reason.dominantUnnamed', { share });
    }
    case 'energyPerServing': {
      if (value === null) return t('admin.nutrition.review.reason.perServingUnknown');
      const kcal = formatNumber(lang, value, 0);
      return servings === null
        ? t('admin.nutrition.review.reason.perServingNoCount', { kcal })
        : t('admin.nutrition.review.reason.perServing', { kcal, count: servings });
    }
    case 'energyDensity':
      return value === null
        ? t('admin.nutrition.review.reason.densityUnknown')
        : t('admin.nutrition.review.reason.density', { kcal: formatNumber(lang, value, 0) });
    case 'outOfRange':
      return value === null
        ? t('admin.nutrition.review.reason.outOfRangeUnknown')
        : t('admin.nutrition.review.reason.outOfRange', { kcal: formatNumber(lang, value, 0) });
  }
}

/** A translated message for a failed accept / undo. Branches on `code`, never on `title`. */
export function describeReviewError(t: TFunction, error: unknown): string {
  if (isApiError(error)) {
    switch (error.problem.code) {
      case 'nutrition-changed':
        return t('admin.nutrition.review.errors.changed');
      case 'nutrition-not-acceptable':
        return t('admin.nutrition.review.errors.notAcceptable');
      case 'nutrition-nothing-to-accept':
        return t('admin.nutrition.review.errors.nothingToAccept');
      case 'nutrition-not-calculated':
        return t('admin.nutrition.review.errors.notCalculated');
      case 'nutrition-review-unavailable':
        return t('admin.nutrition.errors.unavailable');
    }
  }
  return describeAdminError(t, error);
}
