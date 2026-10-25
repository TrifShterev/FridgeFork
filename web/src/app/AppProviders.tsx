import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import { createQueryClient } from '../api/queryClient';

export interface AppProvidersProps {
  children: ReactNode;
  /** Inject a client (e.g. a fresh one per Cypress component spec). Defaults to the app client. */
  queryClient?: QueryClient;
}

/**
 * App-wide providers that do not depend on the router: TanStack Query.
 * i18n needs no provider (react-i18next uses the instance from src/i18n/i18n.ts).
 * Toasts are provided by the shell (ToastProvider) because they render translated text.
 */
export function AppProviders({ children, queryClient }: AppProvidersProps) {
  const [defaultClient] = useState(createQueryClient);
  return <QueryClientProvider client={queryClient ?? defaultClient}>{children}</QueryClientProvider>;
}
