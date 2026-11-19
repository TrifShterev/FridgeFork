import { useEffect, useRef, useState } from 'react';

/**
 * Moves focus to the first invalid field of a form (`aria-invalid="true"`), else to its first alert, after a failed
 * submit. Call `request()` in the same handler that sets the errors; the focus moves once they are on screen.
 */
export function useFocusFirstError<T extends HTMLElement = HTMLFormElement>() {
  const ref = useRef<T>(null);
  const [tick, setTick] = useState(0);
  useEffect(() => {
    if (tick === 0) return;
    const root = ref.current;
    const target = root?.querySelector<HTMLElement>('[aria-invalid="true"]') ?? root?.querySelector<HTMLElement>('[role="alert"]');
    if (!target) return;
    if (!target.matches('input, select, textarea, button, a[href]')) target.setAttribute('tabindex', '-1');
    target.focus();
  }, [tick]);
  return {
    ref,
    request: () => {
      setTick((value) => value + 1);
    },
  };
}
