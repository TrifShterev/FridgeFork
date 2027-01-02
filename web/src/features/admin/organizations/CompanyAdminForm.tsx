import { useQueryClient } from '@tanstack/react-query';
import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { useCreateCompanyAdmin } from '../../../api/generated/endpoints/admin/admin';
import { isApiError } from '../../../api/problem';
import { EMAIL_PATTERN } from '../../../lib/email';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { ModalCancel } from '../../../ui/Modal/ModalCancel';
import { useModalDirty } from '../../../ui/Modal/modalContext';
import { useToast } from '../../../ui/Toast/toastContext';
import { NewPasswordField } from '../../auth/NewPasswordField';
import { passwordMeetsRules } from '../../auth/passwordRules';
import { OptionalCountrySelect } from '../OptionalCountrySelect';
import styles from '../AdminUsers.module.css';
import { describeOrganizationError, invalidateOrganizations, parseUserLimit } from './organizationErrors';

export interface CompanyAdminFormProps {
  organizationId: string;
  onDone: () => void;
}

interface Errors {
  form?: string;
  email?: string;
  password?: string;
  displayName?: string;
  userLimit?: string;
}

function describeError(t: TFunction, error: unknown): Errors {
  if (isApiError(error)) {
    if (error.status === 409 && error.problem.code === 'email-taken') return { email: t('admin.organizations.admins.emailTaken') };
    if (error.status === 400 && error.problem.errors) {
      const out: Errors = {};
      for (const field of Object.keys(error.problem.errors)) {
        const key = field.toLowerCase();
        if (key.includes('email')) out.email = t('admin.users.errors.emailInvalid');
        else if (key.includes('password')) out.password = t('admin.users.errors.passwordWeak');
        else if (key.includes('displayname')) out.displayName = t('admin.users.errors.displayNameInvalid');
        else if (key.includes('userlimit')) out.userLimit = t('admin.organizations.admins.userLimit.invalid');
      }
      if (Object.keys(out).length > 0) return out;
    }
  }
  return { form: describeOrganizationError(t, error) };
}

/** "Add an Owner": e-mail, display name and the first password. The account gets Premium limits and the company tools. */
export function CompanyAdminForm({ organizationId, onDone }: CompanyAdminFormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const create = useCreateCompanyAdmin();
  const [email, setEmail] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [password, setPassword] = useState('');
  const [userLimit, setUserLimit] = useState('');
  const [countryCode, setCountryCode] = useState('');
  const [errors, setErrors] = useState<Errors>({});
  useModalDirty(email !== '' || displayName !== '' || password !== '' || userLimit !== '' || countryCode !== '');

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const next: Errors = {};
    const trimmed = email.trim();
    if (!EMAIL_PATTERN.test(trimmed)) next.email = t('admin.users.errors.emailInvalid');
    if (password === '') next.password = t('admin.users.errors.passwordRequired');
    else if (!passwordMeetsRules(password)) next.password = t('admin.users.errors.passwordWeak');
    const limit = parseUserLimit(userLimit);
    if (limit === null) {
      next.userLimit = t(
        userLimit.trim() === '' ? 'admin.organizations.admins.userLimit.required' : 'admin.organizations.admins.userLimit.invalid',
      );
    }
    setErrors(next);
    if (Object.keys(next).length > 0 || limit === null) return;

    create.mutate(
      { id: organizationId, data: { email: trimmed, displayName: displayName.trim() === '' ? null : displayName.trim(), password, userLimit: limit, ...(countryCode === '' ? {} : { countryCode }) } },
      {
        onSuccess: (user) => {
          toast.show({
            message: t('admin.organizations.admins.created', { email: user.email }),
            tone: 'success',
            'data-cy': 'admin-org-admin-created-toast',
          });
          invalidateOrganizations(queryClient);
          onDone();
        },
        onError: (failure) => {
          setPassword('');
          setErrors(describeError(t, failure));
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="admin-org-admin-form">
      <Input
        label={t('admin.organizations.admins.email')}
        type="email"
        value={email}
        onChange={(event) => {
          setEmail(event.target.value);
        }}
        autoComplete="off"
        maxLength={256}
        {...(errors.email ? { error: errors.email } : {})}
        data-cy="admin-org-admin-email"
      />
      <Input
        label={t('admin.organizations.admins.displayName')}
        value={displayName}
        onChange={(event) => {
          setDisplayName(event.target.value);
        }}
        autoComplete="off"
        maxLength={100}
        {...(errors.displayName ? { error: errors.displayName } : {})}
        data-cy="admin-org-admin-name"
      />
      <OptionalCountrySelect value={countryCode} onChange={setCountryCode} data-cy="admin-org-admin-country" />
      <NewPasswordField
        label={t('admin.organizations.admins.password')}
        value={password}
        onChange={setPassword}
        {...(errors.password ? { error: errors.password } : {})}
        data-cy="admin-org-admin-password"
      />
      <Input
        label={t('admin.organizations.admins.userLimit.label')}
        type="number"
        inputMode="numeric"
        min={0}
        max={10000}
        step={1}
        value={userLimit}
        onChange={(event) => {
          setUserLimit(event.target.value);
        }}
        autoComplete="off"
        hint={t('admin.organizations.admins.userLimit.hint')}
        {...(errors.userLimit ? { error: errors.userLimit } : {})}
        data-cy="org-company-admin-user-limit"
      />
      {errors.form ? (
        <p className={styles.formError} role="alert" data-cy="admin-org-admin-error">
          {errors.form}
        </p>
      ) : null}
      <div className={styles.formActions}>
        <ModalCancel size="md" onClose={onDone} data-cy="admin-org-admin-cancel" />
        <Button type="submit" variant="primary" size="md" loading={create.isPending} data-cy="admin-org-admin-submit">
          {t('admin.organizations.admins.submit')}
        </Button>
      </div>
    </form>
  );
}
