import './ui/fonts';
import './ui/tokens.css';
import './app/global.css';
import './i18n/i18n';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { RouterProvider } from 'react-router/dom';
import { readString, writeString } from './lib/storage';
import { bootstrapSession } from './api/http';
import { AppProviders } from './app/AppProviders';
import { LegalReacceptGate } from './features/legal/LegalReacceptGate';
import { router } from './app/router';

// A lazy chunk that no longer exists (new deploy, re-optimised dev deps): reload once, never in a loop.
window.addEventListener('vite:preloadError', (event) => {
  const key = 'ff:preload-reload';
  const last = Number(readString(key) ?? 0);
  if (Date.now() - last < 10_000) return;
  // If storage is unavailable we cannot guard against a loop, so let the error surface instead.
  if (!writeString(key, String(Date.now()))) return;
  event.preventDefault();
  window.location.reload();
});

// Silent refresh only when this browser had a session before; guests make no call.
void bootstrapSession();

const container = document.getElementById('root');
if (!container) throw new Error('Missing #root element');

createRoot(container).render(
  <StrictMode>
    <AppProviders>
      <RouterProvider router={router} />
      <LegalReacceptGate />
    </AppProviders>
  </StrictMode>,
);
