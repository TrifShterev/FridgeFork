import { useCallback, useState, type ReactEventHandler, type RefCallback } from 'react';

export interface ImageFallback {
  /** The URL to render, or null when there is none or it failed (show the decorative placeholder). */
  photoUrl: string | null;
  /** Spread on the `<img>`: catches a load error, including one that fired before React attached its listener. */
  imgProps: { ref: RefCallback<HTMLImageElement>; onError: ReactEventHandler<HTMLImageElement> };
}

/**
 * A photo that fails to load is swapped for the placeholder, so the browser's broken-image icon and alt text never show.
 * The failed URL is remembered (not a flag), so the fallback resets by itself when another image is given.
 */
export function useImageFallback(imageUrl: string | null | undefined): ImageFallback {
  const [failedUrl, setFailedUrl] = useState<string | null>(null);
  const photoUrl = imageUrl && imageUrl !== failedUrl ? imageUrl : null;
  const ref = useCallback<RefCallback<HTMLImageElement>>(
    (img) => {
      // A failure that happened before hydration or before the listener was attached leaves `complete` with no pixels.
      if (img && photoUrl && img.complete && img.naturalWidth === 0) setFailedUrl(photoUrl);
    },
    [photoUrl],
  );
  const onError = useCallback<ReactEventHandler<HTMLImageElement>>(() => {
    if (photoUrl) setFailedUrl(photoUrl);
  }, [photoUrl]);
  return { photoUrl, imgProps: { ref, onError } };
}
