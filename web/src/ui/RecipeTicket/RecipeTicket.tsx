import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { Course, Difficulty } from '../catalogue';
import { cx } from '../cx';
import { formatDuration } from '../format';
import { CheckIcon, CommentIcon, ForkRatingIcon, HeartIcon } from '../Icon/icons';
import { IconButton } from '../IconButton/IconButton';
import { NutritionBadge } from '../NutritionBadge/NutritionBadge';
import type { CardNutrition } from '../nutritionFormat';
import { Skeleton } from '../Skeleton/Skeleton';
import { Tag } from '../Tag/Tag';
import styles from './RecipeTicket.module.css';
import { TicketPhoto } from './TicketPhoto';

/** Diet chips shown on a ticket before "+N". */
const MAX_DIETS = 2;
/** Missing product names shown on a ticket before "+N". */
const MAX_MISSING = 2;

export interface RecipeTicketProps {
  /**
   * spin: the result of a spin ("Uses N of your products", "Missing: ..."). browse: no uses or missing lines (landing,
   * related recipes, hubs). preview: no actions at all (the recipe editor).
   */
  variant?: 'spin' | 'browse' | 'preview';
  /** column: the photo on top, full width (rails of dishes). row: a small photo on the left, the text beside it (Suggestions). */
  layout?: 'column' | 'row';
  /** Plain text (never HTML). */
  title: string;
  /** Router path of the recipe. Omit for `preview` (the title is then plain text). */
  href?: string;
  course: Course;
  difficulty?: Difficulty;
  totalMinutes?: number;
  /** 1-based position, printed as "#01" in the header. */
  index?: number;
  imageUrl?: string | null;
  /** Stable text (the slug) that picks the placeholder photo. Defaults to the href or the title. */
  seed?: string;
  /** Diet codes (e.g. "vegan"): up to 2 chips, then "+N". */
  diets?: readonly string[];
  /** `spin`: how many of the user's products the recipe uses. */
  usedCount?: number;
  /** `spin`: names of the missing products. Empty = "Nothing missing". Leave undefined to hide the line. */
  missing?: readonly string[];
  /** Fork-o-meter. A count of 0 (or no rating) shows "New". */
  rating?: { average: number; count: number } | null;
  commentCount?: number;
  /** Energy badge ("420 kcal") under the title. Leave it out (or null) to show nothing. */
  nutrition?: CardNutrition | null;
  /** Shows the save heart when provided. */
  onToggleSave?: () => void;
  saved?: boolean;
  /** Extra action under the body (e.g. "Add missing to shopping list"). Supplied by the owning feature. */
  footerAction?: ReactNode;
  /** Machine-translated recipes (a user recipe shown in another language) show "Automatically translated". */
  isMachineTranslated?: boolean;
  /** Greyed out with "No longer available"; the title is no longer a link. */
  unavailable?: boolean;
  /** Heading level of the title (default 3). */
  headingLevel?: 2 | 3 | 4;
  /** The first card of a list the visitor lands on: its photo loads at once, with high priority (it is the page's LCP element). */
  priority?: boolean;
  className?: string;
  /**
   * Root selector (default "recipe-ticket"). Children: `-header`, `-photo`, `-title`, `-link`, `-diets`, `-diet`, `-uses`,
   * `-missing`, `-footer-action`, `-score`, `-comments`, `-nutrition`, `-save`, `-cook`, `-unavailable`, `-tag-translated`.
   */
  'data-cy'?: string;
}

/** A recipe printed as an order ticket: berry clip, mono header, perforation, zigzag edge. Renders an `<li>`. */
export function RecipeTicket({
  variant = 'browse',
  layout = 'column',
  title,
  href,
  course,
  difficulty,
  totalMinutes,
  index,
  imageUrl,
  seed,
  diets,
  usedCount,
  missing,
  rating,
  commentCount,
  nutrition,
  onToggleSave,
  saved = false,
  footerAction,
  isMachineTranslated = false,
  unavailable = false,
  headingLevel = 3,
  priority = false,
  className,
  'data-cy': dataCy = 'recipe-ticket',
}: RecipeTicketProps) {
  const { t } = useTranslation();
  const titleId = useId();
  const sel = (suffix: string) => `${dataCy}-${suffix}`;
  const Heading = `h${headingLevel}` as const;
  const preview = variant === 'preview';
  const linked = !preview && !unavailable && href !== undefined;

  const headerParts = [
    index === undefined ? null : `#${String(index).padStart(2, '0')}`,
    t(`course.${course}`),
    difficulty ? t(`difficulty.${difficulty}`) : null,
  ].filter((part): part is string => part !== null);
  const time = totalMinutes === undefined ? null : formatDuration(t, totalMinutes);

  const shownDiets = (diets ?? []).slice(0, MAX_DIETS);
  const moreDiets = (diets?.length ?? 0) - shownDiets.length;

  const showUses = variant === 'spin' && usedCount !== undefined;
  const showMissing = variant === 'spin' && missing !== undefined;
  let missingText = '';
  if (missing && missing.length > 0) {
    const names = missing.slice(0, MAX_MISSING).join(', ');
    const more = missing.length - MAX_MISSING;
    missingText = t('recipeCard.missing', { items: more > 0 ? `${names}, ${t('recipeTicket.moreCount', { count: more })}` : names });
  }

  return (
    <li className={styles.item}>
      <article className={cx(styles.ticket, layout === 'row' && styles.row, unavailable && styles.unavailable, className)} aria-labelledby={titleId} data-cy={dataCy}>
        <span className={styles.clip} aria-hidden="true" />
        <div className={styles.paper}>
          <header className={styles.header} data-cy={sel('header')}>
            <span>{headerParts.join(' · ')}</span>
            {time ? <span>{time}</span> : null}
          </header>

          <div className={styles.body}>
            <TicketPhoto
              imageUrl={imageUrl}
              alt={title}
              course={course}
              seed={seed ?? href ?? title}
              priority={priority}
              data-cy={sel('photo')}
            />

            <div className={styles.main}>
            <Heading id={titleId} className={styles.title} data-cy={sel('title')}>
              {linked ? (
                <Link to={href} className={styles.link} data-cy={sel('link')}>
                  {title}
                </Link>
              ) : (
                title
              )}
            </Heading>

            {unavailable ? (
              <p className={styles.unavailableNote} data-cy={sel('unavailable')}>
                {t('recipeTicket.unavailable')}
              </p>
            ) : null}

            {shownDiets.length > 0 ? (
              <ul className={styles.diets} data-cy={sel('diets')}>
                {shownDiets.map((diet) => (
                  <li key={diet}>
                    <Tag tone="diet" data-cy={sel('diet')}>
                      {t(`diets.${diet as 'vegan'}.title`)}
                    </Tag>
                  </li>
                ))}
                {moreDiets > 0 ? (
                  <li>
                    <Tag tone="neutral" data-cy={sel('diet-more')}>
                      {t('recipeTicket.moreCount', { count: moreDiets })}
                    </Tag>
                  </li>
                ) : null}
              </ul>
            ) : null}

            {nutrition ? (
              <p className={styles.nutrition}>
                <NutritionBadge nutrition={nutrition} data-cy={sel('nutrition')} />
              </p>
            ) : null}

            {isMachineTranslated ? (
              <div className={styles.tags}>
                <Tag tone="notice" data-cy={sel('tag-translated')}>
                  {t('tags.autoTranslated')}
                </Tag>
              </div>
            ) : null}

            {showUses ? (
              <p className={styles.uses} data-cy={sel('uses')}>
                <CheckIcon size={14} />
                {t('recipeCard.uses', { count: usedCount })}
              </p>
            ) : null}
            {showMissing ? (
              <p className={missing.length > 0 ? styles.missing : styles.uses} data-cy={sel('missing')}>
                {missing.length > 0 ? missingText : (
                  <>
                    <CheckIcon size={14} />
                    {t('recipeCard.nothingMissing')}
                  </>
                )}
              </p>
            ) : null}

            {!preview && footerAction && !(showMissing && missing.length === 0) ? (
              <div className={styles.footerAction} data-cy={sel('footer-action')}>
                {footerAction}
              </div>
            ) : null}
            </div>
          </div>

          {!preview ? (
            <footer className={styles.footer}>
              <span
                role="img"
                className={styles.score}
                aria-label={rating && rating.count > 0 ? t('recipeCard.rating', { average: rating.average.toFixed(1), count: rating.count }) : t('recipeTicket.new')}
                data-cy={sel('score')}
              >
                <ForkRatingIcon size={16} fill={rating && rating.count > 0 ? 1 : 0} className={styles.fork} />
                <span aria-hidden="true">{rating && rating.count > 0 ? rating.average.toFixed(1) : t('recipeTicket.new')}</span>
              </span>
              {commentCount !== undefined ? (
                <span className={styles.comments} role="img" aria-label={t('recipeTicket.comments', { count: commentCount })} data-cy={sel('comments')}>
                  <CommentIcon size={16} />
                  <span aria-hidden="true">{commentCount}</span>
                </span>
              ) : null}
              {onToggleSave ? (
                <IconButton
                  round
                  className={styles.save}
                  icon={<HeartIcon filled={saved} />}
                  aria-label={saved ? t('recipeCard.savedRecipe', { title }) : t('recipeCard.saveRecipe', { title })}
                  aria-pressed={saved}
                  onClick={onToggleSave}
                  data-cy={sel('save')}
                />
              ) : null}
              {linked ? (
                // Looks like a pill link; the title above is the one real link (its hit area covers the ticket).
                <span className={styles.cook} aria-hidden="true" data-cy={sel('cook')}>
                  {t('recipeTicket.cook')}
                </span>
              ) : null}
            </footer>
          ) : null}
        </div>
      </article>
    </li>
  );
}

/** Ticket-shaped placeholder while recipes load. Renders an `<li>`; put it in a rail or a list. */
export function RecipeTicketSkeleton() {
  return (
    <li className={styles.item} aria-hidden="true">
      <div className={cx(styles.ticket, styles.skeleton)}>
        <div className={styles.paper}>
          <div className={styles.body}>
            <Skeleton width="sm" />
            <Skeleton shape="block" />
            <Skeleton shape="heading" width="lg" />
            <Skeleton width="md" />
          </div>
        </div>
      </div>
    </li>
  );
}
