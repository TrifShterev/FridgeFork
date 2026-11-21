import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type SubmitEventHandler } from 'react';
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
import { PasswordInput } from '../auth/PasswordInput';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import { isAdminUser } from '../auth/session';
import styles from './Account.module.css';

/** What deleting the account removes (keys under `account.delete.lose`). */
const LOST_ITEMS = ['recipes', 'menus', 'cookbooks', 'planner', 'shoppingList', 'fridges', 'ownRecipes', 'plan'] as const;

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

/**
 * "Delete account" with a confirm dialog that says what is lost. An account with a password types it; a social-login
 * account without one types a confirmation word instead. Hidden for Admin and above.
 */
export function DeleteAccountSection({ user }: DeleteAccountSectionProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [open, setOpen] = useState(false);
  const cancelRef = useRef<HTMLButtonElement>(null);
  const [password, setPassword] = useState('');
  const [word, setWord] = useState('');
  const [error, setError] = useState<string | null>(null);
  // A wrong password belongs to the field (aria-invalid + described by); every other failure is a general alert.
  const [passwordError, setPasswordError] = useState<string | null>(null);
  const remove = useDeleteMyAccount();

  if (isAdminUser(user)) return null;

  const confirmWord = t('account.delete.confirmWord');
  const wordOk = user.hasPassword || word.trim().toLocaleLowerCase(lang) === confirmWord.toLocaleLowerCase(lang);

  const close = () => {
    setOpen(false);
    setPassword('');
    setWord('');
    setError(null);
    setPasswordError(null);
  };

  const confirm = () => {
    if (user.hasPassword && password === '') return;
    if (!wordOk) return;
    setError(null);
    setPasswordError(null);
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
          const message = describeDeleteFailure(t, failure);
          if (isApiError(failure) && (failure.kind === 'wrong-password' || failure.problem.code === 'wrong-password')) {
            setPasswordError(message);
          } else setError(message);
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
        initialFocusRef={cancelRef}
        data-cy="account-delete-dialog"
      >
        <p className={styles.deleteLoseTitle}>{t('account.delete.loseTitle')}</p>
        <ul className={styles.deleteLose} data-cy="account-delete-loses">
          {LOST_ITEMS.map((key) => (
            <li key={key}>{t(`account.delete.lose.${key}`)}</li>
          ))}
        </ul>
        <form onSubmit={submit} noValidate>
          {user.hasPassword ? (
            <PasswordInput
              label={t('account.delete.passwordLabel')}
              hint={t('account.delete.passwordHint')}
              value={password}
              onChange={(event) => {
                setPassword(event.target.value);
              }}
              autoComplete="current-password"
              required
              {...(passwordError ? { error: passwordError } : {})}
              data-cy="account-delete-password"
            />
          ) : (
            <Input
              label={t('account.delete.wordLabel', { word: confirmWord })}
              hint={t('account.delete.wordHint')}
              value={word}
              onChange={(event) => {
                setWord(event.target.value);
              }}
              autoComplete="off"
              autoCapitalize="off"
              spellCheck={false}
              required
              data-cy="account-delete-word"
            />
          )}
          {error ? (
            <p className={styles.status} role="alert" data-cy="account-delete-error">
              {error}
            </p>
          ) : null}
          <div className={styles.actions}>
            <Button
              type="submit"
              variant="danger"
              size="lg"
              loading={remove.isPending}
              disabled={(user.hasPassword && password === '') || !wordOk}
              data-cy="account-delete-confirm"
            >
              {t('account.delete.confirm')}
            </Button>
            <Button ref={cancelRef} variant="ghost" size="lg" onClick={close} data-cy="account-delete-cancel">
              {t('account.delete.cancel')}
            </Button>
          </div>
        </form>
      </Modal>
    </section>
  );
}
