import { useTranslation } from 'react-i18next';
import { useConsent } from './useConsent';

/** Footer link that opens the consent banner again. */
export function CookieSettingsButton({ className }: { className?: string }) {
  const { t } = useTranslation();
  const { reopen } = useConsent();
  return (
    <button type="button" className={className} onClick={reopen} data-cy="footer-cookie-settings">
      {t('consent.label')}
    </button>
  );
}
