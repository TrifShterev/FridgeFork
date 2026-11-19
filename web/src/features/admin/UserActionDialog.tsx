import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type RefObject, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getListUsersQueryKey,
  useEraseUser,
  useRestoreUser,
  useSoftDeleteUser,
} from '../../api/generated/endpoints/admin/admin';
import type { AdminUserDto } from '../../api/generated/model/adminUserDto';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import { describeAdminError } from './adminErrors';
import styles from './AdminUsers.module.css';

export type UserAction = 'delete' | 'restore' | 'erase';

export interface UserActionDialogProps {
  /** The account the action is for; the dialog is open while this is set. */
  target: { action: UserAction; user: AdminUserDto } | null;
  onClose: () => void;
}

/** Confirmation for soft delete, restore and permanent erase. Erase asks for the account's e-mail first. */
export function UserActionDialog({ target, onClose }: UserActionDialogProps) {
  const { t } = useTranslation();
  const action = target?.action ?? 'delete';
  const email = target?.user.email ?? '';
  const cancelRef = useRef<HTMLButtonElement>(null);

  return (
    <Modal
      open={target !== null}
      onClose={onClose}
      title={t(`admin.users.${action}.title`, { email })}
      description={t(`admin.users.${action}.body`)}
      initialFocusRef={cancelRef}
      data-cy={`admin-users-${action}-dialog`}
    >
      {/* The form is keyed by account and action, so its typed text and error never leak into the next dialog. */}
      {target ? <ActionForm key={`${target.action}:${target.user.id}`} action={target.action} user={target.user} cancelRef={cancelRef} onClose={onClose} /> : null}
    </Modal>
  );
}

interface ActionFormProps {
  action: UserAction;
  user: AdminUserDto;
  cancelRef: RefObject<HTMLButtonElement | null>;
  onClose: () => void;
}

function ActionForm({ action, user, cancelRef, onClose }: ActionFormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const softDelete = useSoftDeleteUser();
  const restore = useRestoreUser();
  const erase = useEraseUser();
  const [typed, setTyped] = useState('');
  const [error, setError] = useState<string | null>(null);

  const mutation = action === 'delete' ? softDelete : action === 'restore' ? restore : erase;
  const confirmed = action !== 'erase' || typed.trim().toLowerCase() === user.email.toLowerCase();

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (!confirmed) return;
    setError(null);
    mutation.mutate(
      { id: user.id },
      {
        onSuccess: () => {
          toast.show({
            message: t(`admin.users.${action}.done`, { email: user.email }),
            tone: 'success',
            'data-cy': `admin-users-${action}-toast`,
          });
          void queryClient.invalidateQueries({ queryKey: [getListUsersQueryKey()[0]] });
          onClose();
        },
        onError: (failure) => {
          setError(describeAdminError(t, failure));
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy={`admin-users-${action}-form`}>
      {action === 'erase' ? (
        <Input
          label={t('admin.users.erase.typeEmail')}
          value={typed}
          onChange={(event) => {
            setTyped(event.target.value);
          }}
          autoComplete="off"
          maxLength={256}
          hint={user.email}
          data-cy="admin-users-erase-confirm-input"
        />
      ) : null}
      {error ? (
        <p className={styles.formError} role="alert" data-cy="admin-users-action-error">
          {error}
        </p>
      ) : null}
      <div className={styles.formActions}>
        <Button ref={cancelRef} variant="ghost" size="md" onClick={onClose} data-cy={`admin-users-${action}-cancel`}>
          {t('common.cancel')}
        </Button>
        <Button
          type="submit"
          variant={action === 'restore' ? 'dark' : 'danger'}
          size="md"
          loading={mutation.isPending}
          disabled={!confirmed}
          data-cy={`admin-users-${action}-confirm`}
        >
          {t(`admin.users.${action}.confirm`)}
        </Button>
      </div>
    </form>
  );
}
