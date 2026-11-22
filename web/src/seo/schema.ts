import { SITE_NAME, SITE_ORIGIN } from './siteConfig';

export type JsonObject = Record<string, unknown>;

const CONTEXT = 'https://schema.org';

function compact(value: JsonObject): JsonObject {
  return Object.fromEntries(Object.entries(value).filter(([, v]) => v !== undefined && v !== null && v !== ''));
}

export function organizationSchema(input: { logo?: string; sameAs?: string[] } = {}): JsonObject {
  return compact({
    '@context': CONTEXT,
    '@type': 'Organization',
    '@id': `${SITE_ORIGIN}/#organization`,
    name: SITE_NAME,
    url: SITE_ORIGIN,
    logo: input.logo ?? `${SITE_ORIGIN}/icon-512.png`,
    sameAs: input.sameAs && input.sameAs.length > 0 ? input.sameAs : undefined,
  });
}

export function webSiteSchema(input: { searchUrlTemplate?: string; inLanguage?: string } = {}): JsonObject {
  return compact({
    '@context': CONTEXT,
    '@type': 'WebSite',
    '@id': `${SITE_ORIGIN}/#website`,
    name: SITE_NAME,
    url: SITE_ORIGIN,
    inLanguage: input.inLanguage,
    publisher: { '@id': `${SITE_ORIGIN}/#organization` },
    potentialAction: input.searchUrlTemplate
      ? {
          '@type': 'SearchAction',
          target: { '@type': 'EntryPoint', urlTemplate: input.searchUrlTemplate },
          'query-input': 'required name=search_term_string',
        }
      : undefined,
  });
}

export interface WebPageInput {
  url: string;
  name: string;
  description?: string;
  inLanguage?: string;
}

export function webPageSchema(input: WebPageInput): JsonObject {
  return compact({
    '@context': CONTEXT,
    '@type': 'WebPage',
    url: input.url,
    name: input.name,
    description: input.description,
    inLanguage: input.inLanguage,
    isPartOf: { '@id': `${SITE_ORIGIN}/#website` },
  });
}

export interface CollectionPageInput extends WebPageInput {
  /** Items in the list (ItemList), in order. */
  items?: { url: string; name: string }[];
}

export function collectionPageSchema(input: CollectionPageInput): JsonObject {
  return compact({
    ...webPageSchema(input),
    '@type': 'CollectionPage',
    mainEntity: input.items
      ? {
          '@type': 'ItemList',
          numberOfItems: input.items.length,
          itemListElement: input.items.map((item, index) => ({ '@type': 'ListItem', position: index + 1, url: item.url, name: item.name })),
        }
      : undefined,
  });
}

export function breadcrumbListSchema(items: { name: string; url: string }[]): JsonObject {
  return {
    '@context': CONTEXT,
    '@type': 'BreadcrumbList',
    itemListElement: items.map((item, index) => ({ '@type': 'ListItem', position: index + 1, name: item.name, item: item.url })),
  };
}

export interface RecipeSchemaInput {
  name: string;
  url: string;
  description?: string | undefined;
  images?: string[] | undefined;
  /** Author display name. Omitted for catalogue recipes with no person behind them (the publisher is then the site). */
  authorName?: string | undefined;
  datePublished?: string | undefined;
  /** When the recipe last changed (ISO 8601). */
  dateModified?: string | undefined;
  /** Licence URL of the content (the Kaggle dataset is CC BY-SA 3.0). */
  license?: string | undefined;
  /** The https page the recipe is based on, when it has one. */
  isBasedOn?: string | undefined;
  /** ISO 8601 durations, e.g. "PT20M". */
  prepTime?: string | undefined;
  cookTime?: string | undefined;
  totalTime?: string | undefined;
  recipeYield?: string | undefined;
  recipeCategory?: string | undefined;
  recipeCuisine?: string | undefined;
  keywords?: string[] | undefined;
  ingredients: string[];
  /** Plain-text steps, in order. */
  steps: string[];
  inLanguage?: string | undefined;
  /** schema.org diet names, e.g. "VeganDiet". */
  suitableForDiet?: string[] | undefined;
  aggregateRating?: { value: number; count: number };
}

export function recipeSchema(input: RecipeSchemaInput): JsonObject {
  return compact({
    '@context': CONTEXT,
    '@type': 'Recipe',
    name: input.name,
    url: input.url,
    description: input.description,
    image: input.images && input.images.length > 0 ? input.images : undefined,
    author: input.authorName ? { '@type': 'Person', name: input.authorName } : { '@type': 'Organization', name: SITE_NAME },
    datePublished: input.datePublished,
    dateModified: input.dateModified,
    license: input.license,
    isBasedOn: input.isBasedOn,
    prepTime: input.prepTime,
    cookTime: input.cookTime,
    totalTime: input.totalTime,
    recipeYield: input.recipeYield,
    recipeCategory: input.recipeCategory,
    recipeCuisine: input.recipeCuisine,
    keywords: input.keywords && input.keywords.length > 0 ? input.keywords.join(', ') : undefined,
    recipeIngredient: input.ingredients,
    recipeInstructions: input.steps.map((text, index) => ({ '@type': 'HowToStep', position: index + 1, text })),
    inLanguage: input.inLanguage,
    suitableForDiet:
      input.suitableForDiet && input.suitableForDiet.length > 0 ? input.suitableForDiet.map((diet) => `${CONTEXT}/${diet}`) : undefined,
    aggregateRating: input.aggregateRating
      ? { '@type': 'AggregateRating', ratingValue: input.aggregateRating.value, ratingCount: input.aggregateRating.count }
      : undefined,
  });
}

export function faqPageSchema(items: { question: string; answer: string }[]): JsonObject {
  return {
    '@context': CONTEXT,
    '@type': 'FAQPage',
    mainEntity: items.map((item) => ({ '@type': 'Question', name: item.question, acceptedAnswer: { '@type': 'Answer', text: item.answer } })),
  };
}

export interface BlogPostingInput {
  headline: string;
  url: string;
  description?: string;
  image?: string;
  datePublished: string;
  dateModified?: string;
  authorName?: string;
  /** 'Organization' for the team author. Default: a Person when there is a name. */
  authorType?: 'Person' | 'Organization';
  inLanguage?: string;
  /** Visible FAQ and tags etc. are not part of BlogPosting; keywords are the article tags. */
  keywords?: string[];
}

export function blogPostingSchema(input: BlogPostingInput): JsonObject {
  return compact({
    '@context': CONTEXT,
    '@type': 'BlogPosting',
    headline: input.headline,
    url: input.url,
    mainEntityOfPage: input.url,
    description: input.description,
    image: input.image,
    datePublished: input.datePublished,
    dateModified: input.dateModified ?? input.datePublished,
    author: { '@type': input.authorType ?? (input.authorName ? 'Person' : 'Organization'), name: input.authorName ?? SITE_NAME },
    keywords: input.keywords && input.keywords.length > 0 ? input.keywords.join(', ') : undefined,
    publisher: { '@id': `${SITE_ORIGIN}/#organization` },
    inLanguage: input.inLanguage,
  });
}
