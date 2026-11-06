import { useCallback, useSyncExternalStore } from 'react';
import { secondsUntil } from './countdown';

/**
 * Seconds remaining until `deadline` (ms since epoch), re-rendering once per change.
 * The value is derived from the wall clock, not from counting ticks, so it stays correct
 * when the tab is backgrounded (browsers throttle timers). The timer stops at 0 and on unmount.
 */
export function useCountdown(deadline: number | null): number {
  const subscribe = useCallback(
    (notify: () => void) => {
      if (deadline === null) return () => undefined;
      const tick = () => {
        notify();
        if (secondsUntil(deadline) === 0) window.clearInterval(id);
      };
      const id = window.setInterval(tick, 250);
      document.addEventListener('visibilitychange', notify);
      return () => {
        window.clearInterval(id);
        document.removeEventListener('visibilitychange', notify);
      };
    },
    [deadline],
  );
  const getSnapshot = useCallback(() => secondsUntil(deadline), [deadline]);
  return useSyncExternalStore(subscribe, getSnapshot, getSnapshot);
}
