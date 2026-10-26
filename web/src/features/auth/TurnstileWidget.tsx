import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import styles from './Auth.module.css';

/** Sent when no site key is configured (development): the dev API uses a fake verifier that accepts any token. */
export const NO_WIDGET_TOKEN = 'turnstile-not-configured';

const SCRIPT_SRC = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';
const SITE_KEY = (import.meta.env.VITE_TURNSTILE_SITE_KEY ?? '').trim();

interface TurnstileApi {
  render: (
    container: HTMLElement,
    options: {
      sitekey: string;
      language: string;
      callback: (token: string) => void;
      'expired-callback': () => void;
      'error-callback': () => void;
    },
  ) => string;
  reset: (widgetId: string) => void;
  remove: (widgetId: string) => void;
}

let scriptPromise: Promise<TurnstileApi> | null = null;

function turnstileOnWindow(): TurnstileApi | undefined {
  return (window as unknown as { turnstile?: TurnstileApi }).turnstile;
}

/** Loads the Cloudflare script once, on demand (only the login page needs it). */
function loadTurnstile(): Promise<TurnstileApi> {
  scriptPromise ??= new Promise<TurnstileApi>((resolve, reject) => {
    const existing = turnstileOnWindow();
    if (existing) {
      resolve(existing);
      return;
    }
    const script = document.createElement('script');
    script.src = SCRIPT_SRC;
    script.async = true;
    script.onload = () => {
      const api = turnstileOnWindow();
      if (api) resolve(api);
      else reject(new Error('Turnstile did not initialise'));
    };
    script.onerror = () => {
      reject(new Error('Turnstile failed to load'));
    };
    document.head.append(script);
  }).catch((error: unknown) => {
    scriptPromise = null; // allow a retry on the next mount
    throw error;
  });
  return scriptPromise;
}

export interface TurnstileWidgetProps {
  /** Called with a fresh token, or null while the token is missing or expired. */
  onToken: (token: string | null) => void;
  /** Change this value to reset the widget (a Turnstile token is single-use). */
  resetKey: number;
}

/** Cloudflare Turnstile. Without a configured site key it renders nothing and reports a placeholder token. */
export function TurnstileWidget({ onToken, resetKey }: TurnstileWidgetProps) {
  const { t, i18n } = useTranslation();
  const containerRef = useRef<HTMLDivElement>(null);
  const widgetIdRef = useRef<string | null>(null);
  const onTokenRef = useRef(onToken);
  const language = i18n.language;

  useEffect(() => {
    onTokenRef.current = onToken;
  }, [onToken]);

  useEffect(() => {
    if (SITE_KEY === '') {
      onTokenRef.current(NO_WIDGET_TOKEN);
      return;
    }
    let cancelled = false;
    onTokenRef.current(null);
    loadTurnstile()
      .then((api) => {
        const container = containerRef.current;
        if (cancelled || !container) return;
        widgetIdRef.current = api.render(container, {
          sitekey: SITE_KEY,
          language,
          callback: (token) => {
            onTokenRef.current(token);
          },
          'expired-callback': () => {
            onTokenRef.current(null);
          },
          'error-callback': () => {
            onTokenRef.current(null);
          },
        });
      })
      .catch(() => {
        onTokenRef.current(null);
      });
    return () => {
      cancelled = true;
      const id = widgetIdRef.current;
      widgetIdRef.current = null;
      if (id !== null) turnstileOnWindow()?.remove(id);
    };
  }, [language]);

  useEffect(() => {
    if (resetKey === 0) return;
    const id = widgetIdRef.current;
    if (id === null) return;
    onTokenRef.current(null);
    turnstileOnWindow()?.reset(id);
  }, [resetKey]);

  if (SITE_KEY === '') return null;
  return (
    <div className={styles.turnstile} role="group" aria-label={t('auth.turnstile')} data-cy="auth-turnstile">
      <div ref={containerRef} />
    </div>
  );
}
