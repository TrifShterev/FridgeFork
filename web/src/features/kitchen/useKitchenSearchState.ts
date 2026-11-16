import { useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router';
import { useDebouncedValue } from '../../lib/useDebouncedValue';

/** The search text, kept in the address (`?q=`) after a short pause in typing. `query` is the debounced, trimmed text. */
export function useKitchenSearchState(): { text: string; setText: (text: string) => void; query: string } {
  const [params, setParams] = useSearchParams();
  const [text, setText] = useState(params.get('q') ?? '');
  const query = useDebouncedValue(text.trim(), 300);
  const written = useRef(params.get('q') ?? '');

  useEffect(() => {
    if (query === written.current) return;
    written.current = query;
    setParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        if (query === '') next.delete('q');
        else next.set('q', query);
        return next;
      },
      { replace: true },
    );
  }, [query, setParams]);

  return { text, setText, query };
}
