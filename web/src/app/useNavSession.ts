import { useIsBootstrapping, useIsSignedIn } from '../api/authToken';
import { RoleLevel } from '../api/generated/model/roleLevel';
import { isAdminUser, useCapabilities, useCurrentUser, useSignOut } from '../features/auth/session';
import type { NavSession } from '../ui/nav/navSession';

/**
 * The navigation's view of the visitor, built from GET /me. Capabilities come from the API and are never re-derived here:
 * the lock icons just read the flags. While /me is loading no item shows a lock.
 */
export function useNavSession(): { session: NavSession; onLogout: () => void } {
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const user = useCurrentUser();
  const capabilities = useCapabilities();
  const signOut = useSignOut();

  const level = user?.roleLevel;
  const isAdmin = isAdminUser(user);
  // Premium and staff already have everything the plans page sells.
  const isTopPlan = level === RoleLevel.premium || isAdmin || level === RoleLevel.superAdmin;
  const unknown = bootstrapping || (signedIn && user === null);

  const session: NavSession = {
    signedIn,
    pending: bootstrapping && !signedIn,
    displayName: user?.displayName ?? user?.email ?? '',
    avatar: user ? { kind: user.avatar.kind, presetId: user.avatar.presetId, url: user.avatar.url } : null,
    planBadge: level === RoleLevel.pro ? 'pro' : level === RoleLevel.premium ? 'premium' : null,
    isAdmin,
    canManageCompany: capabilities.canManageCompanyUsers,
    showPlans: !isTopPlan,
    canSnapFridge: capabilities.canSnapFridge,
    access: unknown
      ? null
      : {
          search: capabilities.canSearchCatalogue,
          planner: capabilities.canUsePlanner,
          cookbooks: capabilities.canUseCookbooks,
          shoppingList: capabilities.canUseShoppingList,
          myRecipes: capabilities.canSubmitRecipes,
        },
  };

  return {
    session,
    onLogout: () => {
      void signOut();
    },
  };
}
