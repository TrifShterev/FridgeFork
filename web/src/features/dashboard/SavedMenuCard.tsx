import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { RecipeCardDto } from '../../api/generated/model/recipeCardDto';
import type { SavedMenuDto } from '../../api/generated/model/savedMenuDto';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { Button } from '../../ui/Button/Button';
import { formatDate, formatDuration } from '../../ui/format';
import menuStyles from '../results/MenuCard.module.css';
import styles from './Dashboard.module.css';

interface Row {
  course: 'starter' | 'main' | 'dessert';
  recipe: RecipeCardDto | null;
}

export interface SavedMenuCardProps {
  menu: SavedMenuDto;
  removing: boolean;
  onRemove: () => void;
}

/** A saved three-course menu. A course that is no longer listed is shown as unavailable. */
export function SavedMenuCard({ menu, removing, onRemove }: SavedMenuCardProps) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const titleId = useId();
  const title =
    menu.theme === null ? t('dashboard.menuUntitled') : t('results.menuTitle', { cuisine: cuisineName(i18n, t, menu.theme) });
  const rows: readonly Row[] = [
    { course: 'starter', recipe: menu.starter },
    { course: 'main', recipe: menu.main },
    { course: 'dessert', recipe: menu.dessert },
  ];

  return (
    <article className={menuStyles.card} aria-labelledby={titleId} data-cy="dashboard-menu">
      <header className={menuStyles.head}>
        <div>
          <p className={menuStyles.eyebrow}>{t('dashboard.savedOn', { date: formatDate(lang, menu.savedAt) })}</p>
          <h3 id={titleId} className={menuStyles.title} data-cy="dashboard-menu-title">
            {title}
          </h3>
        </div>
      </header>

      <ul className={menuStyles.courses}>
        {rows.map(({ course, recipe }) => (
          <li key={course} className={menuStyles.course} data-cy={`dashboard-menu-${course}`}>
            <span className={menuStyles.courseLabel}>{t(`course.${course}`)}</span>
            <span className={menuStyles.dish}>
              {recipe === null ? (
                <span className={styles.unavailableDish} data-cy="dashboard-menu-unavailable">
                  {t('dashboard.menuDishGone')}
                </span>
              ) : (
                <Link to={paths.recipe(lang, recipe.slug)} className={menuStyles.dishLink} data-cy="dashboard-menu-recipe">
                  {recipe.title}
                </Link>
              )}
            </span>
            <span className={menuStyles.minutes}>{recipe === null ? '' : formatDuration(t, recipe.minutes)}</span>
          </li>
        ))}
      </ul>

      <footer className={menuStyles.footer}>
        <p className={menuStyles.total} data-cy="dashboard-menu-total">
          {t('results.total', { time: formatDuration(t, menu.totalMinutes) })}
        </p>
        {menu.isComplete ? null : (
          <p className={menuStyles.missing} data-cy="dashboard-menu-incomplete">
            {t('dashboard.menuIncomplete')}
          </p>
        )}
        <Button
          variant="outline"
          size="sm"
          className={styles.noPrint}
          loading={removing}
          aria-label={t('dashboard.removeMenu', { title })}
          onClick={onRemove}
          data-cy="dashboard-menu-remove"
        >
          {t('dashboard.remove')}
        </Button>
      </footer>
    </article>
  );
}
