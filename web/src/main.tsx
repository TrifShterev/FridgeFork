import './ui/fonts';
import './ui/tokens.css';
import './app/global.css';
import './i18n/i18n';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { RouterProvider } from 'react-router/dom';
import { readString, writeString } from './lib/storage';
import { bootstrapSession } from './api/http';
import { createQueryClient } from './api/queryClient';
import { AppProviders } from './app/AppProviders';
import { LegalReacceptGate } from './features/legal/LegalReacceptGate';
import { router } from './app/router';
import { applySeed } from './app/seed';
import { ServerTagsCleanup } from './app/ServerTagsCleanup';
import { isPrerendered, waitForFirstRoute } from './app/takeover';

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
const root = container;
const prerendered = isPrerendered(root);
// An edge-rendered page carries the data it was rendered from: seed the cache before the first render (no refetch).
const queryClient = createQueryClient();
applySeed(queryClient);
// Head tags the server wrote that the app has not replaced yet (the shell's noindex meta): removed after the first render.
const hasServerTags = prerendered || document.querySelector('[data-ff-prerender]') !== null;

// A prerendered page stays on screen (and readable) until the first route is ready; then React replaces it in one step.
const start = async (): Promise<void> => {
  if (prerendered) await waitForFirstRoute();

  createRoot(root).render(
    <StrictMode>
      <AppProviders queryClient={queryClient}>
        <RouterProvider router={router} />
        <LegalReacceptGate />
        {hasServerTags ? <ServerTagsCleanup container={root} /> : null}
      </AppProviders>
    </StrictMode>,
  );
};

void start();
