import type { TFunction } from 'i18next';
import type { RecipeDetailDto } from '../../api/generated/model/recipeDetailDto';
import { mediaUrl } from '../../api/http';
import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { formatQuantity } from '../../lib/quantity';
import { absoluteUrl, buildPageUrl } from '../../seo/meta';
import type { RecipeSchemaInput } from '../../seo/schema';
import { toCourse } from '../../ui/catalogue';
import { formatDuration } from '../../ui/format';

/** The licence of the Kaggle (Epicurious) dataset. */
export const CC_BY_SA_URL = 'https://creativecommons.org/licenses/by-sa/3.0/';

/** Longest meta description we write (search engines cut at about 160 characters). */
const DESCRIPTION_MAX = 160;

export interface Crumb {
  name: string;
  /** Router path. Undefined for the current page. */
  to?: string;
}

/** Home › course hub › title (the hub is skipped when the recipe has no course). Pure: usable on the server too. */
export function recipeCrumbs(recipe: Pick<RecipeDetailDto, 'title' | 'course'>, lang: Language, t: TFunction): Crumb[] {
  const crumbs: Crumb[] = [{ name: t('recipe.crumbHome'), to: paths.home(lang) }];
  if (recipe.course) crumbs.push({ name: t(`course.${toCourse(recipe.course)}`), to: paths.courseHub(lang, recipe.course) });
  crumbs.push({ name: recipe.title });
  return crumbs;
}

function truncate(text: string, max: number): string {
  const flat = text.replace(/\s+/g, ' ').trim();
  if (flat.length <= max) return flat;
  const cut = flat.slice(0, max - 1);
  const space = cut.lastIndexOf(' ');
  return `${(space > max / 2 ? cut.slice(0, space) : cut).replace(/[,.;:\s]+$/, '')}…`;
}

/** The meta description: the recipe's own intro when it has one, otherwise a template. Plain text, at most 160 characters. */
export function recipeDescription(recipe: RecipeDetailDto, t: TFunction): string {
  if (recipe.description && recipe.description.trim() !== '') return truncate(recipe.description, DESCRIPTION_MAX);
  return truncate(
    t('recipe.metaIntro', {
      title: recipe.title,
      course: t(`course.${toCourse(recipe.course)}`),
      time: formatDuration(t, recipe.minutes),
      servings: recipe.baseServings,
    }),
    DESCRIPTION_MAX,
  );
}

/** The hero photo URL when the recipe has a real one. A placeholder photo is decorative and never reaches og:image or the schema. */
export function recipePhoto(recipe: Pick<RecipeDetailDto, 'imageUrl'>): string | undefined {
  return mediaUrl(recipe.imageUrl);
}

/** The languages the recipe is really shown in, and the language the canonical points at. */
export function recipeLanguages(recipe: Pick<RecipeDetailDto, 'languages' | 'language'>, lang: Language): { languages: Language[]; canonical: Language } {
  const languages = recipe.languages.length > 0 ? recipe.languages : [recipe.language];
  return { languages, canonical: languages.includes(lang) ? lang : (languages[0] ?? lang) };
}

/** ISO 8601 duration, "PT1H15M". */
export function isoDuration(minutes: number | null | undefined): string | undefined {
  if (minutes === null || minutes === undefined || minutes <= 0) return undefined;
  const h = Math.floor(minutes / 60);
  const m = Math.round(minutes % 60);
  return `PT${h > 0 ? `${h}H` : ''}${m > 0 ? `${m}M` : ''}`;
}

/** Input of `recipeSchema`. No ratings. Nutrition is the API's own JSON-LD block, only when it sent one. Only call it for an indexable recipe. */
export function recipeSchemaInput(recipe: RecipeDetailDto, lang: Language, t: TFunction): RecipeSchemaInput {
  const { canonical } = recipeLanguages(recipe, lang);
  const photo = recipePhoto(recipe);
  const isKaggle = recipe.contentSource === 'kaggle';
  const sourceUrl = recipe.sourceUrl?.startsWith('https://') ? recipe.sourceUrl : undefined;
  const input: RecipeSchemaInput = {
    name: recipe.title,
    url: buildPageUrl(canonical, `/recipes/${encodeURIComponent(recipe.slug)}`),
    description: recipeDescription(recipe, t),
    dateModified: recipe.updatedAt,
    totalTime: isoDuration(recipe.minutes),
    prepTime: isoDuration(recipe.prepMinutes),
    cookTime: isoDuration(recipe.cookMinutes),
    recipeYield: String(recipe.baseServings),
    recipeCategory: recipe.course ? t(`course.${toCourse(recipe.course)}`) : undefined,
    recipeCuisine: recipe.cuisine ? t(`cuisine.${recipe.cuisine}` as 'cuisine.italian', { defaultValue: recipe.cuisine }) : undefined,
    ingredients: recipe.ingredients.map((line) => [formatQuantity(t, canonical, line.quantity), line.name].filter((part) => part !== '').join(' ')),
    steps: recipe.steps.map((step) => step.text),
    inLanguage: canonical,
    images: photo ? [absoluteUrl(photo)] : undefined,
    authorName: recipe.authorName ?? undefined,
    license: isKaggle ? CC_BY_SA_URL : undefined,
    isBasedOn: isKaggle ? sourceUrl : undefined,
    nutrition: recipe.nutrition?.jsonLd ? { ...recipe.nutrition.jsonLd } : undefined,
  };
  return input;
}
