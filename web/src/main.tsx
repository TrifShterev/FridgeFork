import './ui/fonts';
import './ui/tokens.css';
import './app/global.css';
import './i18n/i18n';
import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { RouterProvider } from 'react-router/dom';
import { bootstrapSession } from './api/http';
import { AppProviders } from './app/AppProviders';
import { router } from './app/router';

// Silent refresh only when this browser had a session before; guests make no call.
void bootstrapSession();

const container = document.getElementById('root');
if (!container) throw new Error('Missing #root element');

createRoot(container).render(
  <StrictMode>
    <AppProviders>
      <RouterProvider router={router} />
    </AppProviders>
  </StrictMode>,
);
