import { keepPreviousData } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useListCompanyRecipes } from '../../api/generated/endpoints/me/me';
import { mediaUrl } from '../../api/http';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { toCourse } from '../../ui/catalogue';
import { RecipeCard } from '../../ui/RecipeCard/RecipeCard';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { AdminPager } from '../admin/AdminListControls';
import dashboardStyles from '../dashboard/Dashboard.module.css';
import { cardNutrition } from '../results/cardNutrition';
import { cardRating } from '../results/cardRating';
import styles from './Company.module.css';

const PAGE_SIZE = 12;

export interface CompanyRecipesSectionProps {
  /** The company's name, for the heading. */
  company: string;
}

/** "Company recipes" in My Kitchen: private recipes that colleagues shared with the whole company. Render for company members only. */
export function CompanyRecipesSection({ company }: CompanyRecipesSectionProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [page, setPage] = useState(1);
  const query = useListCompanyRecipes({ page, pageSize: PAGE_SIZE }, { query: { placeholderData: keepPreviousData, staleTime: 30_000 } });

  let body;
  if (query.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} data-cy="kitchen-company-loading">
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (query.isError) {
    body = (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  } else if (query.data.items.length === 0) {
    body = (
      <p className={dashboardStyles.sectionLead} data-cy="kitchen-company-empty">
        {t('kitchen.company.empty')}
      </p>
    );
  } else {
    const { items, totalCount, pageSize } = query.data;
    body = (
      <>
        <ul className={styles.recipeGrid} aria-busy={query.isPlaceholderData} data-cy="kitchen-company-list">
          {items.map(({ recipe, authorName }) => (
            <li key={recipe.recipeId}>
              <RecipeCard
                title={recipe.title}
                href={paths.recipe(lang, recipe.slug)}
                course={toCourse(recipe.course)}
                seed={recipe.slug}
                imageUrl={mediaUrl(recipe.imageUrl)}
                totalMinutes={recipe.minutes}
                {...cardRating(recipe)}
                {...cardNutrition(recipe)}
                {...(recipe.difficulty ? { difficulty: recipe.difficulty } : {})}
                isMachineTranslated={recipe.origin === 'user' && recipe.language !== lang}
                data-cy="kitchen-company-recipe"
              />
              {authorName ? (
                <p className={styles.authorLine} data-cy="kitchen-company-author">
                  {t('kitchen.company.by', { name: authorName })}
                </p>
              ) : null}
            </li>
          ))}
        </ul>
        {totalCount > pageSize ? (
          <AdminPager
            page={page}
            totalPages={Math.max(1, Math.ceil(totalCount / pageSize))}
            onPage={setPage}
            onPaged={() => undefined}
            data-cy="kitchen-company"
          />
        ) : null}
      </>
    );
  }

  return (
    <section className={dashboardStyles.section} aria-labelledby="kitchen-company-title" data-cy="kitchen-company">
      <h2 id="kitchen-company-title" className={dashboardStyles.h2} data-cy="kitchen-company-title">
        {t('kitchen.company.title')}
      </h2>
      <p className={dashboardStyles.sectionLead}>{t('kitchen.company.lead', { company })}</p>
      {body}
    </section>
  );
}
