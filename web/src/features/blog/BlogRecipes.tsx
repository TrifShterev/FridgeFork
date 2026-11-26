import { useQueries } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { getGetRecipeQueryOptions } from '../../api/generated/endpoints/recipes/recipes';
import { mediaUrl } from '../../api/http';
import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { Card } from '../../ui/Card/Card';
import { toCourse } from '../../ui/catalogue';
import { formatDuration } from '../../ui/format';
import { RecipeTicket, RecipeTicketSkeleton } from '../../ui/RecipeTicket/RecipeTicket';
import { SourceLink } from '../../ui/SourceLink/SourceLink';
import { blogRecipeQueryKey } from './blogRecipeQuery';
import styles from './BlogRecipes.module.css';

/** A readable name for a recipe slug ("greek-salad" to "Greek salad"), for the plain fallback link. */
function slugTitle(slug: string): string {
  const words = slug.replace(/-+/g, ' ').trim();
  return words === '' ? slug : words.charAt(0).toUpperCase() + words.slice(1);
}

export interface BlogRecipesProps {
  slugs: readonly string[];
  lang: Language;
  /** E3-BG only: the recipes are not indexable, so the cards are plain (title, time, source), nofollow, no photo, no schema. */
  plain: boolean;
}

/**
 * Recipe cards under the article body (2 to 4). The prerender seeds them from a build-time snapshot of the recipe endpoint (so the
 * HTML has the links); without a snapshot they load in the browser: a card appears when its recipe answers, and the whole
 * section stays hidden while the API is closed or a slug is unknown.
 */
export function BlogRecipes({ slugs, lang, plain }: BlogRecipesProps) {
  const { t } = useTranslation();
  const results = useQueries({
    queries: slugs.map((slug) =>
      getGetRecipeQueryOptions(encodeURIComponent(slug), undefined, {
        query: { queryKey: blogRecipeQueryKey(slug, lang), staleTime: 5 * 60_000, retry: false },
      }),
    ),
  });
  if (slugs.length === 0) return null;
  const pending = results.some((result) => result.isPending);
  const recipes = results.flatMap((result) => (result.data ? [result.data] : []));
  if (!pending && recipes.length === 0) return null;

  return (
    <section className={styles.section} aria-labelledby="blog-recipes-title" data-cy="blog-recipes">
      <h2 id="blog-recipes-title" className={styles.title}>
        {t('blog.recipesTitle')}
      </h2>
      {pending && recipes.length === 0 ? (
        // No snapshot and no answer yet: plain links to the recipes (the slug is all the article knows), so the static HTML still links
        // them. They are only for crawlers and screen readers; the cards replace them as soon as the recipes load.
        <ul className={styles.fallbackLinks} data-cy="blog-recipes-fallback">
          {slugs.map((slug) => (
            <li key={slug}>
              <Link to={paths.recipe(lang, slug)} rel={plain ? 'nofollow' : undefined} data-cy="blog-recipe-fallback-link">
                {slugTitle(slug)}
              </Link>
            </li>
          ))}
        </ul>
      ) : null}
      <ul className={styles.grid}>
        {pending && recipes.length === 0
          ? slugs.map((slug) => <RecipeTicketSkeleton key={slug} />)
          : recipes.map((recipe, index) =>
              plain ? (
                <li key={recipe.slug}>
                  <Card compact className={styles.plain} data-cy="blog-recipe-plain">
                    <h3 className={styles.plainTitle}>
                      <Link to={paths.recipe(lang, recipe.slug)} rel="nofollow" className={styles.plainLink} data-cy="blog-recipe-link">
                        {recipe.title}
                      </Link>
                    </h3>
                    <p className={styles.plainMeta}>{formatDuration(t, recipe.minutes)}</p>
                    <SourceLink href={recipe.sourceUrl} kind="catalogue" data-cy="blog-recipe-source" />
                  </Card>
                </li>
              ) : (
                <RecipeTicket
                  key={recipe.slug}
                  variant="browse"
                  index={index + 1}
                  title={recipe.title}
                  href={paths.recipe(lang, recipe.slug)}
                  course={toCourse(recipe.course)}
                  seed={recipe.slug}
                  imageUrl={mediaUrl(recipe.imageUrl)}
                  totalMinutes={recipe.minutes}
                  diets={recipe.diets}
                  headingLevel={3}
                  data-cy="blog-recipe"
                />
              ),
            )}
      </ul>
    </section>
  );
}
