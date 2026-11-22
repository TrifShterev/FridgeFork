import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { useRateRecipe, useRemoveRecipeRating } from '../../api/generated/endpoints/me/me';
import { getGetRecipeQueryKey } from '../../api/generated/endpoints/recipes/recipes';
import type { RecipeDetailDto } from '../../api/generated/model/recipeDetailDto';
import type { RecipeRatingDto } from '../../api/generated/model/recipeRatingDto';
import { useIsSignedIn } from '../../api/authToken';
import { isApiError, isRateLimited } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { cx } from '../../ui/cx';
import { ForkRatingIcon } from '../../ui/Icon/icons';
import { useToast } from '../../ui/Toast/toastContext';
import { useSaveGate } from '../auth/saveGateContext';
import styles from './RecipeRating.module.css';

const LEVELS = [1, 2, 3, 4, 5] as const;
type Level = (typeof LEVELS)[number];

/** The 8 little forks thrown out by a vote; each flies its own way (see :nth-child in the CSS). */
const BURST = [0, 1, 2, 3, 4, 5, 6, 7] as const;

function toLevel(value: number): Level {
  return Math.min(5, Math.max(1, Math.round(value))) as Level;
}

interface RecipeRatingProps {
  recipeId: string;
  slug: string;
  rating: RecipeRatingDto;
  /** The author cannot rate their own recipe. */
  isMine: boolean;
  className?: string;
}

/** The Fork-o-meter: everyone sees the average, signed-in readers vote with 1 to 5 forks. */
export function RecipeRating({ recipeId, slug, rating, isMine, className }: RecipeRatingProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { requestLogin } = useSaveGate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const rateMutation = useRateRecipe();
  const removeMutation = useRemoveRecipeRating();
  const [hover, setHover] = useState<Level | null>(null);
  const [burst, setBurst] = useState<{ level: Level; key: number } | null>(null);
  const forks = useRef<(HTMLButtonElement | null)[]>([]);
  const busy = rateMutation.isPending || removeMutation.isPending;

  const myStars = rating.myStars ?? null;
  const average = rating.average ?? null;
  const shown = hover ?? myStars ?? 0;

  /** Every cached copy of this recipe (the key also holds language, sign-in state and servings) gets the new rating. */
  const apply = (next: RecipeRatingDto) => {
    queryClient.setQueriesData<RecipeDetailDto>({ queryKey: [getGetRecipeQueryKey(encodeURIComponent(slug))[0]] }, (old) =>
      old ? { ...old, rating: next } : old,
    );
  };

  const fail = (error: unknown) => {
    let message = t('errors.generic');
    if (isApiError(error)) {
      if (error.status === 409 && error.problem.code === 'rating-own-recipe') message = t('recipe.rating.errors.own');
      else if (isRateLimited(error)) message = t('recipe.rating.errors.limit');
      else if (error.status === 401) message = t('errors.sessionExpired');
      else if (error.kind === 'network') message = t('errors.network');
    }
    toast.show({ message, tone: 'error', 'data-cy': 'recipe-rating-error-toast' });
  };

  const vote = (level: Level) => {
    if (!signedIn) {
      requestLogin('rate');
      return;
    }
    if (busy) return;
    rateMutation.mutate(
      { recipeId, data: { stars: level } },
      {
        onSuccess: (next) => {
          apply(next);
          setBurst((previous) => ({ level, key: (previous?.key ?? 0) + 1 }));
          toast.show({ message: t('recipe.rating.toast'), tone: 'success', durationMs: 3500, 'data-cy': 'recipe-rating-toast' });
        },
        onError: fail,
      },
    );
  };

  const takeBack = () => {
    removeMutation.mutate(
      { recipeId },
      {
        onSuccess: (next) => {
          apply(next);
          setBurst(null);
          toast.show({ message: t('recipe.rating.removedToast'), tone: 'info', durationMs: 3000, 'data-cy': 'recipe-rating-removed-toast' });
        },
        onError: fail,
      },
    );
  };

  const onKeyDown = (event: KeyboardEvent<HTMLButtonElement>, level: Level) => {
    let target: Level | null = null;
    if (event.key === 'ArrowRight' || event.key === 'ArrowUp') target = Math.min(5, level + 1) as Level;
    else if (event.key === 'ArrowLeft' || event.key === 'ArrowDown') target = Math.max(1, level - 1) as Level;
    else if (event.key === 'Home') target = 1;
    else if (event.key === 'End') target = 5;
    if (target === null) return;
    event.preventDefault();
    forks.current[target - 1]?.focus();
  };

  const numberFormat = new Intl.NumberFormat(lang, { minimumFractionDigits: 1, maximumFractionDigits: 1 });
  const hasVotes = average !== null && rating.count > 0;
  let prompt = t('recipe.rating.prompt');
  if (hover !== null) prompt = t(`recipe.rating.level.${hover}`);
  else if (myStars !== null) prompt = t('recipe.rating.yours', { label: t(`recipe.rating.level.${toLevel(myStars)}`) });

  return (
    <section className={cx(styles.rating, className)} aria-labelledby="recipe-rating-title" data-cy="recipe-rating">
      <h2 id="recipe-rating-title" className={styles.heading}>
        {t('recipe.rating.title')}
      </h2>

      <div className={styles.average}>
        {hasVotes ? (
          <>
            <span
              className={styles.averageForks}
              role="img"
              aria-label={t('recipe.rating.averageLabel', { value: numberFormat.format(average) })}
              data-cy="recipe-rating-average-forks"
            >
              {LEVELS.map((level) => (
                <ForkRatingIcon key={level} size={22} fill={Math.min(1, Math.max(0, average - (level - 1)))} className={styles.averageFork} />
              ))}
            </span>
            <span className={styles.number} data-cy="recipe-rating-average">
              {numberFormat.format(average)}
            </span>
            <span className={styles.caption} data-cy="recipe-rating-caption">
              {t(`recipe.rating.caption.${toLevel(average)}`)}
            </span>
            <span className={styles.count} data-cy="recipe-rating-count">
              {t('recipe.rating.count', { count: rating.count })}
            </span>
          </>
        ) : (
          <>
            <span className={styles.caption} data-cy="recipe-rating-empty">
              {t('recipe.rating.none')}
            </span>
            <BlogLink article={BLOG_ARTICLE.dinnerRoulette} textKey="blogLinks.ratingsHow" data-cy="recipe-rating-blog-link" />
          </>
        )}
      </div>

      {isMine ? (
        <p className={styles.own} data-cy="recipe-rating-own">
          {t('recipe.rating.own')}
        </p>
      ) : (
        <div className={styles.vote}>
          <div
            role="radiogroup"
            aria-label={t('recipe.rating.voteLabel')}
            className={styles.forks}
            onMouseLeave={() => {
              setHover(null);
            }}
            data-cy="recipe-rating-vote"
          >
            {LEVELS.map((level) => {
              const active = level <= shown;
              return (
                <button
                  key={level}
                  ref={(node) => {
                    forks.current[level - 1] = node;
                  }}
                  type="button"
                  role="radio"
                  aria-checked={myStars === level}
                  aria-label={t('recipe.rating.forkLabel', { count: level, label: t(`recipe.rating.level.${level}`) })}
                  tabIndex={level === (myStars ?? 1) ? 0 : -1}
                  disabled={busy}
                  className={cx(styles.fork, active && styles.forkOn, hover !== null && level === hover && styles.forkHover)}
                  onMouseEnter={() => {
                    setHover(level);
                  }}
                  onFocus={() => {
                    setHover(level);
                  }}
                  onBlur={() => {
                    setHover(null);
                  }}
                  onKeyDown={(event) => {
                    onKeyDown(event, level);
                  }}
                  onClick={() => {
                    vote(level);
                  }}
                  data-cy={`recipe-rating-fork-${level}`}
                >
                  <ForkRatingIcon size={34} fill={active ? 1 : 0} className={styles.forkIcon} />
                  {burst?.level === level ? (
                    <span key={burst.key} className={styles.burst} aria-hidden="true" data-cy="recipe-rating-burst">
                      {BURST.map((piece) => (
                        <span key={piece} className={styles.crumb}>
                          <ForkRatingIcon size={12} fill={1} />
                        </span>
                      ))}
                    </span>
                  ) : null}
                </button>
              );
            })}
          </div>
          <p className={styles.label} aria-live="polite" data-cy="recipe-rating-label">
            {prompt}
          </p>
          {myStars !== null ? (
            <button type="button" className={styles.remove} disabled={busy} onClick={takeBack} data-cy="recipe-rating-remove">
              {t('recipe.rating.remove')}
            </button>
          ) : null}
        </div>
      )}
    </section>
  );
}
