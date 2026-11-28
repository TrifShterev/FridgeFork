import { useEffect, useState } from 'react';

const QUERY = '(max-width: 768px)';

/**
 * True on phone-width screens (the tab-bar layout). False on the server and on the first client render (so markup
 * matches); `matchMedia` is read in an effect only.
 */
export function useIsPhone(): boolean {
  const [phone, setPhone] = useState(false);
  useEffect(() => {
    if (typeof window.matchMedia !== 'function') return undefined;
    const media = window.matchMedia(QUERY);
    const update = () => {
      setPhone(media.matches);
    };
    update();
    media.addEventListener('change', update);
    return () => {
      media.removeEventListener('change', update);
    };
  }, []);
  return phone;
}
