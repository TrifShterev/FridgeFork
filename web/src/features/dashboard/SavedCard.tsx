import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { cx } from '../../ui/cx';
import type { Course, Difficulty } from '../../ui/catalogue';
import { formatDuration } from '../../ui/format';
import { ForkRatingIcon } from '../../ui/Icon/icons';
import { TicketPhoto } from '../../ui/RecipeTicket/TicketPhoto';
import styles from './SavedCard.module.css';

export interface SavedCardProps {
  title: string;
  href: string;
  course: Course;
  seed: string;
  imageUrl?: string | null;
  /** "SAVED 12 NOV": printed above the title. */
  eyebrow: string;
  /** Next to the eyebrow, e.g. the "My recipe" tag. */
  eyebrowExtra?: ReactNode;
  totalMinutes?: number;
  difficulty?: Difficulty;
  rating?: { average: number; count: number };
  /** The buttons: add to list, cookbook, plan, remove. */
  actions: ReactNode;
  /** "Cook this" label. */
  cookLabel: string;
  className?: string;
  /** Root selector. Children: `-photo`, `-title`, `-meta`, `-rating`, `-cook`. */
  'data-cy'?: string;
}

/** A saved recipe as a horizontal card: photo on the left, then date, title, meta and the actions. Plain text only. */
export function SavedCard({
  title,
  href,
  course,
  seed,
  imageUrl,
  eyebrow,
  eyebrowExtra,
  totalMinutes,
  difficulty,
  rating,
  actions,
  cookLabel,
  className,
  'data-cy': dataCy = 'saved-card',
}: SavedCardProps) {
  const { t } = useTranslation();
  const titleId = useId();
  const meta = [
    t(`course.${course}`),
    totalMinutes === undefined ? null : formatDuration(t, totalMinutes),
    difficulty ? t(`difficulty.${difficulty}`) : null,
  ]
    .filter((part): part is string => part !== null)
    .join(' · ');
  return (
    <article className={cx(styles.card, className)} aria-labelledby={titleId} data-cy={dataCy}>
      <div className={styles.photo}>
        <TicketPhoto imageUrl={imageUrl} alt="" course={course} seed={seed} data-cy={`${dataCy}-photo`} />
      </div>
      <div className={styles.body}>
        <p className={styles.eyebrow}>
          <span>{eyebrow}</span>
          {eyebrowExtra}
        </p>
        <h3 id={titleId} className={styles.title}>
          <Link to={href} className={styles.titleLink} data-cy={`${dataCy}-title`}>
            {title}
          </Link>
        </h3>
        <p className={styles.meta} data-cy={`${dataCy}-meta`}>
          {meta}
          {rating ? (
            <span
              className={styles.rating}
              role="img"
              data-cy={`${dataCy}-rating`}
              aria-label={t('recipeCard.rating', { average: rating.average.toFixed(1), count: rating.count })}
            >
              {' · '}
              <ForkRatingIcon size={14} />
              <strong>{rating.average.toFixed(1)}</strong> ({rating.count})
            </span>
          ) : null}
        </p>
        <div className={styles.actions}>
          <Link to={href} className={styles.cook} data-cy={`${dataCy}-cook`}>
            {cookLabel}
          </Link>
          {actions}
        </div>
      </div>
    </article>
  );
}
