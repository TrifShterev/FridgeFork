import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { Button } from '../Button/Button';
import { buttonClasses } from '../Button/buttonClasses';
import type { Course, Difficulty } from '../catalogue';
import { Chip } from '../Chip/Chip';
import { cx } from '../cx';
import { formatDuration } from '../format';
import { NutritionBadge } from '../NutritionBadge/NutritionBadge';
import type { CardNutrition } from '../nutritionFormat';
import { BookmarkIcon, ForkRatingIcon } from '../Icon/icons';
import { PlaceholderPhoto } from '../PlaceholderPhoto/PlaceholderPhoto';
import { useImageFallback } from '../useImageFallback';
import { SourceLink } from '../SourceLink/SourceLink';
import { Tag } from '../Tag/Tag';
import styles from './RecipeCard.module.css';

export interface RecipeCardProps {
  /** Plain text (never HTML). */
  title: string;
  /** Router path of the recipe page, e.g. /en/recipes/spanish-omelette. */
  href: string;
  /** Picks the placeholder photo set and the course chip. */
  course: Course;
  /** When missing (or it fails to load), the card shows a placeholder photo with a "No picture yet" watermark and the course chip. */
  imageUrl?: string | null;
  /** Stable text (the recipe slug) that picks which of the course's placeholder photos is shown. Defaults to href. */
  seed?: string;
  totalMinutes?: number;
  difficulty?: Difficulty;
  servings?: number;
  description?: string;
  /** Diet codes (e.g. "vegan"): up to 2 chips, then "+N". */
  diets?: readonly string[];
  /** Fridge products this recipe uses (shows "Uses N of your products" and green chips). */
  usedProducts?: readonly string[];
  missingProducts?: readonly string[];
  optionalProducts?: readonly string[];
  /** Machine-translated recipes (a user recipe shown in another language) show "Automatically translated". */
  isMachineTranslated?: boolean;
  /** https source link (anything else is dropped). */
  sourceUrl?: string | null;
  /** Catalogue recipes link to their named source without nofollow; the default 'web' is the safe nofollow ugc variant. */
  sourceKind?: 'catalogue' | 'web';
  /** Fork-o-meter badge (a small fork and "4.3 (12)") in the meta line. Pass it only when count >= 1. */
  rating?: { average: number; count: number };
  /** Energy badge ("420 kcal") after the time in the meta line. Leave it out (or null) to show nothing. */
  nutrition?: CardNutrition | null;
  /** Shows the Save toggle on the media when provided. */
  onToggleSave?: () => void;
  saved?: boolean;
  /**
   * Optional extra action (e.g. "Add missing to list"), shown in the actions area above "View recipe".
   * The feature that owns the action supplies it, so ui/ stays free of feature code. Full variant only.
   */
  footerAction?: ReactNode;
  /** full = results card with details and "View recipe"; compact = small clickable idea card. */
  variant?: 'full' | 'compact';
  className?: string;
  /**
   * Root selector (default "recipe-card"). Children: `-title`, `-meta`, `-photo` and `-course` (photo variant), `-no-photo` (placeholder root), `-no-photo-watermark`, `-no-photo-course`, `-save`, `-uses`,
   * `-rating`, `-nutrition`, `-used-product`, `-missing`, `-tag-translated`, `-source`, `-footer-action`, `-view`.
   */
  'data-cy'?: string;
}

/** Intrinsic size of the photo (it is scaled by CSS); stops layout shift. */
const PHOTO_SIZE = 480;
/** Diet chips shown before "+N". */
const MAX_DIETS = 2;

const courseClass: Record<Course, string | undefined> = {
  starter: styles.courseStarter,
  main: styles.courseMain,
  dessert: styles.courseDessert,
  side: styles.courseOther,
  drink: styles.courseOther,
  other: styles.courseOther,
};

/** Recipe summary card, with its photo or the placeholder photo variant. */
export function RecipeCard({
  title,
  href,
  course,
  imageUrl,
  seed,
  totalMinutes,
  difficulty,
  servings,
  description,
  diets,
  usedProducts,
  missingProducts,
  optionalProducts,
  isMachineTranslated = false,
  sourceUrl,
  sourceKind = 'web',
  onToggleSave,
  saved = false,
  rating,
  nutrition,
  footerAction,
  variant = 'full',
  className,
  'data-cy': dataCy = 'recipe-card',
}: RecipeCardProps) {
  const { t } = useTranslation();
  const titleId = useId();
  const compact = variant === 'compact';
  const sel = (suffix: string) => `${dataCy}-${suffix}`;
  // A photo that fails to load falls back to the placeholder photo. Remembering the failed URL (instead of a flag)
  // resets the fallback by itself when the card is given another image.
  const { photoUrl, imgProps } = useImageFallback(imageUrl);

  const meta = [
    totalMinutes === undefined ? null : formatDuration(t, totalMinutes),
    difficulty ? t(`difficulty.${difficulty}`) : null,
    !compact && servings !== undefined ? t('recipeCard.servings', { count: servings }) : null,
  ]
    .filter((part): part is string => part !== null)
    .join(' · ');

  let missingLine: string | null = null;
  if (missingProducts && missingProducts.length > 0) missingLine = t('recipeCard.missing', { items: missingProducts.join(', ') });
  else if (optionalProducts && optionalProducts.length > 0) missingLine = t('recipeCard.optional', { items: optionalProducts.join(', ') });
  else if (usedProducts) missingLine = t('recipeCard.nothingMissing');

  return (
    <article className={cx(styles.card, compact && styles.compact, className)} aria-labelledby={titleId} data-cy={dataCy}>
      <div className={styles.media}>
        {photoUrl ? (
          <>
            <img
              className={styles.photo}
              src={photoUrl}
              alt={title}
              width={PHOTO_SIZE}
              height={PHOTO_SIZE}
              loading="lazy"
              decoding="async"
              {...imgProps}
              data-cy={sel('photo')}
            />
            <span className={cx(styles.courseChip, courseClass[course])} data-cy={sel('course')}>
              {t(`course.${course}`)}
            </span>
          </>
        ) : (
          <PlaceholderPhoto course={course} seed={seed ?? href} compact={compact} data-cy={sel('no-photo')}>
            <span className={cx(styles.courseChip, courseClass[course])} data-cy={sel('no-photo-course')}>
              {t(`course.${course}`)}
            </span>
          </PlaceholderPhoto>
        )}
        {onToggleSave ? (
          // One stable name; the pressed state is aria-pressed (and the filled icon), so the label never flips.
          <Button
            variant={saved ? 'primary' : 'secondary'}
            size="md"
            className={styles.save}
            aria-pressed={saved}
            aria-label={t('recipeCard.saveRecipe', { title })}
            iconStart={<BookmarkIcon filled={saved} />}
            onClick={onToggleSave}
            data-cy={sel('save')}
          >
            {compact ? null : t('recipeCard.save')}
          </Button>
        ) : null}
      </div>

      <div className={styles.body}>
        {/* The title is the card's one link (stretched over the card). The meta line follows it in the DOM. */}
        <h3 id={titleId} className={styles.title} data-cy={sel('title')}>
          <Link to={href} className={styles.titleLink} data-cy={sel('view')}>
            {title}
          </Link>
        </h3>
        {meta || rating || nutrition ? (
          <p className={styles.meta} data-cy={sel('meta')}>
            {meta}
            {nutrition ? (
              <>
                {meta ? ' · ' : null}
                <NutritionBadge nutrition={nutrition} data-cy={sel('nutrition')} />
              </>
            ) : null}
            {rating ? (
              <>
                {meta || nutrition ? ' · ' : null}
                <span className={styles.rating} data-cy={sel('rating')} role="img" aria-label={t('recipeCard.rating', { average: rating.average.toFixed(1), count: rating.count })}>
                  <ForkRatingIcon size={14} fill={1} className={styles.ratingFork} />
                  <span aria-hidden="true">{`${rating.average.toFixed(1)} (${rating.count})`}</span>
                </span>
              </>
            ) : null}
          </p>
        ) : null}

        {diets && diets.length > 0 ? (
          <ul className={styles.diets} data-cy={sel('diets')}>
            {diets.slice(0, MAX_DIETS).map((diet) => (
              <li key={diet}>
                <Tag tone="diet" data-cy={sel('diet')}>
                  {t(`diets.${diet as 'vegan'}.title`)}
                </Tag>
              </li>
            ))}
            {diets.length > MAX_DIETS ? (
              <li>
                <Tag tone="neutral" data-cy={sel('diet-more')}>
                  {t('recipeTicket.moreCount', { count: diets.length - MAX_DIETS })}
                </Tag>
              </li>
            ) : null}
          </ul>
        ) : null}

        {isMachineTranslated ? (
          <div className={styles.tags}>
            <Tag tone="notice" data-cy={sel('tag-translated')}>
              {t('tags.autoTranslated')}
            </Tag>
          </div>
        ) : null}

        {!compact && description ? <p className={styles.description}>{description}</p> : null}

        {!compact && usedProducts ? (
          <>
            <p className={styles.uses} data-cy={sel('uses')}>
              {t('recipeCard.uses', { count: usedProducts.length })}
            </p>
            {usedProducts.length > 0 ? (
              <ul className={styles.chips}>
                {usedProducts.map((product) => (
                  <li key={product}>
                    <Chip variant="match" label={product} data-cy={sel('used-product')} />
                  </li>
                ))}
              </ul>
            ) : null}
          </>
        ) : null}

        {!compact && missingLine ? (
          <p className={styles.missing} data-cy={sel('missing')}>
            {missingLine}
          </p>
        ) : null}

        {!compact && sourceKind === 'catalogue' ? (
          <div className={styles.source}>
            <SourceLink href={sourceUrl} kind={sourceKind} data-cy={sel('source')} />
          </div>
        ) : null}

        {!compact ? (
          <div className={styles.actions}>
            {footerAction ? (
              <div className={styles.footerAction} data-cy={sel('footer-action')}>
                {footerAction}
              </div>
            ) : null}
            {/* Looks like the "View recipe" button; the title link above is the real (single) link. */}
            <span className={buttonClasses({ variant: 'dark', size: 'lg', block: true })} aria-hidden="true" data-cy={sel('view-label')}>
              {t('recipeCard.viewRecipe')}
            </span>
          </div>
        ) : null}
      </div>
    </article>
  );
}
