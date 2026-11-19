import { useState } from 'react';

/**
 * True once `value` differs from its baseline (compared as JSON, so keep it to plain form state). The baseline is
 * the first render; call `markClean()` after a save that keeps the form open to take the current value as the new one.
 */
export function useIsDirty(value: unknown): { dirty: boolean; markClean: () => void } {
  const current = JSON.stringify(value);
  const [baseline, setBaseline] = useState(current);
  return {
    dirty: current !== baseline,
    markClean: () => {
      setBaseline(current);
    },
  };
}
