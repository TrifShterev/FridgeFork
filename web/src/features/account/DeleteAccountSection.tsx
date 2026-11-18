import { useQueryClient } from '@tanstack/react-query';
import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { useNavigate } from 'react-router';
import { clearSession } from '../../api/authToken';
import { useDeleteMyAccount } from '../../api/generated/endpoints/me/me';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import { isAdminUser } from '../auth/session';
import styles from './Account.module.css';

export interface DeleteAccountSectionProps {
  user: CurrentUserDto;
}

/** Message for a failed `DELETE /me`: wrong password, locked out, re-login needed, or an account that cannot be deleted. */
function describeDeleteFailure(t: TFunction, failure: unknown): string {
  if (!isApiError(failure)) return t('account.delete.errors.generic');
  if (failure.kind === 'network') return t('errors.network');
  if (failure.kind === 'wrong-password' || failure.problem.code === 'wrong-password') return t('account.delete.errors.wrongPassword');
  if (failure.kind === 'locked-out' || failure.status === 429) return t('account.delete.errors.lockedOut');
  if (failure.problem.code === 'reauthentication-required') return t('account.delete.errors.reauth');
  if (failure.problem.code === 'account-not-deletable') return t('account.delete.errors.notDeletable');
  return t('account.delete.errors.generic');
}

/** "Delete account" with a confirm dialog (password only when the account has one). Hidden for Admin and above. */
export function DeleteAccountSection({ user }: DeleteAccountSectionProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [open, setOpen] = useState(false);
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const remove = useDeleteMyAccount();

  if (isAdminUser(user)) return null;

  const close = () => {
    setOpen(false);
    setPassword('');
    setError(null);
  };

  const confirm = () => {
    if (user.hasPassword && password === '') return;
    setError(null);
    remove.mutate(
      { data: { password: user.hasPassword ? password : null } },
      {
        onSuccess: () => {
          // The server already ended every session and cleared the refresh cookie: forget the session here without calling logout.
          // Navigate first so the route guard does not redirect to login, then drop the session.
          toast.show({ message: t('account.delete.done'), tone: 'success', 'data-cy': 'account-delete-toast' });
          // The data router resolves this promise once the new location is committed (lazy home chunk included),
          // so the account guard is gone before the session clears.
          void Promise.resolve(navigate(paths.home(lang), { replace: true, flushSync: true })).then(() => {
            clearSession();
            queryClient.removeQueries();
          });
        },
        onError: (failure) => {
          setError(describeDeleteFailure(t, failure));
        },
      },
    );
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    confirm();
  };

  return (
    <section className={styles.card} aria-labelledby="account-delete-title" data-cy="account-delete-section">
      <h2 id="account-delete-title" className={styles.h2}>
        {t('account.delete.title')}
      </h2>
      <p className={styles.muted}>{t('account.delete.lead')}</p>
      <div className={styles.actions}>
        <Button
          variant="outline"
          size="md"
          onClick={() => {
            setOpen(true);
          }}
          data-cy="account-delete"
        >
          {t('account.delete.button')}
        </Button>
      </div>

      <Modal
        open={open}
        onClose={close}
        title={t('account.delete.dialogTitle')}
        description={t('account.delete.dialogBody')}
        data-cy="account-delete-dialog"
      >
        <form onSubmit={submit} noValidate>
          {user.hasPassword ? (
            <Input
              label={t('account.delete.passwordLabel')}
              hint={t('account.delete.passwordHint')}
              type="password"
              value={password}
              onChange={(event) => {
                setPassword(event.target.value);
              }}
              autoComplete="current-password"
              required
              data-cy="account-delete-password"
            />
          ) : null}
          {error ? (
            <p className={styles.status} role="alert" data-cy="account-delete-error">
              {error}
            </p>
          ) : null}
          <div className={styles.actions}>
            <Button
              type="submit"
              variant="dark"
              size="lg"
              loading={remove.isPending}
              disabled={user.hasPassword && password === ''}
              data-cy="account-delete-confirm"
            >
              {t('account.delete.confirm')}
            </Button>
            <Button variant="ghost" size="lg" onClick={close} data-cy="account-delete-cancel">
              {t('account.delete.cancel')}
            </Button>
          </div>
        </form>
      </Modal>
    </section>
  );
}
