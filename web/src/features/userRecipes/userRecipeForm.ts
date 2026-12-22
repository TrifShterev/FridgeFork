import { Course } from '../../api/generated/model/course';
import { Difficulty } from '../../api/generated/model/difficulty';
import type { Language } from '../../api/generated/model/language';
import type { MyRecipeDto } from '../../api/generated/model/myRecipeDto';
import { Visibility } from '../../api/generated/model/visibility';
import { Unit } from '../../api/generated/model/unit';
import type { UserRecipeIngredientRequest } from '../../api/generated/model/userRecipeIngredientRequest';
import type { UserRecipeWriteRequest } from '../../api/generated/model/userRecipeWriteRequest';
import { AMOUNTLESS_UNITS, nextKey, parseDecimal } from '../admin/recipeForm';

/** Limits the API enforces (the server validates everything again). */
export const LIMITS = {
  title: 120,
  description: 500,
  note: 200,
  step: 1000,
  ingredients: 40,
  steps: 30,
  totalText: 10_000,
  minutes: 10_080,
  servings: 100,
} as const;

const LINE_BREAK = /[\r\n]/;

export interface IngredientLine {
  key: string;
  productId: string;
  productName: string;
  unit: Unit;
  amount: string;
  amountMax: string;
  isOptional: boolean;
  note: string;
}

export interface StepLine {
  key: string;
  text: string;
}

/** What the author asks for; a reviewer still approves it. */
export type RequestedVisibility = typeof Visibility.private | typeof Visibility.public;

export interface UserRecipeFormState {
  visibility: RequestedVisibility;
  title: string;
  description: string;
  baseServings: string;
  minutes: string;
  prepMinutes: string;
  cookMinutes: string;
  /** Final weight after cooking in grams; empty clears it. */
  finalWeightGrams: string;
  difficulty: string;
  course: string;
  cuisine: string;
  ingredients: IngredientLine[];
  steps: StepLine[];
}

export function emptyIngredient(): IngredientLine {
  return { key: nextKey(), productId: '', productName: '', unit: Unit.gram, amount: '', amountMax: '', isOptional: false, note: '' };
}

export function emptyStep(): StepLine {
  return { key: nextKey(), text: '' };
}

export function emptyForm(): UserRecipeFormState {
  return {
    visibility: Visibility.private,
    title: '',
    description: '',
    baseServings: '4',
    minutes: '',
    prepMinutes: '',
    cookMinutes: '',
    finalWeightGrams: '',
    difficulty: '',
    course: '',
    cuisine: '',
    ingredients: [emptyIngredient()],
    steps: [emptyStep()],
  };
}

function numberText(value: number | null | undefined): string {
  return value === null || value === undefined ? '' : String(value);
}

/** The form values for an existing recipe (its source-language content). */
export function recipeToForm(recipe: MyRecipeDto): UserRecipeFormState {
  return {
    visibility: recipe.requestedVisibility === Visibility.public || recipe.status === 'public' ? Visibility.public : Visibility.private,
    title: recipe.title,
    description: recipe.description ?? '',
    baseServings: String(recipe.baseServings),
    minutes: String(recipe.minutes),
    prepMinutes: numberText(recipe.prepMinutes),
    cookMinutes: numberText(recipe.cookMinutes),
    finalWeightGrams: numberText(recipe.finalWeightGrams),
    difficulty: recipe.difficulty ?? '',
    course: recipe.course ?? '',
    cuisine: recipe.cuisine ?? '',
    ingredients: recipe.ingredients.map((ingredient) => ({
      key: nextKey(),
      productId: ingredient.productId,
      productName: ingredient.productName,
      unit: ingredient.quantity.unit,
      amount: numberText(ingredient.quantity.amount),
      amountMax: numberText(ingredient.quantity.amountMax),
      isOptional: ingredient.isOptional,
      note: ingredient.note ?? '',
    })),
    steps: recipe.steps.map((text) => ({ key: nextKey(), text })),
  };
}

export type FormErrorKey =
  | 'title'
  | 'description'
  | 'servings'
  | 'minutes'
  | 'optionalMinutes'
  | 'finalWeight'
  | 'prepCookTooLong'
  | 'ingredientsCount'
  | 'ingredientProduct'
  | 'ingredientAmount'
  | 'note'
  | 'stepsCount'
  | 'stepText'
  | 'totalText';

export interface FormError {
  key: FormErrorKey;
  /** Which 1-based line the problem is on. */
  line?: number;
}

function wholeNumber(text: string, max: number): number | null {
  const value = parseDecimal(text);
  return value !== null && Number.isInteger(value) && value <= max ? value : null;
}

/**
 * Builds the request, or the list of problems that stop it. `lang` is the language the author writes in
 * (the UI language for a new recipe, the recipe's source language for an edit).
 */
export function formToRequest(
  form: UserRecipeFormState,
  lang: Language,
): { request: UserRecipeWriteRequest } | { errors: FormError[] } {
  const errors: FormError[] = [];

  const title = form.title.trim();
  if (title === '' || title.length > LIMITS.title || LINE_BREAK.test(title)) errors.push({ key: 'title' });
  const description = form.description.trim();
  if (description.length > LIMITS.description) errors.push({ key: 'description' });

  const baseServings = wholeNumber(form.baseServings, LIMITS.servings);
  if (baseServings === null) errors.push({ key: 'servings' });
  const minutes = wholeNumber(form.minutes, LIMITS.minutes);
  if (minutes === null) errors.push({ key: 'minutes' });
  const prepMinutes = form.prepMinutes.trim() === '' ? null : wholeNumber(form.prepMinutes, LIMITS.minutes);
  const finalWeightText = form.finalWeightGrams.trim();
  const finalWeightGrams = finalWeightText === '' ? null : wholeNumber(finalWeightText, 20_000);
  if (finalWeightText !== '' && (finalWeightGrams === null || finalWeightGrams < 1)) errors.push({ key: 'finalWeight' });
  const cookMinutes = form.cookMinutes.trim() === '' ? null : wholeNumber(form.cookMinutes, LIMITS.minutes);
  if ((form.prepMinutes.trim() !== '' && prepMinutes === null) || (form.cookMinutes.trim() !== '' && cookMinutes === null)) {
    errors.push({ key: 'optionalMinutes' });
  } else if (minutes !== null && ((prepMinutes ?? 0) > minutes || (cookMinutes ?? 0) > minutes)) {
    errors.push({ key: 'prepCookTooLong' });
  }

  if (form.ingredients.length < 1 || form.ingredients.length > LIMITS.ingredients) errors.push({ key: 'ingredientsCount' });
  if (form.steps.length < 1 || form.steps.length > LIMITS.steps) errors.push({ key: 'stepsCount' });

  let totalText = title.length + description.length;
  const ingredients: UserRecipeIngredientRequest[] = [];
  form.ingredients.forEach((line, index) => {
    const position = index + 1;
    if (line.productId === '') errors.push({ key: 'ingredientProduct', line: position });
    let amount: number | null = null;
    let amountMax: number | null = null;
    if (!AMOUNTLESS_UNITS.has(line.unit)) {
      amount = parseDecimal(line.amount);
      amountMax = line.amountMax.trim() === '' ? null : parseDecimal(line.amountMax);
      const maxInvalid = line.amountMax.trim() !== '' && (amountMax === null || (amount !== null && amountMax < amount));
      if (amount === null || maxInvalid) errors.push({ key: 'ingredientAmount', line: position });
    }
    const note = line.note.trim();
    if (note.length > LIMITS.note) errors.push({ key: 'note', line: position });
    totalText += note.length;
    ingredients.push({
      productId: line.productId,
      quantity: {
        unit: line.unit,
        ...(amount !== null ? { amount } : {}),
        ...(amountMax !== null ? { amountMax } : {}),
      },
      isOptional: line.isOptional,
      note: note === '' ? null : note,
    });
  });

  const steps: string[] = [];
  form.steps.forEach((step, index) => {
    const text = step.text.trim();
    if (text === '' || text.length > LIMITS.step) errors.push({ key: 'stepText', line: index + 1 });
    totalText += text.length;
    steps.push(text);
  });

  if (totalText > LIMITS.totalText) errors.push({ key: 'totalText' });
  if (errors.length > 0 || baseServings === null || minutes === null) return { errors };

  const course = Object.values(Course).find((value) => value === form.course) ?? null;
  const difficulty = Object.values(Difficulty).find((value) => value === form.difficulty) ?? null;

  return {
    request: {
      lang,
      visibility: form.visibility,
      title,
      description: description === '' ? null : description,
      baseServings,
      minutes,
      prepMinutes,
      cookMinutes,
      finalWeightGrams,
      difficulty,
      course,
      cuisine: form.cuisine.trim() === '' ? null : form.cuisine.trim().toLowerCase(),
      ingredients,
      steps,
    },
  };
}
