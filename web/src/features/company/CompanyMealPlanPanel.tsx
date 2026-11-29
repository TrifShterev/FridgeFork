import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useGetCompanyUserMealPlan } from '../../api/generated/endpoints/company/company';
import type { MealPlanEntryDto } from '../../api/generated/model/mealPlanEntryDto';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { todayIso } from '../../lib/dates';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useMenuTitle } from '../kitchen/kitchenText';
import { addDays, formatDay, formatEntryTime, MEAL_SLOTS } from '../kitchen/planner/plannerDates';
import styles from './Company.module.css';
import { CompanyDateRange } from './CompanyDateRange';
import { rangeProblem, type DateRange } from './companyRange';

const DEFAULT_DAYS = 14;

export interface CompanyMealPlanPanelProps {
  userId: string;
}

/** The member's meal plan for a date range, read-only. Shows a note when the member's plan has no planner. */
export function CompanyMealPlanPanel({ userId }: CompanyMealPlanPanelProps) {
  const { t } = useTranslation();
  const [range, setRange] = useState<DateRange>(() => {
    const from = todayIso();
    return { from, to: addDays(from, DEFAULT_DAYS - 1) };
  });
  const valid = rangeProblem(range) === null;
  const query = useGetCompanyUserMealPlan(userId, range, { query: { enabled: valid, staleTime: 15_000, retry: false } });

  let body;
  if (!valid) {
    body = null;
  } else if (query.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} data-cy="company-mealplan-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (query.isError) {
    // 403 feature-requires-pro: the member's plan has no planner.
    body =
      isApiError(query.error) && query.error.status === 403 && query.error.problem.code === 'feature-requires-pro' ? (
        <p className={styles.hint} role="status" data-cy="company-mealplan-no-planner">
          {t('company.mealPlan.noPlanner')}
        </p>
      ) : (
        <QueryErrorView
          error={query.error}
          onRetry={() => {
            void query.refetch();
          }}
        />
      );
  } else if (query.data.entries.length === 0) {
    body = (
      <p className={styles.hint} data-cy="company-mealplan-empty">
        {t('company.mealPlan.empty')}
      </p>
    );
  } else {
    body = <PlanDays entries={query.data.entries} />;
  }

  return (
    <div className={styles.card} data-cy="company-mealplan">
      <h2 className={styles.cardTitle}>{t('company.mealPlan.title')}</h2>
      <CompanyDateRange value={range} onChange={setRange} data-cy="company-mealplan-range" />
      {body}
    </div>
  );
}

function PlanDays({ entries }: { entries: readonly MealPlanEntryDto[] }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const menuTitle = useMenuTitle();
  const dates = [...new Set(entries.map((entry) => entry.date))].sort();

  return (
    <div data-cy="company-mealplan-days">
      {dates.map((date) => (
        <section key={date} className={styles.planDay} aria-label={formatDay(lang, date, { dateStyle: 'full' })} data-cy="company-mealplan-day" data-date={date}>
          <h3 className={styles.planDayTitle}>{formatDay(lang, date, { weekday: 'long', day: 'numeric', month: 'short' })}</h3>
          {MEAL_SLOTS.map((slot) => {
            const inSlot = entries.filter((entry) => entry.date === date && entry.slot === slot);
            if (inSlot.length === 0) return null;
            return (
              <div key={slot} className={styles.planSlot} data-cy={`company-mealplan-slot-${slot}`}>
                <span className={styles.planSlotName}>{t(`kitchen.slot.${slot}`)}</span>
                <ul className={styles.checkList}>
                  {inSlot.map((entry) => {
                    const { recipe, menu } = entry.target;
                    const title = recipe?.title ?? (menu ? menuTitle(menu) : null);
                    return (
                      <li key={entry.id} data-cy="company-mealplan-entry">
                        {entry.time ? <span data-cy="company-mealplan-entry-time">{formatEntryTime(lang, entry.time)} </span> : null}
                        {recipe ? (
                          <Link to={paths.recipe(lang, recipe.slug)}>{title}</Link>
                        ) : (
                          (title ?? t('kitchen.planner.entryGone'))
                        )}
                        {menu ? ` · ${t('kitchen.planner.menuKind')}` : ''}
                        {entry.servings === null ? '' : ` · ${t('recipeCard.servings', { count: entry.servings })}`}
                      </li>
                    );
                  })}
                </ul>
              </div>
            );
          })}
        </section>
      ))}
    </div>
  );
}
