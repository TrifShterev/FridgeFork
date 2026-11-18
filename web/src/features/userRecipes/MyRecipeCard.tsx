import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { MyRecipeStatus } from '../../api/generated/model/myRecipeStatus';
import type { MyRecipeSummaryDto } from '../../api/generated/model/myRecipeSummaryDto';
import { Visibility } from '../../api/generated/model/visibility';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { toCourse } from '../../ui/catalogue';
import { formatDate, formatDuration } from '../../ui/format';
import { TrashIcon } from '../../ui/Icon/icons';
import { PlaceholderPhoto } from '../../ui/PlaceholderPhoto/PlaceholderPhoto';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import styles from './UserRecipes.module.css';

const STATUS_TONE: Record<MyRecipeStatus, TagTone> = {
  pending: 'notice',
  public: 'success',
  private: 'neutral',
  rejected: 'missing',
};

export interface MyRecipeCardProps {
  recipe: MyRecipeSummaryDto;
  /** True while the translation retry for this recipe is running. */
  retrying?: boolean;
  /** True while "Add to My Kitchen" is running for this recipe. */
  addingToKitchen?: boolean;
  onRetry: (recipe: MyRecipeSummaryDto) => void;
  onDelete: (recipe: MyRecipeSummaryDto) => void;
  onRequestVisibility: (recipe: MyRecipeSummaryDto) => void;
  onAddToKitchen: (recipe: MyRecipeSummaryDto) => void;
}

/** One of the signed-in user's recipes: status, reviewer note, translation state and the edit actions. */
export function MyRecipeCard({
  recipe,
  retrying = false,
  addingToKitchen = false,
  onRetry,
  onDelete,
  onRequestVisibility,
  onAddToKitchen,
}: MyRecipeCardProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const course = toCourse(recipe.course);
  const approved = recipe.status === MyRecipeStatus.public || recipe.status === MyRecipeStatus.private;
  const showNote = recipe.moderationNote !== null && recipe.moderationNote.trim() !== '';
  const showRetry = recipe.translationMissing && recipe.canEdit;
  const languages = recipe.languages.map((entry) => entry.lang.toUpperCase()).join(', ');

  return (
    <article className={styles.card} data-cy="my-recipes-card">
      <div className={styles.cardPhoto}>
        <PlaceholderPhoto course={course} seed={recipe.slug} compact data-cy="my-recipes-no-photo" />
      </div>
      <div className={styles.cardBody}>
        <div className={styles.cardHead}>
          <h2 className={styles.cardTitle}>
            {approved ? (
              <Link to={paths.recipe(lang, recipe.slug)} className={styles.cardLink} data-cy="my-recipes-title">
                {recipe.title}
              </Link>
            ) : (
              <span data-cy="my-recipes-title">{recipe.title}</span>
            )}
          </h2>
          <div className={styles.cardTags}>
            <Tag tone={STATUS_TONE[recipe.status]} data-cy="my-recipes-status">
              {t(`userRecipes.status.${recipe.status}`)}
            </Tag>
            {approved && recipe.requestedVisibility !== null ? (
              <Tag tone="notice" data-cy="my-recipes-visibility-request">
                {t(
                  recipe.requestedVisibility === Visibility.public
                    ? 'userRecipes.card.requestedPublic'
                    : 'userRecipes.card.requestedPrivate',
                )}
              </Tag>
            ) : null}
            {!approved && recipe.requestedVisibility !== null ? (
              <Tag tone="neutral" data-cy="my-recipes-planned-visibility">
                {t(
                  recipe.requestedVisibility === Visibility.public
                    ? 'userRecipes.card.willBePublic'
                    : 'userRecipes.card.willBePrivate',
                )}
              </Tag>
            ) : null}
            {approved && recipe.inKitchen ? (
              <Tag tone="pantry" data-cy="my-recipes-in-kitchen">
                {t('userRecipes.card.inKitchen')}
              </Tag>
            ) : null}
          </div>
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

        {approved || recipe.canEdit ? (
          <div className={styles.cardActions}>
            {approved ? (
              <ButtonLink to={`${paths.recipe(lang, recipe.slug)}?print=1`} variant="outline" size="sm" data-cy="my-recipes-print">
                {t('userRecipes.card.print')}
              </ButtonLink>
            ) : null}
            {approved && !recipe.inKitchen ? (
              <Button
                variant="outline"
                size="sm"
                loading={addingToKitchen}
                onClick={() => {
                  onAddToKitchen(recipe);
                }}
                data-cy="my-recipes-add-kitchen"
              >
                {t('userRecipes.card.addToKitchen')}
              </Button>
            ) : null}
            {recipe.canRequestVisibilityChange ? (
              <Button
                variant="outline"
                size="sm"
                onClick={() => {
                  onRequestVisibility(recipe);
                }}
                data-cy="my-recipes-request-visibility"
              >
                {t(recipe.status === MyRecipeStatus.public ? 'userRecipes.card.makePrivate' : 'userRecipes.card.makePublic')}
              </Button>
            ) : null}
            {recipe.canEdit ? (
              <>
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
              </>
            ) : null}
          </div>
        ) : null}
      </div>
    </article>
  );
}
