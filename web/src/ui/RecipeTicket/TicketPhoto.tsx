import type { Course } from '../catalogue';
import { cx } from '../cx';
import { PlaceholderPhoto } from '../PlaceholderPhoto/PlaceholderPhoto';
import { useImageFallback } from '../useImageFallback';
import styles from './TicketPhoto.module.css';

/** Intrinsic size of the photo (it is shown square and scaled by CSS); stops layout shift. */
const PHOTO_SIZE = 480;

export interface TicketPhotoProps {
  imageUrl?: string | null;
  /** Alt text of a real photo. Pass the recipe title; pass `""` where the name sits right beside the photo. */
  alt: string;
  course: Course;
  /** Picks which placeholder photo is shown. */
  seed: string;
  className?: string;
  /** The photo is the page's largest element (the first card of a list): load it at once, with high priority and a preload hint. */
  priority?: boolean;
  /** Root selector; the placeholder gets `<data-cy>-placeholder`. */
  'data-cy': string;
}

/** Square ticket photo with the course placeholder as its fallback. A placeholder is decorative (no alt text). */
export function TicketPhoto({ imageUrl, alt, course, seed, className, priority = false, 'data-cy': dataCy }: TicketPhotoProps) {
  const { photoUrl, imgProps } = useImageFallback(imageUrl);
  return (
    <div className={cx(styles.frame, className)}>
      {photoUrl && priority ? <link rel="preload" as="image" href={photoUrl} fetchPriority="high" /> : null}
      {photoUrl ? (
        <img
          className={styles.image}
          src={photoUrl}
          alt={alt}
          width={PHOTO_SIZE}
          height={PHOTO_SIZE}
          loading={priority ? 'eager' : 'lazy'}
          decoding="async"
          {...(priority ? { fetchPriority: 'high' as const } : {})}
          {...imgProps}
          data-cy={dataCy}
        />
      ) : (
        <PlaceholderPhoto course={course} seed={seed} compact priority={priority} data-cy={`${dataCy}-placeholder`} />
      )}
    </div>
  );
}
