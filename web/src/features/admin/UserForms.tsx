import { useQueryClient } from '@tanstack/react-query';
import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { getListUsersQueryKey, useChangeUserRole, useCreateUser } from '../../api/generated/endpoints/admin/admin';
import type { AdminUserDto } from '../../api/generated/model/adminUserDto';
import { ManagedRole } from '../../api/generated/model/managedRole';
import { RequestedPlan } from '../../api/generated/model/requestedPlan';
import { isApiError } from '../../api/problem';
import { EMAIL_PATTERN } from '../../lib/email';
import { ModalCancel } from '../../ui/Modal/ModalCancel';
import { useModalDirty } from '../../ui/Modal/modalContext';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { NewPasswordField } from '../auth/NewPasswordField';
import { passwordMeetsRules } from '../auth/passwordRules';
import { Select } from '../../ui/Select/Select';
import { useToast } from '../../ui/Toast/toastContext';
import { useCapabilities } from '../auth/session';
import { describeAdminError } from './adminErrors';
import { OptionalCountrySelect } from './OptionalCountrySelect';
import styles from './AdminUsers.module.css';

const MANAGED_ROLES = Object.values(ManagedRole);

/** The end of the chosen day (UTC) as an ISO instant, or null for an empty field. */
function expiryFromDate(date: string): string | null {
  return date === '' ? null : `${date}T23:59:59.000Z`;
}

function isFuture(iso: string): boolean {
  return new Date(iso).getTime() > Date.now();
}

function toManagedRole(level: string): ManagedRole {
  return MANAGED_ROLES.find((role) => role === level) ?? ManagedRole.user;
}

/** Pro and Premium are time-limited grants: they can carry an end date. */
function hasExpiry(role: ManagedRole): boolean {
  return role === ManagedRole.pro || role === ManagedRole.premium;
}

/** Admin accounts are given only by a SuperAdmin (`canManageAdmins`); the server refuses it otherwise. */
function roleOptions(t: TFunction, canManageAdmins: boolean) {
  return MANAGED_ROLES.filter((role) => canManageAdmins || role !== ManagedRole.admin).map((role) => ({
    value: role,
    label: t(`admin.users.role.${role}`),
  }));
}

/** The "yyyy-mm-dd" part of an ISO instant (for the date field), or an empty string. */
function datePart(iso: string | null): string {
  return iso === null ? '' : iso.slice(0, 10);
}

function today(): string {
  return new Date().toISOString().slice(0, 10);
}

interface CreateErrors {
  form?: string;
  email?: string;
  password?: string;
  displayName?: string;
  expires?: string;
}

/** Maps a failed create to field messages. Branches on the Problem Details code and error field, never on `title`. */
function describeCreateError(t: TFunction, error: unknown): CreateErrors {
  if (isApiError(error)) {
    if (error.status === 409 && error.problem.code === 'email-taken') return { email: t('admin.users.errors.emailTaken') };
    if (error.status === 400 && error.problem.errors) {
      const out: CreateErrors = {};
      for (const field of Object.keys(error.problem.errors)) {
        const key = field.toLowerCase();
        if (key.includes('email')) out.email = t('admin.users.errors.emailInvalid');
        else if (key.includes('password')) out.password = t('admin.users.errors.passwordWeak');
        else if (key.includes('proexpires')) out.expires = t('admin.users.errors.expiryPast');
        else if (key.includes('displayname')) out.displayName = t('admin.users.errors.displayNameInvalid');
      }
      if (Object.keys(out).length > 0) return out;
    }
  }
  return { form: describeAdminError(t, error) };
}

export interface CreateUserFormProps {
  onDone: () => void;
}

/** "Create user": e-mail, display name, role (User, Pro or Admin), the first password and an optional Pro expiry. */
export function CreateUserForm({ onDone }: CreateUserFormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const create = useCreateUser();
  const { canManageAdmins } = useCapabilities();
  const [email, setEmail] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [role, setRole] = useState<ManagedRole>(ManagedRole.user);
  const [password, setPassword] = useState('');
  const [expires, setExpires] = useState('');
  const [countryCode, setCountryCode] = useState('');
  const [errors, setErrors] = useState<CreateErrors>({});
  useModalDirty(email !== '' || displayName !== '' || password !== '' || expires !== '' || countryCode !== '' || role !== ManagedRole.user);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const next: CreateErrors = {};
    const trimmedEmail = email.trim();
    if (!EMAIL_PATTERN.test(trimmedEmail)) next.email = t('admin.users.errors.emailInvalid');
    if (password === '') next.password = t('admin.users.errors.passwordRequired');
    else if (!passwordMeetsRules(password)) next.password = t('admin.users.errors.passwordWeak');
    const expiresAt = hasExpiry(role) ? expiryFromDate(expires) : null;
    if (expiresAt !== null && !isFuture(expiresAt)) next.expires = t('admin.users.errors.expiryPast');
    setErrors(next);
    if (Object.keys(next).length > 0) return;

    create.mutate(
      {
        data: {
          email: trimmedEmail,
          displayName: displayName.trim() === '' ? null : displayName.trim(),
          role,
          password,
          proExpiresAt: expiresAt,
          ...(countryCode === '' ? {} : { countryCode }),
        },
      },
      {
        onSuccess: (user) => {
          toast.show({
            message: t('admin.users.created', { email: user.email }),
            tone: 'success',
            'data-cy': 'admin-users-created-toast',
          });
          void queryClient.invalidateQueries({ queryKey: [getListUsersQueryKey()[0]] });
          onDone();
        },
        onError: (error) => {
          setPassword('');
          setErrors(describeCreateError(t, error));
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="admin-users-create-form">
      <Input
        label={t('admin.users.email')}
        type="email"
        value={email}
        onChange={(event) => {
          setEmail(event.target.value);
        }}
        autoComplete="off"
        maxLength={256}
        {...(errors.email ? { error: errors.email } : {})}
        data-cy="admin-users-create-email"
      />
      <Input
        label={t('admin.users.displayName')}
        value={displayName}
        onChange={(event) => {
          setDisplayName(event.target.value);
        }}
        autoComplete="off"
        maxLength={100}
        {...(errors.displayName ? { error: errors.displayName } : {})}
        data-cy="admin-users-create-name"
      />
      <Select
        label={t('admin.users.roleLabel')}
        value={role}
        options={roleOptions(t, canManageAdmins)}
        onChange={(event) => {
          setRole(toManagedRole(event.target.value));
        }}
        data-cy="admin-users-create-role"
      />
      {hasExpiry(role) ? (
        <Input
          label={t('admin.users.expires')}
          type="date"
          min={today()}
          value={expires}
          onChange={(event) => {
            setExpires(event.target.value);
          }}
          hint={t('admin.users.expiresHint')}
          {...(errors.expires ? { error: errors.expires } : {})}
          data-cy="admin-users-create-expires"
        />
      ) : null}
      <OptionalCountrySelect value={countryCode} onChange={setCountryCode} data-cy="admin-users-create-country" />
      <NewPasswordField
        label={t('admin.users.password')}
        value={password}
        onChange={setPassword}
        {...(errors.password ? { error: errors.password } : {})}
        data-cy="admin-users-create-password"
      />
      {errors.form ? (
        <p className={styles.formError} role="alert" data-cy="admin-users-create-error">
          {errors.form}
        </p>
      ) : null}
      <div className={styles.formActions}>
        <ModalCancel size="md" onClose={onDone} data-cy="admin-users-create-cancel" />
        <Button type="submit" variant="primary" size="md" loading={create.isPending} data-cy="admin-users-create-submit">
          {t('admin.users.createSubmit')}
        </Button>
      </div>
    </form>
  );
}

export interface ChangeRoleFormProps {
  user: AdminUserDto;
  onDone: () => void;
}

/** "Change role": User, Pro, Premium (with an optional expiry) or, for a SuperAdmin, Admin. The account signs in again with the new role. */
export function ChangeRoleForm({ user, onDone }: ChangeRoleFormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const change = useChangeUserRole();
  const { canManageAdmins } = useCapabilities();
  // A company member's plan has no end date and the Admin role is not for them (the server refuses both).
  const isMember = user.organizationId !== null;
  const [role, setRole] = useState<ManagedRole>(toManagedRole(user.roleLevel));
  const [expires, setExpires] = useState(datePart(user.proExpiresAt));
  const [error, setError] = useState<{ expires?: string; form?: string }>({});
  useModalDirty(role !== toManagedRole(user.roleLevel) || expires !== datePart(user.proExpiresAt));

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const expiresAt = hasExpiry(role) && !isMember ? expiryFromDate(expires) : null;
    if (expiresAt !== null && !isFuture(expiresAt)) {
      setError({ expires: t('admin.users.errors.expiryPast') });
      return;
    }
    setError({});
    change.mutate(
      { id: user.id, data: { role, proExpiresAt: expiresAt } },
      {
        onSuccess: () => {
          toast.show({
            message: t('admin.users.roleChanged', { email: user.email }),
            tone: 'success',
            'data-cy': 'admin-users-changed-toast',
          });
          void queryClient.invalidateQueries({ queryKey: [getListUsersQueryKey()[0]] });
          onDone();
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.status === 400 && failure.problem.errors) {
            setError({ expires: t('admin.users.errors.expiryPast') });
          } else setError({ form: describeAdminError(t, failure) });
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="admin-users-role-form">
      <Select
        label={t('admin.users.newRole')}
        value={role}
        options={roleOptions(t, canManageAdmins && !isMember)}
        onChange={(event) => {
          setRole(toManagedRole(event.target.value));
        }}
        data-cy="admin-users-role-select"
      />
      {hasExpiry(role) && !isMember ? (
        <Input
          label={t('admin.users.expires')}
          type="date"
          min={today()}
          value={expires}
          onChange={(event) => {
            setExpires(event.target.value);
          }}
          hint={
            user.requestedPlan === RequestedPlan.none
              ? t('admin.users.expiresHint')
              : t(`admin.users.expiresDefault.${user.requestedPlan}`)
          }
          {...(error.expires ? { error: error.expires } : {})}
          data-cy="admin-users-role-expires"
        />
      ) : null}
      {error.form ? (
        <p className={styles.formError} role="alert" data-cy="admin-users-role-error">
          {error.form}
        </p>
      ) : null}
      <div className={styles.formActions}>
        <ModalCancel size="md" onClose={onDone} data-cy="admin-users-role-cancel" />
        <Button type="submit" variant="primary" size="md" loading={change.isPending} data-cy="admin-users-role-submit">
          {t('admin.users.roleSubmit')}
        </Button>
      </div>
    </form>
  );
}
