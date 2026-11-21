import { useTranslation } from 'react-i18next';
import { useParams, useSearchParams } from 'react-router';
import { getBrowseRecipesQueryKey, useBrowseRecipes } from '../../api/generated/endpoints/recipes/recipes';
import type { BrowseRecipesParams } from '../../api/generated/model/browseRecipesParams';
import { ApiError } from '../../api/problem';
import { NotFoundPage } from '../../app/NotFoundPage';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { useRecipeFacets } from '../../lib/useRecipeFacets';
import { JsonLd } from '../../seo/JsonLd';
import { absoluteUrl, buildPageUrl } from '../../seo/meta';
import { breadcrumbListSchema, collectionPageSchema } from '../../seo/schema';
import { NoIndexHead, SeoHead } from '../../seo/SeoHead';
import { Skeleton } from '../../ui/Skeleton/Skeleton';
import { RecipeTicketSkeleton } from '../../ui/RecipeTicket/RecipeTicket';
import { paths } from '../../app/paths';
import { HubArticle, type HubSibling } from './HubArticle';
import styles from './HubArticle.module.css';
import {
  HUB_PAGE_SIZE,
  hubDescription,
  hubHref,
  hubPageTitle,
  hubRoutePath,
  hubShortName,
  hubTexts,
  isHubCourse,
  isHubCuisine,
  type HubKind,
} from './hubSeo';

/** `?page=` as a whole number from 1, or null when it is anything else (such a URL is a 404, not a second copy of page 1). */
function readPage(raw: string | null): number | null {
  if (raw === null) return 1;
  return /^[1-9]\d{0,5}$/.test(raw) ? Number(raw) : null;
}

function HubNotFound() {
  return (
    <>
      <NoIndexHead />
      <NotFoundPage />
    </>
  );
}

function HubSkeleton({ kind }: { kind: HubKind }) {
  const { t } = useTranslation();
  return (
    <div className={styles.page} role="status" aria-label={t('common.loading')} data-cy={`hub-${kind}-loading`}>
      <Skeleton shape="heading" width="md" />
      <Skeleton shape="block" />
      <ul className={styles.grid}>
        <RecipeTicketSkeleton />
        <RecipeTicketSkeleton />
        <RecipeTicketSkeleton />
      </ul>
    </div>
  );
}

/** A cuisine or course hub: fetching, the 404 rules and the head tags live here; the body is `HubArticle`. */
function HubPage({ kind }: { kind: HubKind }) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const { c = '' } = useParams();
  const [searchParams] = useSearchParams();
  const page = readPage(searchParams.get('page'));
  const code = kind === 'cuisine' ? c : c.toLowerCase();
  const valid = page !== null && c === code && (kind === 'cuisine' ? isHubCuisine(code) : isHubCourse(code));

  const params: BrowseRecipesParams | undefined = valid
    ? { ...(kind === 'cuisine' ? { cuisine: code } : { course: code as BrowseRecipesParams['course'] }), page, pageSize: HUB_PAGE_SIZE }
    : undefined;
  const facets = useRecipeFacets(lang);
  const query = useBrowseRecipes(params, {
    query: {
      queryKey: [...getBrowseRecipesQueryKey(params), lang],
      enabled: valid,
      staleTime: 5 * 60_000,
      retry: false,
    },
  });

  if (!valid) return <HubNotFound />;
  if (query.isError) {
    if (query.error instanceof ApiError && query.error.status === 404) return <HubNotFound />;
    return <QueryErrorView error={query.error} onRetry={() => void query.refetch()} />;
  }
  const data = query.data;
  if (!data) return <HubSkeleton kind={kind} />;

  const totalPages = Math.max(1, Math.ceil(data.totalCount / HUB_PAGE_SIZE));
  // An empty hub or a page past the end does not exist.
  if (data.totalCount === 0 || page > totalPages) return <HubNotFound />;

  const { title, intro, name } = hubTexts(t, i18n, kind, code);
  const siblings: HubSibling[] =
    kind === 'cuisine'
      ? (facets?.cuisines ?? []).map((entry) => ({ code: entry.cuisine, name: hubShortName(t, i18n, kind, entry.cuisine), count: entry.count }))
      : (facets?.courses ?? []).map((entry) => ({ code: entry.course, name: hubShortName(t, i18n, kind, entry.course), count: entry.count }));

  const path = hubRoutePath(kind, code, page);
  const pageTitle = hubPageTitle(t, title, page);
  const description = hubDescription(t, kind, name, title, data.totalCount);
  const pageUrl = buildPageUrl(lang, path);
  const crumbs = [
    { name: t('recipe.crumbHome'), url: absoluteUrl(paths.home(lang)) },
    { name, url: absoluteUrl(hubHref(lang, kind, code, 1)) },
  ];
  if (page > 1) crumbs.push({ name: t('seo.hub.pageTitle', { title: name, page }), url: pageUrl });

  return (
    <>
      <SeoHead title={pageTitle} description={description} path={path} language={lang} />
      <JsonLd
        data={collectionPageSchema({
          url: pageUrl,
          name: pageTitle,
          description,
          inLanguage: lang,
          items: data.items.map((recipe) => ({ url: absoluteUrl(paths.recipe(lang, recipe.slug)), name: recipe.title })),
        })}
      />
      <JsonLd data={breadcrumbListSchema(crumbs)} />
      <HubArticle
        kind={kind}
        code={code}
        lang={lang}
        title={title}
        intro={intro}
        name={name}
        recipes={data.items}
        page={page}
        totalCount={data.totalCount}
        siblings={siblings}
      />
    </>
  );
}

/** `/:lang/recipes/cuisine/:c` */
export function CuisineHubPage() {
  return <HubPage kind="cuisine" />;
}

/** `/:lang/recipes/course/:c` */
export function CourseHubPage() {
  return <HubPage kind="course" />;
}
