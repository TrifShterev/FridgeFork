import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { MyRecipeStatus } from '../../api/generated/model/myRecipeStatus';
import type { MyRecipeSummaryDto } from '../../api/generated/model/myRecipeSummaryDto';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatDate, formatDuration } from '../../ui/format';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import styles from './MyRecipeRows.module.css';

const STATUS_TONE: Record<MyRecipeStatus, TagTone> = {
  pending: 'notice',
  public: 'success',
  private: 'neutral',
  rejected: 'missing',
};

/** How many of the user's recipes the My Kitchen tab lists; the rest are on the My recipes page. */
export const MY_RECIPE_ROWS = 5;

/**
 * The user's own recipes as rows in My Kitchen: title, a status chip that is always written out (never colour alone),
 * the course and time, and Edit while the recipe can still be changed.
 */
export function MyRecipeRows({ items }: { items: readonly MyRecipeSummaryDto[] }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <ul className={styles.rows} data-cy="dashboard-my-recipes-list">
      {items.slice(0, MY_RECIPE_ROWS).map((recipe) => {
        const approved = recipe.status === MyRecipeStatus.public || recipe.status === MyRecipeStatus.private;
        return (
          <li key={recipe.id} className={styles.row} data-cy="dashboard-my-recipe">
            <div className={styles.main}>
              <span className={styles.title} data-cy="dashboard-my-recipe-title">
                {approved ? (
                  <Link to={paths.recipe(lang, recipe.slug)} className={styles.link}>
                    {recipe.title}
                  </Link>
                ) : (
                  recipe.title
                )}
              </span>
              <span className={styles.meta}>
                {recipe.course ? `${t(`course.${recipe.course}`)} · ` : ''}
                {formatDuration(t, recipe.minutes)}
                {' · '}
                {t('userRecipes.card.updated', { date: formatDate(lang, recipe.updatedAt) })}
              </span>
            </div>
            <Tag tone={STATUS_TONE[recipe.status]} data-cy="dashboard-my-recipe-status">
              {t(`dashboard.myStatus.${recipe.status}`)}
            </Tag>
            {recipe.canEdit ? (
              <Link to={paths.myRecipeEdit(lang, recipe.id)} className={styles.edit} data-cy="dashboard-my-recipe-edit">
                {t('dashboard.myRecipeEdit')}
                <VisuallyHidden>{`: ${recipe.title}`}</VisuallyHidden>
              </Link>
            ) : null}
          </li>
        );
      })}
    </ul>
  );
}
