import { useIsSignedIn } from '../api/authToken';
import { EmailConfirmBanner } from '../features/auth/EmailConfirmBanner';
import { useCurrentUser } from '../features/auth/session';
import { PaymentFailedBanner } from '../features/billing/PaymentFailedBanner';

/** Banners that sit inside `main`, above the page (shared by both layouts). */
export function ShellBanners() {
  const signedIn = useIsSignedIn();
  const user = useCurrentUser();
  if (!signedIn || !user) return null;
  return (
    <>
      {user.emailConfirmed ? null : <EmailConfirmBanner email={user.email} />}
      {user.paymentFailedAt ? <PaymentFailedBanner companyAdmin={user.company?.isCompanyAdmin === true} /> : null}
    </>
  );
}
