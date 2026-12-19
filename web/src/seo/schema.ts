import { LANGUAGES } from '../i18n/languages';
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

export function webSiteSchema(input: { searchUrlTemplate?: string; inLanguage?: string | readonly string[] } = {}): JsonObject {
  return compact({
    '@context': CONTEXT,
    '@type': 'WebSite',
    '@id': `${SITE_ORIGIN}/#website`,
    name: SITE_NAME,
    url: SITE_ORIGIN,
    inLanguage: input.inLanguage ? (typeof input.inLanguage === 'string' ? input.inLanguage : [...input.inLanguage]) : undefined,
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
  /** schema.org NutritionInformation fields exactly as the API sent them (only for recipes it marks as indexable). */
  nutrition?: JsonObject | undefined;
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
    nutrition: input.nutrition ? compact({ '@type': 'NutritionInformation', ...input.nutrition }) : undefined,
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

// ---------------------------------------------------------------------------------------------------------------------
// One `@graph` per page. Every page lists Organization and WebSite once (with their @ids); the page's own nodes refer to
// them, and to each other, by @id instead of repeating them.
// ---------------------------------------------------------------------------------------------------------------------

const ORGANIZATION_ID = `${SITE_ORIGIN}/#organization`;

/** Drops the per-node `@context` (the graph carries one) and anything undefined. */
function withoutContext(node: JsonObject): JsonObject {
  const rest = { ...node };
  delete rest['@context'];
  return rest;
}

/**
 * Wraps the page's nodes in a single `{ "@context", "@graph" }` object, with Organization and WebSite first.
 * Serialize the result with `serializeJsonLd` and render it with `<JsonLd data={...} />`.
 */
export function pageGraph(nodes: readonly (JsonObject | undefined)[]): JsonObject {
  const own = nodes.flatMap((node) => (node ? [withoutContext(node)] : []));
  // The site is one entity in three languages, so WebSite names all of them on every page (the page's own language is on its WebPage).
  const shared = [organizationSchema(), webSiteSchema({ inLanguage: LANGUAGES })].map(withoutContext);
  const ids = new Set(own.map((node) => node['@id']));
  return { '@context': CONTEXT, '@graph': [...shared.filter((node) => !ids.has(node['@id'])), ...own] };
}

/** `https://x/en/recipes/a` -> `https://x/en/recipes/a#webpage`. */
export function nodeId(url: string, fragment: string): string {
  return `${url}#${fragment}`;
}

function pageNode(type: string, input: WebPageInput, extra: JsonObject = {}): JsonObject {
  return compact({
    '@type': type,
    '@id': nodeId(input.url, 'webpage'),
    url: input.url,
    name: input.name,
    description: input.description,
    inLanguage: input.inLanguage,
    isPartOf: { '@id': `${SITE_ORIGIN}/#website` },
    ...extra,
  });
}

function crumbNode(url: string, crumbs: { name: string; url: string }[]): JsonObject {
  return { ...withoutContext(breadcrumbListSchema(crumbs)), '@id': nodeId(url, 'breadcrumb') };
}

export interface RecipeGraphInput {
  page: WebPageInput;
  recipe: RecipeSchemaInput;
  crumbs: { name: string; url: string }[];
}

/** Recipe page: WebPage + Recipe + BreadcrumbList. The recipe's own `url` is the page. */
export function recipeGraph(input: RecipeGraphInput): JsonObject {
  const { url } = input.page;
  return pageGraph(
    [
      pageNode('WebPage', input.page, {
        breadcrumb: { '@id': nodeId(url, 'breadcrumb') },
        mainEntity: { '@id': nodeId(url, 'recipe') },
        ...(input.recipe.images?.[0] ? { primaryImageOfPage: { '@type': 'ImageObject', url: input.recipe.images[0] } } : {}),
      }),
      { ...withoutContext(recipeSchema(input.recipe)), '@id': nodeId(url, 'recipe'), mainEntityOfPage: { '@id': nodeId(url, 'webpage') } },
      crumbNode(url, input.crumbs),
    ],
  );
}

/** Hub (and any list page): CollectionPage + ItemList + BreadcrumbList. */
export function collectionGraph(input: CollectionPageInput & { crumbs: { name: string; url: string }[]; extra?: JsonObject[] }): JsonObject {
  const collection = withoutContext(collectionPageSchema(input));
  return pageGraph(
    [
      { ...collection, '@id': nodeId(input.url, 'webpage'), breadcrumb: { '@id': nodeId(input.url, 'breadcrumb') } },
      crumbNode(input.url, input.crumbs),
      ...(input.extra ?? []),
    ],
  );
}

/** Blog index: Blog + CollectionPage (+ ItemList) + BreadcrumbList. */
export function blogIndexGraph(input: CollectionPageInput & { crumbs: { name: string; url: string }[] }): JsonObject {
  const blog = compact({
    '@type': 'Blog',
    '@id': nodeId(input.url, 'blog'),
    url: input.url,
    name: input.name,
    description: input.description,
    inLanguage: input.inLanguage,
    publisher: { '@id': ORGANIZATION_ID },
    mainEntityOfPage: { '@id': nodeId(input.url, 'webpage') },
  });
  return collectionGraph({ ...input, extra: [blog] });
}

export interface BlogPostGraphInput {
  posting: BlogPostingInput;
  faq: { question: string; answer: string }[];
  crumbs: { name: string; url: string }[];
  pageName: string;
}

/** Article: BlogPosting + (FAQPage when the article has a FAQ, otherwise WebPage) + BreadcrumbList. */
export function blogPostGraph(input: BlogPostGraphInput): JsonObject {
  const { url } = input.posting;
  const page: WebPageInput = {
    url,
    name: input.pageName,
    ...(input.posting.description ? { description: input.posting.description } : {}),
    ...(input.posting.inLanguage ? { inLanguage: input.posting.inLanguage } : {}),
  };
  const faq = input.faq.length > 0 ? withoutContext(faqPageSchema(input.faq)) : undefined;
  const pageType = faq ? pageNode('FAQPage', page, { mainEntity: faq.mainEntity, breadcrumb: { '@id': nodeId(url, 'breadcrumb') } }) : pageNode('WebPage', page, { breadcrumb: { '@id': nodeId(url, 'breadcrumb') } });
  return pageGraph(
    [
      pageType,
      { ...withoutContext(blogPostingSchema(input.posting)), '@id': nodeId(url, 'article'), mainEntityOfPage: { '@id': nodeId(url, 'webpage') } },
      crumbNode(url, input.crumbs),
    ],
  );
}

/** SnapMyFridge landing: WebPage + FAQPage + BreadcrumbList. */
export function faqPageGraph(input: { page: WebPageInput; faq: { question: string; answer: string }[]; crumbs: { name: string; url: string }[] }): JsonObject {
  const { url } = input.page;
  return pageGraph(
    [
      pageNode('WebPage', input.page, { breadcrumb: { '@id': nodeId(url, 'breadcrumb') }, mainEntity: { '@id': nodeId(url, 'faq') } }),
      { ...withoutContext(faqPageSchema(input.faq)), '@id': nodeId(url, 'faq'), isPartOf: { '@id': nodeId(url, 'webpage') } },
      crumbNode(url, input.crumbs),
    ],
  );
}

/** Landing: WebPage + the web app (free to start). Organization and WebSite come with every graph. */
export function landingGraph(input: { page: WebPageInput; appDescription: string }): JsonObject {
  const app = compact({
    '@type': 'WebApplication',
    '@id': `${SITE_ORIGIN}/#app`,
    name: SITE_NAME,
    url: SITE_ORIGIN,
    description: input.appDescription,
    applicationCategory: 'LifestyleApplication',
    operatingSystem: 'Any (web browser)',
    inLanguage: input.page.inLanguage,
    publisher: { '@id': ORGANIZATION_ID },
    offers: { '@type': 'Offer', price: '0', priceCurrency: 'EUR' },
  });
  return pageGraph([pageNode('WebPage', input.page, { about: { '@id': `${SITE_ORIGIN}/#app` } }), app]);
}

/** A plain page (about, contact, legal ...): WebPage, plus the shared Organization and WebSite. */
export function webPageGraph(input: WebPageInput): JsonObject {
  return pageGraph([pageNode('WebPage', input)]);
}
