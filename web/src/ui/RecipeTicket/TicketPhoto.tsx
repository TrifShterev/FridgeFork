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
  /** Root selector; the placeholder gets `<data-cy>-placeholder`. */
  'data-cy': string;
}

/** Square ticket photo with the course placeholder as its fallback. A placeholder is decorative (no alt text). */
export function TicketPhoto({ imageUrl, alt, course, seed, className, 'data-cy': dataCy }: TicketPhotoProps) {
  const { photoUrl, imgProps } = useImageFallback(imageUrl);
  return (
    <div className={cx(styles.frame, className)}>
      {photoUrl ? (
        <img
          className={styles.image}
          src={photoUrl}
          alt={alt}
          width={PHOTO_SIZE}
          height={PHOTO_SIZE}
          loading="lazy"
          decoding="async"
          {...imgProps}
          data-cy={dataCy}
        />
      ) : (
        <PlaceholderPhoto course={course} seed={seed} compact data-cy={`${dataCy}-placeholder`} />
      )}
    </div>
  );
}
