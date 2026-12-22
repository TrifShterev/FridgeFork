import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { RecipeCardDto } from '../../api/generated/model/recipeCardDto';
import { mediaUrl } from '../../api/http';
import { paths } from '../../app/paths';
import { BLOG_ARTICLE, type BlogArticleId } from '../../blog/articles';
import { blogTeaser } from '../../blog/links';
import type { Language } from '../../i18n/languages';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { ArrowRightIcon } from '../../ui/Icon/icons';
import { RecipeTicket } from '../../ui/RecipeTicket/RecipeTicket';
import { BlogCard } from '../blog/BlogCard';
import { cardNutrition } from '../results/cardNutrition';
import { cardRating } from '../results/cardRating';
import styles from './HubArticle.module.css';
import { HUB_PAGE_SIZE, hubHref, pageWindow, type HubKind } from './hubSeo';

export interface HubSibling {
  /** Cuisine or course code (the hub route param). */
  code: string;
  /** Localized short name ("Greek", "Dessert"). */
  name: string;
  /** Recipes in that hub. */
  count: number;
}

export interface HubArticleProps {
  kind: HubKind;
  /** The cuisine or course code of this hub. */
  code: string;
  lang: Language;
  /** The H1, already localized ("Italian recipes"). */
  title: string;
  /** One or two plain sentences under the H1. */
  intro: string;
  /** Localized short name of this hub, for the breadcrumb ("Italian"). */
  name: string;
  /** The recipes of this page, in order (at most HUB_PAGE_SIZE). */
  recipes: readonly RecipeCardDto[];
  /** 1-based page number. */
  page: number;
  /** Recipes in the whole hub. */
  totalCount: number;
  /** The hubs of the same kind with their counts (this one is left out when the links are drawn). */
  siblings: readonly HubSibling[];
}

/** The article a hub points at: Bulgarian and Finnish cuisine have their own (in that language only), starters and mains share the use-it-up guide. */
function hubArticle(kind: HubKind, code: string): BlogArticleId | null {
  if (kind === 'cuisine') {
    if (code === 'bulgarian') return BLOG_ARTICLE.bulgarianClassics;
    if (code === 'finnish') return BLOG_ARTICLE.finnishClassics;
    return null;
  }
  return code === 'starter' || code === 'main' ? BLOG_ARTICLE.useItUp : null;
}

/**
 * The body of a recipe hub (cuisine or course). Props-driven and free of data fetching, routing state and browser
 * globals, so the edge function can render the same markup. All links are plain `<a href>` (pages, siblings, recipes).
 */
export function HubArticle({ kind, code, lang, title, intro, name, recipes, page, totalCount, siblings }: HubArticleProps) {
  const { t } = useTranslation();
  const totalPages = Math.max(1, Math.ceil(totalCount / HUB_PAGE_SIZE));
  const others = siblings.filter((sibling) => sibling.code !== code);
  const firstIndex = (page - 1) * HUB_PAGE_SIZE;
  const articleId = page === 1 ? hubArticle(kind, code) : null;
  const article = articleId === null ? undefined : blogTeaser(lang, articleId);

  return (
    <article className={styles.page} aria-labelledby={`hub-${kind}-title`} data-cy={`hub-${kind}-page`}>
      <nav aria-label={t('recipe.crumbsLabel')} data-cy={`hub-${kind}-breadcrumb`}>
        <ol className={styles.crumbList}>
          <li className={styles.crumb}>
            <Link to={paths.home(lang)} className={styles.crumbLink} data-cy="hub-breadcrumb-home">
              {t('recipe.crumbHome')}
            </Link>
          </li>
          <li className={styles.crumb}>
            {page > 1 ? (
              <Link to={hubHref(lang, kind, code, 1)} className={styles.crumbLink} data-cy="hub-breadcrumb-hub">
                {name}
              </Link>
            ) : (
              <span aria-current="page">{name}</span>
            )}
          </li>
        </ol>
      </nav>

      <header className={styles.header}>
        <p className={styles.eyebrow}>{t(`hub.${kind}.eyebrow`)}</p>
        <h1 id={`hub-${kind}-title`} className={styles.title} data-cy={`hub-${kind}-title`}>
          {title}
        </h1>
        <p className={styles.intro} data-cy={`hub-${kind}-intro`}>
          {intro}
        </p>
        <p className={styles.count} data-cy={`hub-${kind}-count`}>
          {t('hub.count', { count: totalCount })}
        </p>
      </header>

      <ul className={styles.grid} data-cy={`hub-${kind}-grid`}>
        {recipes.map((recipe, index) => (
          <RecipeTicket
            key={recipe.recipeId}
            variant="browse"
            index={firstIndex + index + 1}
            title={recipe.title}
            href={paths.recipe(lang, recipe.slug)}
            course={toCourse(recipe.course)}
            seed={recipe.slug}
            imageUrl={mediaUrl(recipe.imageUrl)}
            totalMinutes={recipe.minutes}
            diets={recipe.diets}
            commentCount={recipe.commentCount}
            {...cardRating(recipe)}
            {...cardNutrition(recipe)}
            {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
            isMachineTranslated={recipe.origin === 'user' && recipe.language !== lang}
            headingLevel={2}
            priority={index === 0}
            data-cy="hub-recipe"
          />
        ))}
      </ul>

      {totalPages > 1 ? (
        <nav className={styles.pager} aria-label={t('pager.label')} data-cy="hub-pager">
          <ul className={styles.pages}>
            {page > 1 ? (
              <li>
                <Link to={hubHref(lang, kind, code, page - 1)} rel="prev" className={styles.pageLink} data-cy="hub-prev">
                  {t('pager.prev')}
                </Link>
              </li>
            ) : null}
            {pageWindow(page, totalPages).map(({ key, page: entry }) =>
              entry === null ? (
                <li key={key} className={styles.gap} aria-hidden="true">
                  …
                </li>
              ) : (
                <li key={key}>
                  {entry === page ? (
                    <span className={styles.pageCurrent} aria-current="page" data-cy="hub-page-current">
                      {entry}
                    </span>
                  ) : (
                    <Link
                      to={hubHref(lang, kind, code, entry)}
                      className={styles.pageLink}
                      aria-label={t('hub.goToPage', { page: entry })}
                      data-cy={`hub-page-${entry}`}
                    >
                      {entry}
                    </Link>
                  )}
                </li>
              ),
            )}
            {page < totalPages ? (
              <li>
                <Link to={hubHref(lang, kind, code, page + 1)} rel="next" className={styles.pageLink} data-cy="hub-next">
                  {t('pager.next')}
                </Link>
              </li>
            ) : null}
          </ul>
          {totalPages > 5 ? (
            <details className={styles.index} data-cy="hub-page-index">
              <summary className={styles.indexSummary} data-cy="hub-page-index-toggle">
                {t('hub.allPages', { total: totalPages })}
              </summary>
              <ul className={styles.indexList}>
                {Array.from({ length: totalPages }, (_, i) => i + 1).map((entry) => (
                  <li key={entry}>
                    {entry === page ? (
                      <span className={styles.pageCurrent} aria-current="page">
                        {entry}
                      </span>
                    ) : (
                      <Link
                        to={hubHref(lang, kind, code, entry)}
                        className={styles.pageLink}
                        aria-label={t('hub.goToPage', { page: entry })}
                        data-cy="hub-index-page"
                      >
                        {entry}
                      </Link>
                    )}
                  </li>
                ))}
              </ul>
            </details>
          ) : null}
        </nav>
      ) : null}

      {others.length > 0 ? (
        <section className={styles.more} aria-labelledby={`hub-${kind}-more-title`} data-cy={`hub-${kind}-siblings`}>
          <h2 id={`hub-${kind}-more-title`} className={styles.moreTitle}>
            {t(`hub.${kind}.more`)}
          </h2>
          <ul className={styles.chips}>
            {others.map((sibling) => (
              <li key={sibling.code}>
                <Link to={hubHref(lang, kind, sibling.code, 1)} className={styles.chip} data-cy="hub-sibling">
                  {sibling.name}
                  <span className={styles.chipCount}>{sibling.count}</span>
                </Link>
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      {article ? (
        <section className={styles.blog} aria-labelledby={`hub-${kind}-blog-title`} data-cy={`hub-${kind}-blog`}>
          <h2 id={`hub-${kind}-blog-title`} className={styles.moreTitle}>
            {t('blogLinks.fromBlog')}
          </h2>
          <BlogCard post={article} headingLevel={3} data-cy="hub-blog-card" />
        </section>
      ) : null}

      <aside className={styles.cta} data-cy="hub-cta">
        <p className={styles.ctaText}>{t('hub.cta')}</p>
        <ButtonLink to={paths.fridge(lang)} variant="primary" size="lg" iconEnd={<ArrowRightIcon />} data-cy="hub-fridge-cta">
          {t('hub.ctaButton')}
        </ButtonLink>
      </aside>
    </article>
  );
}
