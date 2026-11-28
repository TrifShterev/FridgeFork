import { useIsSignedIn } from '../api/authToken';
import { EmailConfirmBanner } from '../features/auth/EmailConfirmBanner';
import { useCurrentUser } from '../features/auth/session';

/** Banners that sit inside `main`, above the page (shared by both layouts). */
export function ShellBanners() {
  const signedIn = useIsSignedIn();
  const user = useCurrentUser();
  return signedIn && user && !user.emailConfirmed ? <EmailConfirmBanner email={user.email} /> : null;
}
