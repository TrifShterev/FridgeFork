import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { cx } from '../cx';
import { CloseIcon } from '../Icon/icons';
import { IconButton } from '../IconButton/IconButton';
import { DIALOG_CHANGE_EVENT } from '../Modal/dialogEvents';
import styles from './Toast.module.css';
import { ToastContext, type ToastApi, type ToastOptions, type ToastTone } from './toastContext';

/** Error toasts and toasts with an action stay at least this long (WCAG 2.2.1: time to read and act). */
const MIN_ACTIONABLE_MS = 10_000;

interface ToastEntry {
  id: string;
  message: string;
  tone: ToastTone;
  durationMs: number;
  action: ToastOptions['action'];
  dataCy: string;
}

/** Where focus goes when the toast that holds it disappears: the element focus came from, else <main>. */
function restoreFocus(previous: Element | null) {
  const target =
    previous instanceof HTMLElement && previous.isConnected && !previous.closest('[inert]')
      ? previous
      : document.querySelector<HTMLElement>('main');
  if (!target) return;
  if (target.tabIndex < 0 && !target.hasAttribute('tabindex')) target.setAttribute('tabindex', '-1');
  target.focus({ preventScroll: true });
}

/** The innermost open dialog (a confirm opened on top of another one is the last in the document). */
function topDialog(): Element | null {
  const open = document.querySelectorAll('dialog[open]');
  return open.length > 0 ? (open[open.length - 1] ?? null) : null;
}

function ToastItem({ entry, onDismiss }: { entry: ToastEntry; onDismiss: (id: string) => void }) {
  const { t } = useTranslation();
  const { id, durationMs } = entry;
  const rootRef = useRef<HTMLDivElement>(null);
  const [paused, setPaused] = useState(false);
  const remainingRef = useRef(durationMs);
  const previousFocusRef = useRef<Element | null>(null);

  // The timer runs only while the pointer is away and focus is outside; it resumes with what was left.
  useEffect(() => {
    if (durationMs <= 0 || paused) return;
    const startedAt = Date.now();
    const timer = window.setTimeout(() => {
      onDismiss(id);
    }, remainingRef.current);
    return () => {
      window.clearTimeout(timer);
      remainingRef.current = Math.max(0, remainingRef.current - (Date.now() - startedAt));
    };
  }, [id, durationMs, paused, onDismiss]);

  // Removing a toast that holds focus must not drop focus on <body>.
  useLayoutEffect(() => {
    const root = rootRef.current;
    return () => {
      if (root?.contains(document.activeElement)) {
        const previous = previousFocusRef.current;
        window.requestAnimationFrame(() => {
          restoreFocus(previous);
        });
      }
    };
  }, []);

  return (
    <div
      ref={rootRef}
      className={cx(styles.toast, styles[entry.tone])}
      role={entry.tone === 'error' ? 'alert' : undefined}
      onMouseEnter={() => {
        setPaused(true);
      }}
      onMouseLeave={() => {
        if (!rootRef.current?.contains(document.activeElement)) setPaused(false);
      }}
      onFocus={(event) => {
        if (!(event.relatedTarget instanceof Node && rootRef.current?.contains(event.relatedTarget))) {
          previousFocusRef.current = event.relatedTarget instanceof Element ? event.relatedTarget : null;
        }
        setPaused(true);
      }}
      onBlur={(event) => {
        if (!(event.relatedTarget instanceof Node && rootRef.current?.contains(event.relatedTarget))) setPaused(false);
      }}
      data-cy={entry.dataCy}
    >
      <p className={styles.message}>{entry.message}</p>
      {entry.action ? (
        entry.action.onClick ? (
          <button
            type="button"
            className={styles.action}
            onClick={() => {
              onDismiss(id);
              entry.action?.onClick?.();
            }}
            data-cy={entry.action['data-cy'] ?? 'toast-undo'}
          >
            {entry.action.label}
          </button>
        ) : (
          <Link
            to={entry.action.to}
            className={styles.action}
            onClick={() => {
              onDismiss(id);
            }}
            data-cy={`${entry.dataCy}-action`}
          >
            {entry.action.label}
          </Link>
        )
      ) : null}
      <IconButton
        icon={<CloseIcon />}
        tone="inverse"
        className={styles.dismiss}
        onClick={() => {
          onDismiss(id);
        }}
        aria-label={t('toast.dismiss')}
        data-cy={`${entry.dataCy}-dismiss`}
      />
    </div>
  );
}

/** Provides useToast() and renders the polite live region for notifications. */
export function ToastProvider({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const [toasts, setToasts] = useState<ToastEntry[]>([]);
  // A modal <dialog> makes everything outside it inert and covers the page, so while one is open the region lives inside it.
  const [dialogHost, setDialogHost] = useState<Element | null>(null);
  const counter = useRef(0);

  useEffect(() => {
    const sync = () => {
      setDialogHost(topDialog());
    };
    window.addEventListener(DIALOG_CHANGE_EVENT, sync);
    return () => {
      window.removeEventListener(DIALOG_CHANGE_EVENT, sync);
    };
  }, []);

  const dismiss = useCallback((id: string) => {
    setToasts((current) => current.filter((toast) => toast.id !== id));
  }, []);

  const show = useCallback((options: ToastOptions) => {
    counter.current += 1;
    const id = `toast-${counter.current}`;
    const tone = options.tone ?? 'info';
    const requested = options.durationMs ?? 5000;
    const sticky = tone === 'error' || options.action !== undefined;
    const entry: ToastEntry = {
      id,
      message: options.message,
      tone,
      durationMs: requested > 0 && sticky ? Math.max(requested, MIN_ACTIONABLE_MS) : requested,
      action: options.action,
      dataCy: options['data-cy'] ?? 'toast',
    };
    setDialogHost(topDialog());
    setToasts((current) => [...current.slice(-2), entry]); // at most three on screen
    return id;
  }, []);

  const api = useMemo<ToastApi>(() => ({ show, dismiss }), [show, dismiss]);

  const region = (
    <section className={styles.region} aria-label={t('toast.region')} aria-live="polite" data-cy="toast-region">
      {toasts.map((entry) => (
        <ToastItem key={entry.id} entry={entry} onDismiss={dismiss} />
      ))}
    </section>
  );

  return (
    <ToastContext value={api}>
      {children}
      {dialogHost ? createPortal(region, dialogHost) : region}
    </ToastContext>
  );
}
