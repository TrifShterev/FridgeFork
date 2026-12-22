import type { FormError } from './userRecipeForm';

/** DOM ids of the recipe form fields: an error summary links to them, and each field is described by its own error. */
export const urf = {
  title: 'urf-title',
  description: 'urf-description',
  servings: 'urf-servings',
  minutes: 'urf-minutes',
  prepMinutes: 'urf-prep-minutes',
  cookMinutes: 'urf-cook-minutes',
  finalWeight: 'urf-final-weight',
  difficulty: 'urf-difficulty',
  course: 'urf-course',
  cuisine: 'urf-cuisine',
  ingredients: 'urf-ingredients',
  steps: 'urf-steps',
  product: (position: number) => `urf-ingredient-${position}-product`,
  amount: (position: number) => `urf-ingredient-${position}-amount`,
  amountMax: (position: number) => `urf-ingredient-${position}-amount-max`,
  note: (position: number) => `urf-ingredient-${position}-note`,
  step: (position: number) => `urf-step-${position}`,
} as const;

/** The field (or fields) a local problem belongs to; the first one is where the summary link goes. */
export function fieldsOfProblem(problem: FormError): string[] {
  const line = problem.line ?? 0;
  switch (problem.key) {
    case 'title':
      return [urf.title];
    case 'description':
      return [urf.description];
    case 'servings':
      return [urf.servings];
    case 'minutes':
      return [urf.minutes];
    case 'optionalMinutes':
    case 'prepCookTooLong':
      return [urf.prepMinutes, urf.cookMinutes];
    case 'finalWeight':
      return [urf.finalWeight];
    case 'ingredientsCount':
    case 'totalText':
      return [urf.ingredients];
    case 'stepsCount':
      return [urf.steps];
    case 'ingredientProduct':
      return [urf.product(line)];
    case 'ingredientAmount':
      return [urf.amount(line)];
    case 'note':
      return [urf.note(line)];
    case 'stepText':
      return [urf.step(line)];
  }
}

const SIMPLE: Record<string, string> = {
  title: urf.title,
  description: urf.description,
  baseservings: urf.servings,
  servings: urf.servings,
  minutes: urf.minutes,
  prepminutes: urf.prepMinutes,
  cookminutes: urf.cookMinutes,
  finalweightgrams: urf.finalWeight,
  difficulty: urf.difficulty,
  course: urf.course,
  cuisine: urf.cuisine,
  ingredients: urf.ingredients,
  steps: urf.steps,
};

/** Maps one ProblemDetails `errors` key ("Ingredients[1].Quantity.Amount", "Title") to a field id, or null when it has none. */
export function fieldOfServerKey(key: string): string | null {
  const lower = key.toLowerCase();
  const ingredient = /^ingredients\[(\d+)\]\.(.+)$/.exec(lower);
  if (ingredient) {
    const position = Number(ingredient[1]) + 1;
    const rest = ingredient[2] ?? '';
    if (rest.startsWith('productid') || rest.startsWith('product')) return urf.product(position);
    if (rest.includes('amountmax')) return urf.amountMax(position);
    if (rest.includes('amount') || rest.includes('quantity') || rest.includes('unit')) return urf.amount(position);
    if (rest.startsWith('note')) return urf.note(position);
    return null;
  }
  const step = /^steps\[(\d+)\]/.exec(lower);
  if (step) return urf.step(Number(step[1]) + 1);
  return SIMPLE[lower] ?? null;
}

export interface SummaryItem {
  key: string;
  /** The field the item links to, or null for a message that belongs to no field. */
  fieldId: string | null;
  text: string;
}

/** Splits the server's field errors into messages that belong to a field and messages that do not. */
export function serverSummary(errors: Readonly<Record<string, readonly string[]>> | undefined): SummaryItem[] {
  if (errors === undefined) return [];
  return Object.entries(errors).flatMap(([key, messages]) =>
    messages.slice(0, 2).map((text, index) => ({ key: `server-${key}-${index}`, fieldId: fieldOfServerKey(key), text })),
  );
}

/** Moves focus to a field by id (the summary links use it); a field that is gone is ignored. */
export function focusField(id: string): void {
  const element = document.getElementById(id);
  if (!element) return;
  element.scrollIntoView({ block: 'center' });
  element.focus({ preventScroll: true });
}
