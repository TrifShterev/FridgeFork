import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import styles from './PlaceholderPhoto.module.css';

export interface PlaceholderPhotoProps {
  /** API course (or 'other'). Anything that has no photo set of its own (null, undefined, 'other') uses the generic set. */
  course?: string | null | undefined;
  /** Stable text (the recipe slug or id): the same seed always picks the same one of the 3 photos. */
  seed: string;
  /** Smaller watermark, for the compact card. It also uses the small photo file (480 px wide), as a card shows it small. */
  compact?: boolean;
  /**
   * The placeholder is the page's largest element (the hero of a recipe or an article, the first card of a list): load it at
   * once, with high priority and a preload hint in the head, instead of lazily.
   */
  priority?: boolean;
  className?: string;
  /** Overlay content (e.g. the course chip), drawn above the watermark. */
  children?: ReactNode;
  /** Root selector. The watermark gets `<data-cy>-watermark`. */
  'data-cy': string;
}

const VARIANTS = 3;
/** Pixel size of the placeholder files (the CSS fills the parent's box; the attributes only stop layout shift). */
const PHOTO_WIDTH = 800;
const PHOTO_HEIGHT = 533;
/** The small copies (`-sm`) for compact cards. */
const SMALL_WIDTH = 480;
const SMALL_HEIGHT = 320;
const SET_NAMES = ['starter', 'main', 'dessert', 'side', 'drink'] as const;
const GENERIC = 'generic';

// Vite turns each file into its hashed URL; nothing is fetched until an <img> uses it.
const imageUrls = import.meta.glob<string>('../../assets/placeholders/*.webp', {
  eager: true,
  query: '?url',
  import: 'default',
});

/** FNV-1a: a tiny stable hash, so a recipe keeps its picture across renders, pages and sessions. */
function hashSeed(seed: string): number {
  let hash = 0x811c9dc5;
  for (let index = 0; index < seed.length; index += 1) {
    hash ^= seed.charCodeAt(index);
    hash = Math.imul(hash, 0x01000193);
  }
  return hash >>> 0;
}

function setFor(course: string | null | undefined): string {
  const name = course ?? GENERIC;
  return (SET_NAMES as readonly string[]).includes(name) ? name : GENERIC;
}

function placeholderUrl(course: string | null | undefined, seed: string, small: boolean): string | undefined {
  const variant = (hashSeed(seed) % VARIANTS) + 1;
  return imageUrls[`../../assets/placeholders/${setFor(course)}-${variant}${small ? '-sm' : ''}.webp`];
}

/**
 * The "no picture yet" stand-in for a recipe without a photo: a stock photo chosen by course and seed, with a
 * diagonal translated watermark so it is never mistaken for the real dish. The photo is decorative.
 * The parent sizes it (it fills its box).
 */
export function PlaceholderPhoto({ course, seed, compact = false, priority = false, className, children, 'data-cy': dataCy }: PlaceholderPhotoProps) {
  const { t } = useTranslation();
  const url = placeholderUrl(course, seed, compact);

  return (
    <div className={cx(styles.root, compact && styles.compact, className)} data-cy={dataCy}>
      {url && priority ? <link rel="preload" as="image" href={url} fetchPriority="high" /> : null}
      {url ? (
        <img
          className={styles.image}
          src={url}
          alt=""
          width={compact ? SMALL_WIDTH : PHOTO_WIDTH}
          height={compact ? SMALL_HEIGHT : PHOTO_HEIGHT}
          loading={priority ? 'eager' : 'lazy'}
          decoding="async"
          {...(priority ? { fetchPriority: 'high' as const } : {})}
        />
      ) : null}
      <span className={styles.watermark} aria-hidden="true" data-cy={`${dataCy}-watermark`}>
        {t('photo.noPictureYet')}
      </span>
      {children}
    </div>
  );
}
