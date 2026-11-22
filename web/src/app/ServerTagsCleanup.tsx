import { useEffect } from 'react';
import { dropServerTags } from './takeover';

/** First effect of the app after a prerendered page: the server's head tags and helper elements go, React's own stay. */
export function ServerTagsCleanup({ container }: { container: HTMLElement }) {
  useEffect(() => {
    dropServerTags(container);
  }, [container]);
  return null;
}
