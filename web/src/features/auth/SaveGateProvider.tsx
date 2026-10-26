import { useCallback, useMemo, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { BookmarkIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import styles from './SaveGate.module.css';
import { rememberPendingSave, SaveGateContext, type PendingSave, type SaveGateApi } from './saveGateContext';

/** Screen 4: the "Log in to save" modal (Create free account, Log in, Not now). */
export function SaveGateProvider({ children }: { children: ReactNode }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const toast = useToast();
  const [open, setOpen] = useState(false);

  const requestSave = useCallback(
    (pending: PendingSave) => {
      if (signedIn) {
        // Saving needs the /me endpoints (Phase 3); until then say so instead of failing silently.
        toast.show({ message: t('gate.notYet'), tone: 'info', 'data-cy': 'gate-not-yet' });
        return;
      }
      rememberPendingSave(pending);
      setOpen(true);
    },
    [signedIn, toast, t],
  );

  const api = useMemo<SaveGateApi>(() => ({ requestSave }), [requestSave]);
  const close = () => {
    setOpen(false);
  };

  return (
    <SaveGateContext value={api}>
      {children}
      <Modal
        open={open}
        onClose={close}
        title={t('gate.title')}
        description={t('gate.body')}
        icon={<BookmarkIcon size={24} />}
        data-cy="save-gate"
      >
        <div className={styles.actions}>
          <ButtonLink to={paths.signup(lang)} variant="primary" size="lg" block onClick={close} data-cy="save-gate-signup">
            {t('gate.createAccount')}
          </ButtonLink>
          <ButtonLink to={paths.login(lang)} variant="outline" size="lg" block onClick={close} data-cy="save-gate-login">
            {t('gate.login')}
          </ButtonLink>
          <Button variant="ghost" size="md" block onClick={close} data-cy="save-gate-dismiss">
            {t('gate.notNow')}
          </Button>
        </div>
      </Modal>
    </SaveGateContext>
  );
}
