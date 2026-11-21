import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { Course } from '../../api/generated/model/course';
import type { MenuCardDto } from '../../api/generated/model/menuCardDto';
import type { RecipeCardDto } from '../../api/generated/model/recipeCardDto';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { BookmarkIcon, ForkRatingIcon } from '../../ui/Icon/icons';
import { formatDuration } from '../../ui/format';
import styles from './MenuCard.module.css';

export interface MenuCardProps {
  menu: MenuCardDto;
  /** 1-based position, shown as "MENU 1". */
  index: number;
  /** The signed-in user has saved this menu (the button then removes it). */
  saved?: boolean;
  onSave: () => void;
  /** Optional "Add missing to list" action, shown in the footer under the missing line. */
  addToList?: ReactNode;
}

interface Row {
  course: 'starter' | 'main' | 'dessert';
  recipe: RecipeCardDto;
}

/** A three-course menu: starter, main and dessert, with total time and the missing products. */
export function MenuCard({ menu, index, saved = false, onSave, addToList }: MenuCardProps) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const titleId = useId();
  const title = t('results.menuTitle', { cuisine: cuisineName(i18n, t, menu.cuisine) });
  const rows: readonly Row[] = [
    { course: 'starter', recipe: menu.starter },
    { course: 'main', recipe: menu.main },
    { course: 'dessert', recipe: menu.dessert },
  ];
  const borrowed: readonly Course[] = menu.borrowedCourses;
  const missing = menu.missing.map((product) => product.name);

  return (
    <article className={styles.card} aria-labelledby={titleId} data-cy="menu-card">
      <header className={styles.head}>
        <div>
          <p className={styles.eyebrow}>{t('results.menuNumber', { n: index })}</p>
          <h3 id={titleId} className={styles.title} data-cy="menu-card-title">
            {title}
          </h3>
        </div>
        <button
          type="button"
          className={styles.save}
          aria-label={saved ? t('results.savedMenu', { title }) : t('results.saveMenu', { title })}
          aria-pressed={saved}
          onClick={onSave}
          data-cy="menu-card-save"
        >
          <BookmarkIcon size={18} filled={saved} />
        </button>
      </header>

      <ul className={styles.courses}>
        {rows.map(({ course, recipe }) => (
          <li key={course} className={styles.course} data-cy={`menu-card-${course}`}>
            <span className={styles.courseLabel}>{t(`course.${course}`)}</span>
            <span className={styles.dish}>
              <Link to={paths.recipe(lang, recipe.slug)} className={styles.dishLink} data-cy="menu-card-recipe">
                {recipe.title}
              </Link>
              {recipe.ratingCount !== undefined && recipe.ratingCount >= 1 && recipe.ratingAverage != null ? (
                <span
                  className={styles.rating}
                  aria-label={t('recipeCard.rating', { average: recipe.ratingAverage.toFixed(1), count: recipe.ratingCount })}
                  data-cy="menu-card-rating"
                >
                  <ForkRatingIcon size={13} fill={1} className={styles.ratingFork} />
                  <span aria-hidden="true">{recipe.ratingAverage.toFixed(1)}</span>
                </span>
              ) : null}
              {borrowed.includes(course) ? (
                <span className={styles.borrowed} data-cy="menu-card-borrowed">
                  {t('results.borrowed')}
                </span>
              ) : null}
            </span>
            <span className={styles.minutes}>{formatDuration(t, recipe.minutes)}</span>
          </li>
        ))}
      </ul>

      <footer className={styles.footer}>
        <p className={styles.total} data-cy="menu-card-total">
          {t('results.total', { time: formatDuration(t, menu.totalMinutes) })}
        </p>
        <p className={styles.missing} data-cy="menu-card-missing">
          {missing.length > 0 ? t('recipeCard.missing', { items: missing.join(', ') }) : t('recipeCard.nothingMissing')}
        </p>
        {addToList ? (
          <div className={styles.addToList} data-cy="menu-card-footer-action">
            {addToList}
          </div>
        ) : null}
      </footer>
    </article>
  );
}
