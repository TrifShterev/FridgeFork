import type { AdminRecipeResponse } from '../../api/generated/model/adminRecipeResponse';
import type { AdminRecipeWriteRequest } from '../../api/generated/model/adminRecipeWriteRequest';
import { Course } from '../../api/generated/model/course';
import { Difficulty } from '../../api/generated/model/difficulty';
import { Language } from '../../api/generated/model/language';
import type { LocalizedTextDto } from '../../api/generated/model/localizedTextDto';
import type { TranslationStatus } from '../../api/generated/model/translationStatus';
import { Unit } from '../../api/generated/model/unit';
import { Visibility } from '../../api/generated/model/visibility';

export const FORM_LANGUAGES = [Language.bg, Language.en, Language.fi] as const;
export type FormLanguage = (typeof FORM_LANGUAGES)[number];

export const MAX_ITEMS = 100;
export const LIMITS = { finalWeight: 20_000, title: 200, description: 1000, step: 4000, note: 400, minutes: 10_080, servings: 100 } as const;

/** Units that carry no amount. */
export const AMOUNTLESS_UNITS: ReadonlySet<Unit> = new Set([Unit.toTaste, Unit.unspecified]);

export type PerLanguage<T> = Record<FormLanguage, T>;

export interface TranslationForm {
  /** True when the language is part of the recipe (existing, or the admin added it). The source language is always present. */
  present: boolean;
  /** The language existed on the server when the form was loaded (it cannot be removed). */
  existing: boolean;
  /** The server status when it existed, for the "stays reviewed" hint. */
  status: TranslationStatus | null;
  title: string;
  description: string;
  approve: boolean;
}

export interface IngredientForm {
  key: string;
  productId: string;
  productName: string;
  unit: Unit;
  amount: string;
  amountMax: string;
  isOptional: boolean;
  notes: PerLanguage<string>;
}

export interface StepForm {
  key: string;
  texts: PerLanguage<string>;
}

export interface RecipeFormState {
  /** The language the recipe was written in: BG for the catalogue and new recipes, the author's language for a user recipe. */
  sourceLang: FormLanguage;
  baseServings: string;
  minutes: string;
  prepMinutes: string;
  /** Final weight after cooking in grams; empty clears it. */
  finalWeightGrams: string;
  cookMinutes: string;
  difficulty: string;
  course: string;
  cuisine: string;
  /** '' keeps the current visibility (null in the request). */
  visibility: string;
  sourceUrl: string;
  translations: PerLanguage<TranslationForm>;
  ingredients: IngredientForm[];
  steps: StepForm[];
}

let keyCounter = 0;
export function nextKey(): string {
  keyCounter += 1;
  return `k${keyCounter}`;
}

function emptyPerLanguage(): PerLanguage<string> {
  return { bg: '', en: '', fi: '' };
}

export function emptyIngredient(): IngredientForm {
  return {
    key: nextKey(),
    productId: '',
    productName: '',
    unit: Unit.gram,
    amount: '',
    amountMax: '',
    isOptional: false,
    notes: emptyPerLanguage(),
  };
}

export function emptyStep(): StepForm {
  return { key: nextKey(), texts: emptyPerLanguage() };
}

function emptyTranslation(lang: FormLanguage, sourceLang: FormLanguage): TranslationForm {
  return { present: lang === sourceLang, existing: false, status: null, title: '', description: '', approve: false };
}

export function emptyRecipeForm(sourceLang: FormLanguage = Language.bg): RecipeFormState {
  return {
    sourceLang,
    baseServings: '4',
    minutes: '',
    prepMinutes: '',
    finalWeightGrams: '',
    cookMinutes: '',
    difficulty: '',
    course: '',
    cuisine: '',
    visibility: Visibility.private,
    sourceUrl: '',
    translations: {
      bg: emptyTranslation('bg', sourceLang),
      en: emptyTranslation('en', sourceLang),
      fi: emptyTranslation('fi', sourceLang),
    },
    ingredients: [emptyIngredient()],
    steps: [emptyStep()],
  };
}

function textFor(texts: readonly LocalizedTextDto[], lang: Language): string {
  return texts.find((entry) => entry.lang === lang)?.text ?? '';
}

function numberText(value: number | null | undefined): string {
  return value === null || value === undefined ? '' : String(value);
}

/** The form values for an existing recipe. `uiLang` picks the product name shown on each line. */
export function recipeToForm(recipe: AdminRecipeResponse, uiLang: Language): RecipeFormState {
  const form = emptyRecipeForm(recipe.sourceLang);
  const { translations } = form;
  for (const lang of FORM_LANGUAGES) {
    const found = recipe.translations.find((entry) => entry.lang === lang);
    if (found) {
      translations[lang] = {
        present: true,
        existing: true,
        status: found.status,
        title: found.title,
        description: found.description ?? '',
        approve: false,
      };
    }
  }
  return {
    ...form,
    baseServings: String(recipe.baseServings),
    minutes: String(recipe.minutes),
    prepMinutes: numberText(recipe.prepMinutes),
    finalWeightGrams: numberText(recipe.finalWeightGrams),
    cookMinutes: numberText(recipe.cookMinutes),
    difficulty: recipe.difficulty ?? '',
    course: recipe.course ?? '',
    cuisine: recipe.cuisine ?? '',
    visibility: '',
    sourceUrl: recipe.sourceUrl ?? '',
    translations,
    ingredients: recipe.ingredients.map((ingredient) => ({
      key: nextKey(),
      productId: ingredient.productId,
      productName:
        ingredient.productNames.find((entry) => entry.lang === uiLang)?.name ??
        ingredient.productNames[0]?.name ??
        ingredient.productId,
      unit: ingredient.quantity.unit,
      amount: numberText(ingredient.quantity.amount),
      amountMax: numberText(ingredient.quantity.amountMax),
      isOptional: ingredient.isOptional,
      notes: {
        bg: textFor(ingredient.notes, Language.bg),
        en: textFor(ingredient.notes, Language.en),
        fi: textFor(ingredient.notes, Language.fi),
      },
    })),
    steps: recipe.steps.map((step) => ({
      key: nextKey(),
      texts: {
        bg: textFor(step.texts, Language.bg),
        en: textFor(step.texts, Language.en),
        fi: textFor(step.texts, Language.fi),
      },
    })),
  };
}

export type FormErrorKey =
  | 'servings'
  | 'minutes'
  | 'optionalMinutes'
  | 'finalWeight'
  | 'sourceUrl'
  | 'title'
  | 'description'
  | 'ingredientsCount'
  | 'ingredientProduct'
  | 'ingredientAmount'
  | 'note'
  | 'stepsCount'
  | 'stepText';

export interface FormError {
  key: FormErrorKey;
  /** Which language the problem is in. */
  lang?: FormLanguage;
  /** Which 1-based line the problem is on. */
  line?: number;
}

/** Parses a positive decimal ("1,5" works). Returns null when it is not a valid number. */
export function parseDecimal(text: string): number | null {
  const normalized = text.trim().replace(',', '.');
  if (normalized === '') return null;
  const value = Number(normalized);
  return Number.isFinite(value) && value > 0 ? value : null;
}

function parseWholeNumber(text: string, max: number): number | null {
  const value = parseDecimal(text);
  return value !== null && Number.isInteger(value) && value <= max ? value : null;
}

export function presentLanguages(form: RecipeFormState): FormLanguage[] {
  return FORM_LANGUAGES.filter((lang) => form.translations[lang].present);
}

export function isHttpsUrl(text: string): boolean {
  try {
    return new URL(text).protocol === 'https:';
  } catch {
    return false;
  }
}

/** Builds the request, or the list of problems that stop it. The server validates everything again. */
export function formToRequest(form: RecipeFormState): { request: AdminRecipeWriteRequest } | { errors: FormError[] } {
  const errors: FormError[] = [];
  const languages = presentLanguages(form);

  const baseServings = parseWholeNumber(form.baseServings, LIMITS.servings);
  if (baseServings === null) errors.push({ key: 'servings' });
  const minutes = parseWholeNumber(form.minutes, LIMITS.minutes);
  if (minutes === null) errors.push({ key: 'minutes' });
  const prepMinutes = form.prepMinutes.trim() === '' ? null : parseWholeNumber(form.prepMinutes, LIMITS.minutes);
  const cookMinutes = form.cookMinutes.trim() === '' ? null : parseWholeNumber(form.cookMinutes, LIMITS.minutes);
  if ((form.prepMinutes.trim() !== '' && prepMinutes === null) || (form.cookMinutes.trim() !== '' && cookMinutes === null)) {
    errors.push({ key: 'optionalMinutes' });
  }
  const finalWeightText = form.finalWeightGrams.trim();
  const finalWeightGrams = finalWeightText === '' ? null : parseWholeNumber(finalWeightText, LIMITS.finalWeight);
  if (finalWeightText !== '' && (finalWeightGrams === null || finalWeightGrams < 1)) errors.push({ key: 'finalWeight' });
  const sourceUrl = form.sourceUrl.trim();
  if (sourceUrl !== '' && !isHttpsUrl(sourceUrl)) errors.push({ key: 'sourceUrl' });

  for (const lang of languages) {
    const translation = form.translations[lang];
    const title = translation.title.trim();
    if (title === '' || title.length > LIMITS.title) errors.push({ key: 'title', lang });
    if (translation.description.trim().length > LIMITS.description) errors.push({ key: 'description', lang });
  }

  if (form.ingredients.length < 1 || form.ingredients.length > MAX_ITEMS) errors.push({ key: 'ingredientsCount' });
  if (form.steps.length < 1 || form.steps.length > MAX_ITEMS) errors.push({ key: 'stepsCount' });

  const ingredients: AdminRecipeWriteRequest['ingredients'] = [];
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
    const notes: LocalizedTextDto[] = [];
    for (const lang of languages) {
      const text = line.notes[lang].trim();
      if (text.length > LIMITS.note) errors.push({ key: 'note', lang, line: position });
      if (text !== '') notes.push({ lang, text });
    }
    ingredients.push({
      productId: line.productId,
      quantity: {
        unit: line.unit,
        ...(amount !== null ? { amount } : {}),
        ...(amountMax !== null ? { amountMax } : {}),
      },
      isOptional: line.isOptional,
      notes: notes.length > 0 ? notes : null,
    });
  });

  const steps: AdminRecipeWriteRequest['steps'] = [];
  form.steps.forEach((step, index) => {
    const texts: LocalizedTextDto[] = [];
    for (const lang of languages) {
      const text = step.texts[lang].trim();
      if (text === '' || text.length > LIMITS.step) errors.push({ key: 'stepText', lang, line: index + 1 });
      texts.push({ lang, text });
    }
    steps.push({ texts });
  });

  if (errors.length > 0 || baseServings === null || minutes === null) return { errors };

  const course = Object.values(Course).find((value) => value === form.course) ?? null;
  const difficulty = Object.values(Difficulty).find((value) => value === form.difficulty) ?? null;
  const visibility = Object.values(Visibility).find((value) => value === form.visibility) ?? null;

  return {
    request: {
      baseServings,
      minutes,
      prepMinutes,
      cookMinutes,
      finalWeightGrams,
      difficulty,
      course,
      cuisine: form.cuisine.trim() === '' ? null : form.cuisine.trim().toLowerCase(),
      visibility,
      sourceUrl: sourceUrl === '' ? null : sourceUrl,
      translations: languages.map((lang) => {
        const translation = form.translations[lang];
        const description = translation.description.trim();
        return {
          lang,
          title: translation.title.trim(),
          description: description === '' ? null : description,
          ...(lang === form.sourceLang ? {} : { approve: translation.approve }),
        };
      }),
      ingredients,
      steps,
    },
  };
}
