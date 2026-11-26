import { useTranslation } from 'react-i18next';
import { Link, Navigate, useParams, useSearchParams } from 'react-router';
import { NotFoundPage } from '../../app/NotFoundPage';
import { paths } from '../../app/paths';
import { listing } from '../../blog/data';
import { blogIndexLanguages } from '../../blog/seo';
import type { Language } from '../../i18n/languages';
import { useLanguage } from '../../i18n/useLanguage';
import { JsonLd } from '../../seo/JsonLd';
import { absoluteUrl, buildAlternates, buildPageUrl } from '../../seo/meta';
import { blogIndexGraph } from '../../seo/schema';
import { NoIndexHead, SeoHead } from '../../seo/SeoHead';
import { pageWindow } from '../hubs/hubSeo';
import { BlogCard } from './BlogCard';
import { BlogCrumbs } from './BlogCrumbs';
import styles from './BlogIndexPage.module.css';

/** `?page=` as a whole number from 1, or null for anything else (such a URL is a 404, not a copy of page 1). */
function parsePage(raw: string | null): number | null {
  if (raw === null) return 1;
  return /^[1-9]\d{0,5}$/.test(raw) ? Number(raw) : null;
}

function pageHref(lang: Language, page: number): string {
  return paths.blogPage(lang, page);
}

/** `/:lang/blog`: the main articles first, then the rest newest first, 12 per page. Drafts never appear. */
export function BlogIndexPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [searchParams] = useSearchParams();
  const { page: pathPage } = useParams();
  const legacyPage = searchParams.get('page');
  // `/blog/page/N` is the address of page N. The old `?page=N` and `/blog/page/1` go to the one address of that page.
  const page = parsePage(pathPage ?? legacyPage);
  const data = page === null ? null : listing(lang, page);
  if (page !== null && data !== null && (legacyPage !== null || (pathPage !== undefined && page === 1))) {
    return <Navigate to={pageHref(lang, page)} replace />;
  }

  if (page === null || data === null) {
    return (
      <>
        <NoIndexHead />
        <NotFoundPage />
      </>
    );
  }

  const { featured, items, totalPages } = data;
  const empty = featured.length === 0 && items.length === 0;
  const languages = blogIndexLanguages();
  const route = page > 1 ? `/blog/page/${String(page)}` : '/blog';
  const title = page > 1 ? t('seo.blog.pageTitle', { title: t('seo.blog.title'), page }) : t('seo.blog.title');
  const listed = [...featured, ...items];
  const url = buildPageUrl(lang, route);

  return (
    <article className={styles.page} aria-labelledby="blog-title" data-cy="blog-page">
      <SeoHead
        title={title}
        description={t('seo.blog.description')}
        path={route}
        language={lang}
        languages={languages}
        alternates={page > 1 || empty ? [] : buildAlternates('/blog', languages)}
        noindex={empty}
      />
      <JsonLd
        data={blogIndexGraph({
          url,
          name: title,
          description: t('seo.blog.description'),
          inLanguage: lang,
          items: listed.map((post) => ({ url: absoluteUrl(paths.blogPost(lang, post.slug)), name: post.title })),
          crumbs: [
            { name: t('recipe.crumbHome'), url: buildPageUrl(lang, '') },
            { name: t('blog.crumbBlog'), url },
          ],
        })}
      />

      <BlogCrumbs items={[{ name: t('recipe.crumbHome'), to: paths.home(lang) }, { name: t('blog.crumbBlog') }]} />

      <header className={styles.header}>
        <p className={styles.eyebrow}>{t('blog.eyebrow')}</p>
        <h1 id="blog-title" className={styles.title} data-cy="blog-title">
          {t('blog.title')}
        </h1>
        <p className={styles.lead}>{t('blog.lead')}</p>
      </header>

      {empty ? (
        <p className={styles.empty} data-cy="blog-empty">
          {t('blog.empty')}
        </p>
      ) : null}

      {featured.length > 0 ? (
        <section className={styles.section} aria-labelledby="blog-featured-title" data-cy="blog-featured">
          <h2 id="blog-featured-title" className={styles.h2}>
            {t('blog.featuredTitle')}
          </h2>
          <ul className={styles.grid}>
            {featured.map((post, index) => (
              <li key={post.slug}>
                <BlogCard post={post} showBadge headingLevel={3} priority={index === 0} data-cy="blog-featured-card" />
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {items.length > 0 ? (
        <section className={styles.section} aria-labelledby="blog-all-title" data-cy="blog-list">
          <h2 id="blog-all-title" className={styles.h2}>
            {t('blog.allTitle')}
          </h2>
          <ul className={styles.grid}>
            {items.map((post, index) => (
              <li key={post.slug}>
                <BlogCard post={post} headingLevel={3} priority={index === 0 && featured.length === 0} data-cy="blog-card" />
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {totalPages > 1 ? (
        <nav aria-label={t('pager.label')} data-cy="blog-pager">
          <ul className={styles.pages}>
            {page > 1 ? (
              <li>
                <Link to={pageHref(lang, page - 1)} rel="prev" className={styles.pageLink} data-cy="blog-prev">
                  {t('pager.prev')}
                </Link>
              </li>
            ) : null}
            {pageWindow(page, totalPages).map(({ key, page: entry }) =>
              entry === null ? (
                <li key={key} aria-hidden="true">
                  {'…'}
                </li>
              ) : (
                <li key={key}>
                  {entry === page ? (
                    <span className={styles.pageCurrent} aria-current="page" data-cy="blog-page-current">
                      {entry}
                    </span>
                  ) : (
                    <Link to={pageHref(lang, entry)} className={styles.pageLink} data-cy={`blog-page-${String(entry)}`}>
                      {entry}
                    </Link>
                  )}
                </li>
              ),
            )}
            {page < totalPages ? (
              <li>
                <Link to={pageHref(lang, page + 1)} rel="next" className={styles.pageLink} data-cy="blog-next">
                  {t('pager.next')}
                </Link>
              </li>
            ) : null}
          </ul>
        </nav>
      ) : null}
    </article>
  );
}
