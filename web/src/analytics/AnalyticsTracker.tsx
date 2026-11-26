import { useEffect } from 'react';
import { useLocation } from 'react-router';
import { useLanguage } from '../i18n/useLanguage';
import { hydrateConsent } from '../features/consent/consentStore';
import { startAnalytics, trackPageView } from './ga';

/**
 * Starts analytics (a no-op without a measurement id) and reports a page view on every route change.
 * Renders nothing. Mounted once, inside the router. Nothing is sent until the visitor accepts.
 */
export function AnalyticsTracker() {
  const lang = useLanguage();
  const { pathname, search } = useLocation();

  useEffect(() => {
    // The stored choice is read here too, so a returning visitor who accepted is counted even on a page without the banner.
    hydrateConsent();
    startAnalytics();
  }, []);

  useEffect(() => {
    trackPageView(lang);
  }, [lang, pathname, search]);

  return null;
}
