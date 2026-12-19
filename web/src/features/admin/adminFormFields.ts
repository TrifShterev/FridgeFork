import type { SummaryItem } from '../userRecipes/formFields';
import type { FormError, FormLanguage } from './recipeForm';

/** DOM ids of the admin recipe form fields (an error summary links to them; each field is described by its own error). */
export const arf = {
  servings: 'arf-servings',
  minutes: 'arf-minutes',
  prepMinutes: 'arf-prep-minutes',
  cookMinutes: 'arf-cook-minutes',
  finalWeight: 'arf-final-weight',
  sourceUrl: 'arf-source-url',
  ingredients: 'arf-ingredients',
  steps: 'arf-steps',
  title: (lang: FormLanguage) => `arf-title-${lang}`,
  description: (lang: FormLanguage) => `arf-description-${lang}`,
  product: (position: number) => `arf-ingredient-${position}-product`,
  amount: (position: number) => `arf-ingredient-${position}-amount`,
  amountMax: (position: number) => `arf-ingredient-${position}-amount-max`,
  note: (position: number, lang: FormLanguage) => `arf-ingredient-${position}-note-${lang}`,
  step: (position: number, lang: FormLanguage) => `arf-step-${position}-${lang}`,
} as const;

/** The field (or fields) a local problem belongs to; the first is where the summary link goes. */
export function fieldsOfProblem(problem: FormError): string[] {
  const line = problem.line ?? 0;
  const lang = problem.lang;
  switch (problem.key) {
    case 'servings':
      return [arf.servings];
    case 'minutes':
      return [arf.minutes];
    case 'optionalMinutes':
      return [arf.prepMinutes, arf.cookMinutes];
    case 'finalWeight':
      return [arf.finalWeight];
    case 'sourceUrl':
      return [arf.sourceUrl];
    case 'title':
      return lang ? [arf.title(lang)] : [];
    case 'description':
      return lang ? [arf.description(lang)] : [];
    case 'ingredientsCount':
      return [arf.ingredients];
    case 'stepsCount':
      return [arf.steps];
    case 'ingredientProduct':
      return [arf.product(line)];
    case 'ingredientAmount':
      return [arf.amount(line)];
    case 'note':
      return lang ? [arf.note(line, lang)] : [];
    case 'stepText':
      return lang ? [arf.step(line, lang)] : [];
  }
}

/** Maps one ProblemDetails `errors` key ("Translations[0].Title", "Ingredients[1].ProductId") to a field id, or null. */
export function fieldOfServerKey(key: string, present: readonly FormLanguage[]): string | null {
  const lower = key.toLowerCase();
  const translation = /^translations\[(\d+)\]\.(\w+)/.exec(lower);
  if (translation) {
    const lang = present[Number(translation[1])];
    if (!lang) return null;
    if (translation[2] === 'title') return arf.title(lang);
    if (translation[2] === 'description') return arf.description(lang);
    return null;
  }
  const ingredient = /^ingredients\[(\d+)\]\.(.+)$/.exec(lower);
  if (ingredient) {
    const position = Number(ingredient[1]) + 1;
    const rest = ingredient[2] ?? '';
    if (rest.startsWith('product')) return arf.product(position);
    if (rest.includes('amountmax')) return arf.amountMax(position);
    if (rest.includes('amount') || rest.includes('quantity') || rest.includes('unit')) return arf.amount(position);
    const note = /^notes\[(\d+)\]/.exec(rest);
    const noteLang = note ? present[Number(note[1])] : undefined;
    return noteLang ? arf.note(position, noteLang) : null;
  }
  const step = /^steps\[(\d+)\](?:\.texts\[(\d+)\])?/.exec(lower);
  if (step) {
    const lang = present[Number(step[2] ?? 0)];
    return lang ? arf.step(Number(step[1]) + 1, lang) : null;
  }
  switch (lower) {
    case 'baseservings':
      return arf.servings;
    case 'minutes':
      return arf.minutes;
    case 'prepminutes':
      return arf.prepMinutes;
    case 'cookminutes':
      return arf.cookMinutes;
    case 'finalweightgrams':
      return arf.finalWeight;
    case 'sourceurl':
      return arf.sourceUrl;
    default:
      return null;
  }
}

/** The server's field errors as summary items (the ones with a field also show under it). */
export function adminServerSummary(
  errors: Readonly<Record<string, readonly string[]>> | undefined,
  present: readonly FormLanguage[],
): SummaryItem[] {
  if (errors === undefined) return [];
  return Object.entries(errors).flatMap(([key, messages]) =>
    messages.slice(0, 2).map((text, index) => ({ key: `server-${key}-${index}`, fieldId: fieldOfServerKey(key, present), text })),
  );
}
