import type { AvatarKind } from '../Avatar/Avatar';

/** What the signed-in user's plan allows in the navigation. `true` = allowed, `false` = shows a lock. */
export interface NavAccess {
  search: boolean;
  planner: boolean;
  cookbooks: boolean;
  shoppingList: boolean;
  myRecipes: boolean;
}

export interface NavAvatar {
  kind: AvatarKind;
  presetId?: string | null;
  url?: string | null;
}

/**
 * Everything the navigation components need to know about the visitor. The app shell builds it from GET /me, so the
 * navigation never re-derives a rule: it only reads the capability flags.
 */
export interface NavSession {
  signedIn: boolean;
  /** The start-up silent refresh is still running: the shell shows a placeholder instead of Log in or the avatar. */
  pending: boolean;
  displayName: string;
  avatar: NavAvatar | null;
  /** The plan badge on the avatar (Pro and Premium only). */
  planBadge: 'pro' | 'premium' | null;
  isAdmin: boolean;
  canManageCompany: boolean;
  /** False for Premium and staff: they already have everything the plans page sells. */
  showPlans: boolean;
  canSnapFridge: boolean;
  /** Null while /me is still loading: nothing shows a lock until the capabilities are known. */
  access: NavAccess | null;
}

export const GUEST_NAV_SESSION: NavSession = {
  signedIn: false,
  pending: false,
  displayName: '',
  avatar: null,
  planBadge: null,
  isAdmin: false,
  canManageCompany: false,
  showPlans: true,
  canSnapFridge: false,
  access: { search: false, planner: false, cookbooks: false, shoppingList: false, myRecipes: false },
};

export type NavKey =
  | 'dashboard'
  | 'fridge'
  | 'recipes'
  | 'search'
  | 'planner'
  | 'cookbooks'
  | 'shopping-list'
  | 'my-recipes'
  | 'diets'
  | 'company'
  | 'admin';

/** Which items are locked for this visitor: 'guest' asks for an account, 'plan' says the plan lacks it. */
export function lockFor(key: NavKey, session: NavSession): 'guest' | 'plan' | null {
  const access = session.access;
  if (access === null) return null;
  let allowed = true;
  if (key === 'search') allowed = access.search;
  else if (key === 'planner') allowed = access.planner;
  else if (key === 'cookbooks') allowed = access.cookbooks;
  else if (key === 'shopping-list') allowed = access.shoppingList;
  else if (key === 'my-recipes') allowed = access.myRecipes;
  if (allowed) return null;
  return session.signedIn ? 'plan' : 'guest';
}

export interface NavLocation {
  /** The full pathname, with its language prefix. */
  pathname: string;
  search: string;
  lang: string;
  signedIn: boolean;
}

/** The pathname without its `/xx` language prefix: "/en/fridge" becomes "/fridge", "/en" becomes "/". */
export function pathWithoutLang(pathname: string, lang: string): string {
  const prefix = `/${lang}`;
  if (pathname === prefix) return '/';
  return pathname.startsWith(`${prefix}/`) ? pathname.slice(prefix.length) : pathname;
}

function under(path: string, base: string): boolean {
  return path === base || path.startsWith(`${base}/`);
}

/** Whether a destination is the current one. Planner and Cookbooks live on My Kitchen tabs, so they look at `?tab=`. */
export function isNavActive(key: NavKey, location: NavLocation): boolean {
  const path = pathWithoutLang(location.pathname, location.lang);
  const tab = new URLSearchParams(location.search).get('tab');
  switch (key) {
    case 'dashboard':
      if (path === '/') return location.signedIn;
      if (path === '/dashboard') return tab !== 'planner' && tab !== 'cookbooks';
      return false;
    case 'planner':
      return path === '/dashboard' && tab === 'planner';
    case 'cookbooks':
      return (path === '/dashboard' && tab === 'cookbooks') || under(path, '/dashboard/cookbooks');
    case 'fridge':
      return under(path, '/fridge');
    case 'recipes':
      // Exact: a recipe page and the cuisine/course hubs under /recipes are not the Suggestions page.
      return path === '/recipes' || path === '/recipes/';
    case 'search':
      return under(path, '/search');
    case 'shopping-list':
      return under(path, '/shopping-list');
    case 'my-recipes':
      return under(path, '/my-recipes');
    case 'diets':
      return under(path, '/diets');
    case 'company':
      return under(path, '/company');
    case 'admin':
      return under(path, '/admin');
  }
}
