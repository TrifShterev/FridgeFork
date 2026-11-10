import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { MyRecipeStatus } from '../../api/generated/model/myRecipeStatus';
import type { MyRecipeSummaryDto } from '../../api/generated/model/myRecipeSummaryDto';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse, type Course } from '../../ui/catalogue';
import { cx } from '../../ui/cx';
import { formatDate, formatDuration } from '../../ui/format';
import { TrashIcon } from '../../ui/Icon/icons';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import styles from './UserRecipes.module.css';

const STATUS_TONE: Record<MyRecipeStatus, TagTone> = {
  pending: 'notice',
  approved: 'success',
  rejected: 'missing',
  hidden: 'neutral',
};

const COURSE_CLASS: Record<Course, string> = {
  starter: styles.courseStarter ?? '',
  main: styles.courseMain ?? '',
  dessert: styles.courseDessert ?? '',
  side: styles.courseOther ?? '',
  drink: styles.courseOther ?? '',
  other: styles.courseOther ?? '',
};

export interface MyRecipeCardProps {
  recipe: MyRecipeSummaryDto;
  /** True while the translation retry for this recipe is running. */
  retrying?: boolean;
  onRetry: (recipe: MyRecipeSummaryDto) => void;
  onDelete: (recipe: MyRecipeSummaryDto) => void;
}

/** One of the signed-in user's recipes: status, reviewer note, translation state and the edit actions. */
export function MyRecipeCard({ recipe, retrying = false, onRetry, onDelete }: MyRecipeCardProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const course = toCourse(recipe.course);
  const showNote = recipe.status === MyRecipeStatus.rejected && recipe.moderationNote !== null && recipe.moderationNote.trim() !== '';
  const showRetry = recipe.translationMissing && recipe.canEdit;
  const languages = recipe.languages.map((entry) => entry.lang.toUpperCase()).join(', ');

  return (
    <article className={styles.card} data-cy="my-recipes-card">
      <div className={cx(styles.cardTint, COURSE_CLASS[course])} aria-hidden="true" />
      <div className={styles.cardBody}>
        <div className={styles.cardHead}>
          <h2 className={styles.cardTitle}>
            {recipe.status === MyRecipeStatus.approved ? (
              <Link to={paths.recipe(lang, recipe.slug)} className={styles.cardLink} data-cy="my-recipes-title">
                {recipe.title}
              </Link>
            ) : (
              <span data-cy="my-recipes-title">{recipe.title}</span>
            )}
          </h2>
          <Tag tone={STATUS_TONE[recipe.status]} data-cy="my-recipes-status">
            {t(`userRecipes.status.${recipe.status}`)}
          </Tag>
        </div>

        <p className={styles.cardMeta} data-cy="my-recipes-meta">
          {recipe.course ? `${t(`course.${recipe.course}`)} · ` : ''}
          {formatDuration(t, recipe.minutes)}
          {languages === '' ? '' : ` · ${languages}`}
          {' · '}
          {t('userRecipes.card.updated', { date: formatDate(lang, recipe.updatedAt) })}
        </p>

        {recipe.status === MyRecipeStatus.pending ? (
          <p className={styles.cardHint} data-cy="my-recipes-pending-hint">
            {t('userRecipes.card.pendingHint')}
          </p>
        ) : null}

        {showNote ? (
          <div className={styles.note} data-cy="my-recipes-note-box">
            <p className={styles.noteLabel}>{t('userRecipes.card.noteLabel')}</p>
            <p className={styles.noteText} data-cy="my-recipes-note">
              {recipe.moderationNote}
            </p>
          </div>
        ) : null}

        {showRetry ? (
          <div className={styles.translationMissing} role="status" data-cy="my-recipes-translation-missing">
            <p>{t('userRecipes.card.translationMissing')}</p>
            <Button
              variant="outline"
              size="sm"
              loading={retrying}
              onClick={() => {
                onRetry(recipe);
              }}
              data-cy="my-recipes-retry"
            >
              {t('userRecipes.card.retry')}
            </Button>
          </div>
        ) : null}

        {recipe.canEdit ? (
          <div className={styles.cardActions}>
            <ButtonLink to={paths.myRecipeEdit(lang, recipe.id)} variant="outline" size="sm" data-cy="my-recipes-edit">
              {t('userRecipes.card.edit')}
            </ButtonLink>
            <Button
              variant="ghost"
              size="sm"
              iconStart={<TrashIcon />}
              aria-label={t('userRecipes.card.deleteLabel', { title: recipe.title })}
              onClick={() => {
                onDelete(recipe);
              }}
              data-cy="my-recipes-delete"
            >
              {t('userRecipes.card.delete')}
            </Button>
          </div>
        ) : null}
      </div>
    </article>
  );
}
