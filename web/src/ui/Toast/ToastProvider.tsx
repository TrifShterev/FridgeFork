import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { cx } from '../cx';
import { CloseIcon } from '../Icon/icons';
import styles from './Toast.module.css';
import { ToastContext, type ToastApi, type ToastOptions, type ToastTone } from './toastContext';

interface ToastEntry {
  id: string;
  message: string;
  tone: ToastTone;
  durationMs: number;
  action: ToastOptions['action'];
  dataCy: string;
}

function ToastItem({ entry, onDismiss }: { entry: ToastEntry; onDismiss: (id: string) => void }) {
  const { t } = useTranslation();
  const { id, durationMs } = entry;

  useEffect(() => {
    if (durationMs <= 0) return;
    const timer = window.setTimeout(() => {
      onDismiss(id);
    }, durationMs);
    return () => {
      window.clearTimeout(timer);
    };
  }, [id, durationMs, onDismiss]);

  return (
    <div className={cx(styles.toast, styles[entry.tone])} role={entry.tone === 'error' ? 'alert' : undefined} data-cy={entry.dataCy}>
      <p className={styles.message}>{entry.message}</p>
      {entry.action ? (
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
      ) : null}
      <button
        type="button"
        className={styles.dismiss}
        onClick={() => {
          onDismiss(id);
        }}
        aria-label={t('toast.dismiss')}
        data-cy={`${entry.dataCy}-dismiss`}
      >
        <CloseIcon />
      </button>
    </div>
  );
}

/** Provides useToast() and renders the polite live region for notifications. */
export function ToastProvider({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const [toasts, setToasts] = useState<ToastEntry[]>([]);
  const counter = useRef(0);

  const dismiss = useCallback((id: string) => {
    setToasts((current) => current.filter((toast) => toast.id !== id));
  }, []);

  const show = useCallback((options: ToastOptions) => {
    counter.current += 1;
    const id = `toast-${counter.current}`;
    const entry: ToastEntry = {
      id,
      message: options.message,
      tone: options.tone ?? 'info',
      durationMs: options.durationMs ?? 5000,
      action: options.action,
      dataCy: options['data-cy'] ?? 'toast',
    };
    setToasts((current) => [...current.slice(-2), entry]); // at most three on screen
    return id;
  }, []);

  const api = useMemo<ToastApi>(() => ({ show, dismiss }), [show, dismiss]);

  return (
    <ToastContext value={api}>
      {children}
      <section className={styles.region} aria-label={t('toast.region')} aria-live="polite" data-cy="toast-region">
        {toasts.map((entry) => (
          <ToastItem key={entry.id} entry={entry} onDismiss={dismiss} />
        ))}
      </section>
    </ToastContext>
  );
}
