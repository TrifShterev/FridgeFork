import { createContext, useContext } from 'react';

export type ToastTone = 'info' | 'success' | 'error';

export interface ToastOptions {
  /** Already-translated, plain-text message. */
  message: string;
  tone?: ToastTone;
  /** Auto-dismiss delay; 0 keeps the toast until dismissed. Default 5000 ms. */
  durationMs?: number;
  /** An optional link shown after the message (e.g. "See Pro"); `to` is a router path. */
  action?: { label: string; to: string };
  /** Selector for this toast (default "toast"). */
  'data-cy'?: string;
}

export interface ToastApi {
  show: (options: ToastOptions) => string;
  dismiss: (id: string) => void;
}

export const ToastContext = createContext<ToastApi | null>(null);

/** Shows transient notifications. Must be used inside <ToastProvider>. */
export function useToast(): ToastApi {
  const api = useContext(ToastContext);
  if (!api) throw new Error('useToast must be used inside <ToastProvider>');
  return api;
}
