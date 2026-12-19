import { useLayoutEffect, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation } from 'react-router';
import { useLanguage } from '../i18n/useLanguage';
import { setFallbackTitle } from '../seo/fallbackTitle';
import { VisuallyHidden } from '../ui/VisuallyHidden/VisuallyHidden';

/** Route (without the language prefix) → title key. First match wins; pages that set their own title override it afterwards. */
const ROUTE_TITLES = [
  [/^\/?$/, 'routeTitle.home'],
  [/^\/fridge\/scans\/?$/, 'routeTitle.scans'],
  [/^\/fridge\/snap\/?$/, 'routeTitle.snap'],
  [/^\/fridge\/?$/, 'routeTitle.fridge'],
  [/^\/snap-my-fridge\/?$/, 'routeTitle.snapMyFridge'],
  [/^\/recipes\/(cuisine|course)\/[^/]+\/?$/, 'routeTitle.hub'],
  [/^\/blog(\/|$)/, 'routeTitle.blog'],
  [/^\/shopping-list\/?$/, 'routeTitle.shoppingList'],
  [/^\/recipes\/[^/]+\/?$/, 'routeTitle.recipe'],
  [/^\/recipes\/?$/, 'routeTitle.recipes'],
  [/^\/diets\/?$/, 'routeTitle.diets'],
  [/^\/dashboard\/cookbooks\//, 'routeTitle.cookbook'],
  [/^\/dashboard\/?$/, 'routeTitle.dashboard'],
  [/^\/shopping-list\/shop\/?$/, 'routeTitle.shoppingBasket'],
  [/^\/shopping-list\/print\/?$/, 'routeTitle.shoppingListPrint'],
  [/^\/my-recipes\/new\/?$/, 'routeTitle.myRecipeNew'],
  [/^\/my-recipes\/[^/]+\/edit\/?$/, 'routeTitle.myRecipeEdit'],
  [/^\/my-recipes\/?$/, 'routeTitle.myRecipes'],
  [/^\/search\/?$/, 'routeTitle.search'],
  [/^\/pro\/?$/, 'routeTitle.pro'],
  [/^\/checkout\/return\/?$/, 'routeTitle.checkoutReturn'],
  [/^\/checkout\/?$/, 'routeTitle.checkout'],
  [/^\/withdraw\/?$/, 'routeTitle.withdraw'],
  [/^\/login\/?$/, 'routeTitle.login'],
  [/^\/signup\/?$/, 'routeTitle.signup'],
  [/^\/account\/?$/, 'routeTitle.account'],
  [/^\/confirm-email\/?$/, 'routeTitle.confirmEmail'],
  [/^\/auth\/external\/done\/?$/, 'routeTitle.signingIn'],
  [/^\/terms\/?$/, 'routeTitle.terms'],
  [/^\/privacy\/?$/, 'routeTitle.privacy'],
  [/^\/about\/?$/, 'routeTitle.about'],
  [/^\/contact\/?$/, 'routeTitle.contact'],
  [/^\/forgot-password\/?$/, 'routeTitle.forgotPassword'],
  [/^\/reset-password\/?$/, 'routeTitle.resetPassword'],
  [/^\/admin\/review\/submissions\//, 'routeTitle.adminSubmission'],
  [/^\/admin\/review\/[^/]+\/?$/, 'routeTitle.adminRecipeReview'],
  [/^\/admin\/review\/?$/, 'routeTitle.adminReview'],
  [/^\/admin\/recipes\/new\/?$/, 'routeTitle.adminRecipeNew'],
  [/^\/admin\/recipes\/[^/]+\/?$/, 'routeTitle.adminRecipeEdit'],
  [/^\/admin\/recipes\/?$/, 'routeTitle.adminRecipes'],
  [/^\/admin\/users\/?$/, 'routeTitle.adminUsers'],
  [/^\/admin\/withdrawals\/?$/, 'routeTitle.adminWithdrawals'],
  [/^\/admin\/comments\/?$/, 'routeTitle.adminComments'],
  [/^\/admin\/scans\/?$/, 'routeTitle.adminScans'],
  [/^\/admin\/audit\/?$/, 'routeTitle.adminAudit'],
  [/^\/admin\/go-live\/?$/, 'routeTitle.adminGoLive'],
  [/^\/admin\/shop-hints\/?$/, 'routeTitle.adminShopHints'],
  [/^\/admin\/allergens\/?$/, 'routeTitle.adminAllergens'],
  [/^\/admin\/nutrition\/?$/, 'routeTitle.adminNutrition'],
  [/^\/admin\/features\/?$/, 'routeTitle.adminFeatures'],
  [/^\/admin\/retailers\/new\/?$/, 'routeTitle.adminRetailerNew'],
  [/^\/admin\/retailers\/[^/]+\/?$/, 'routeTitle.adminRetailer'],
  [/^\/admin\/retailers\/?$/, 'routeTitle.adminRetailers'],
  [/^\/admin\/ai\/?$/, 'routeTitle.adminAi'],
  [/^\/admin\/organizations\/[^/]+\/?$/, 'routeTitle.adminOrganization'],
  [/^\/admin\/organizations\/?$/, 'routeTitle.adminOrganizations'],
  [/^\/admin\/?$/, 'routeTitle.admin'],
  [/^\/company\/users\/[^/]+\/?$/, 'routeTitle.companyUser'],
  [/^\/company\/users\/?$/, 'routeTitle.companyUsers'],
  [/^\/company\/submissions\/[^/]+\/?$/, 'routeTitle.companySubmission'],
  [/^\/company\/submissions\/?$/, 'routeTitle.companySubmissions'],
  [/^\/company\/?$/, 'routeTitle.company'],
] as const;

const LANG_PREFIX = /^\/(bg|en|fi)(?=\/|$)/;

function titleKey(pathname: string): (typeof ROUTE_TITLES)[number][1] | 'routeTitle.notFound' {
  const path = pathname.replace(LANG_PREFIX, '') || '/';
  for (const [pattern, key] of ROUTE_TITLES) if (pattern.test(path)) return key;
  return 'routeTitle.notFound';
}

/**
 * Per-route page title, and the screen-reader side of client-side navigation (WCAG 2.4.2, 2.4.3, 4.1.3):
 * the title is set on every route, and after a navigation (not the first load) focus moves to the page's
 * <h1> (else <main>) and the new title is announced politely.
 */
export function RouteAnnouncer() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { pathname, hash } = useLocation();
  const [announcement, setAnnouncement] = useState('');
  const previousRef = useRef<string | null>(null);
  const key = titleKey(pathname);
  const title = t(key);
  const appName = t('common.appName');

  // Layout effect: runs before the page's own passive effects, so pages that set a richer title (recipe, legal, about) win.
  useLayoutEffect(() => {
    setFallbackTitle(`${title} · ${appName}`);
  }, [title, appName, pathname]);

  const pathNoLang = pathname.replace(LANG_PREFIX, '') || '/';
  useEffect(() => {
    const previous = previousRef.current;
    previousRef.current = pathNoLang;
    // First load, a language switch (same page) and in-page links (#hash) keep focus where it is.
    if (previous === null || previous === pathNoLang || hash !== '') return;
    const frame = window.requestAnimationFrame(() => {
      const main = document.getElementById('main');
      const heading = main?.querySelector<HTMLElement>('h1');
      const target = heading ?? main;
      if (target) {
        if (!target.hasAttribute('tabindex')) target.setAttribute('tabindex', '-1');
        target.focus({ preventScroll: true });
      }
      setAnnouncement(document.title);
    });
    return () => {
      window.cancelAnimationFrame(frame);
    };
  }, [pathNoLang, hash, lang]);

  return (
    <VisuallyHidden role="status" aria-live="polite" data-cy="route-announcer">
      {announcement}
    </VisuallyHidden>
  );
}
