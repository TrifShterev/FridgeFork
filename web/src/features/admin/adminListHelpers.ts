import { useRef } from 'react';

/**
 * Where focus and the scroll position go after the page changes: the result count above the list. Without this a
 * keyboard or screen-reader user who pressed "Next" below a long list is left at the bottom of the new page.
 */
export function useListTop() {
  const ref = useRef<HTMLParagraphElement>(null);
  const focusTop = () => {
    const element = ref.current;
    if (!element) return;
    element.focus({ preventScroll: true });
    element.scrollIntoView({ block: 'start' });
  };
  return { ref, focusTop };
}

/** A copy of `items` in the order `compare` gives (or as they are when there is none). */
export function sortedBy<T>(items: readonly T[], compare: ((a: T, b: T) => number) | null): readonly T[] {
  return compare === null ? items : [...items].sort(compare);
}
