import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type RefObject, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import {
  useChangeCompanyUserPlan,
  useCreateCompanyUser,
  useSoftDeleteCompanyUser,
} from '../../api/generated/endpoints/company/company';
import type { CompanyUserDto } from '../../api/generated/model/companyUserDto';
import { CompanyPlan } from '../../api/generated/model/companyPlan';
import { isApiError } from '../../api/problem';
import { EMAIL_PATTERN } from '../../lib/email';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { ModalCancel } from '../../ui/Modal/ModalCancel';
import { useModalDirty } from '../../ui/Modal/modalContext';
import { Select } from '../../ui/Select/Select';
import { useToast } from '../../ui/Toast/toastContext';
import { NewPasswordField } from '../auth/NewPasswordField';
import { OptionalCountrySelect } from '../admin/OptionalCountrySelect';
import { passwordMeetsRules } from '../auth/passwordRules';
import styles from '../admin/AdminUsers.module.css';
import { describeCompanyError, invalidateCompany } from './companyErrors';
import { COMPANY_PLANS, planOf } from './companyPlan';

function planOptions(t: TFunction) {
  return COMPANY_PLANS.map((plan) => ({ value: plan, label: t(`company.plan.${plan}`) }));
}

function toPlan(value: string): CompanyPlan {
  return COMPANY_PLANS.find((plan) => plan === value) ?? CompanyPlan.user;
}

interface CreateErrors {
  form?: string;
  email?: string;
  password?: string;
  displayName?: string;
}

function describeCreateError(t: TFunction, error: unknown): CreateErrors {
  if (isApiError(error)) {
    if (error.status === 409 && error.problem.code === 'email-taken') return { email: t('company.errors.email-taken') };
    if (error.status === 409 && error.problem.code === 'company-user-limit-reached') {
      return { form: t('company.errors.company-user-limit-reached', { limit: error.problem.limit ?? 0, used: error.problem.used ?? 0 }) };
    }
    if (error.status === 400 && error.problem.errors) {
      const out: CreateErrors = {};
      for (const field of Object.keys(error.problem.errors)) {
        const key = field.toLowerCase();
        if (key.includes('email')) out.email = t('company.create.errors.emailInvalid');
        else if (key.includes('password')) out.password = t('company.create.errors.passwordWeak');
        else if (key.includes('displayname')) out.displayName = t('company.create.errors.displayNameInvalid');
      }
      if (Object.keys(out).length > 0) return out;
    }
  }
  return { form: describeCompanyError(t, error) };
}

export interface CreateCompanyUserFormProps {
  onDone: () => void;
}

/** "Create a user" in the company: e-mail, display name, plan (User, Pro or Premium; no end date) and the first password. */
export function CreateCompanyUserForm({ onDone }: CreateCompanyUserFormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const create = useCreateCompanyUser();
  const [email, setEmail] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [plan, setPlan] = useState<CompanyPlan>(CompanyPlan.user);
  const [password, setPassword] = useState('');
  const [countryCode, setCountryCode] = useState('');
  const [errors, setErrors] = useState<CreateErrors>({});
  useModalDirty(email !== '' || displayName !== '' || password !== '' || countryCode !== '' || plan !== CompanyPlan.user);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const next: CreateErrors = {};
    const trimmedEmail = email.trim();
    if (!EMAIL_PATTERN.test(trimmedEmail)) next.email = t('company.create.errors.emailInvalid');
    if (password === '') next.password = t('company.create.errors.passwordRequired');
    else if (!passwordMeetsRules(password)) next.password = t('company.create.errors.passwordWeak');
    setErrors(next);
    if (Object.keys(next).length > 0) return;

    create.mutate(
      { data: { email: trimmedEmail, displayName: displayName.trim() === '' ? null : displayName.trim(), plan, password, ...(countryCode === '' ? {} : { countryCode }) } },
      {
        onSuccess: () => {
          toast.show({ message: t('company.create.created'), tone: 'success', 'data-cy': 'company-users-created-toast' });
          invalidateCompany(queryClient);
          onDone();
        },
        onError: (error) => {
          setPassword('');
          setErrors(describeCreateError(t, error));
          // The seat count changed on the server: refresh the quota and the list.
          if (isApiError(error) && error.problem.code === 'company-user-limit-reached') invalidateCompany(queryClient);
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="company-users-create-form">
      <Input
        label={t('company.create.email')}
        type="email"
        value={email}
        onChange={(event) => {
          setEmail(event.target.value);
        }}
        autoComplete="off"
        maxLength={256}
        {...(errors.email ? { error: errors.email } : {})}
        data-cy="company-users-create-email"
      />
      <Input
        label={t('company.create.displayName')}
        value={displayName}
        onChange={(event) => {
          setDisplayName(event.target.value);
        }}
        autoComplete="off"
        maxLength={100}
        {...(errors.displayName ? { error: errors.displayName } : {})}
        data-cy="company-users-create-name"
      />
      <Select
        label={t('company.create.plan')}
        value={plan}
        options={planOptions(t)}
        onChange={(event) => {
          setPlan(toPlan(event.target.value));
        }}
        data-cy="company-users-create-plan"
      />
      <OptionalCountrySelect value={countryCode} onChange={setCountryCode} data-cy="company-users-create-country" />
      <NewPasswordField
        label={t('company.create.password')}
        value={password}
        onChange={setPassword}
        {...(errors.password ? { error: errors.password } : {})}
        data-cy="company-users-create-password"
      />
      {errors.form ? (
        <p className={styles.formError} role="alert" data-cy="company-users-create-error">
          {errors.form}
        </p>
      ) : null}
      <div className={styles.formActions}>
        <ModalCancel size="md" onClose={onDone} data-cy="company-users-create-cancel" />
        <Button type="submit" variant="primary" size="md" loading={create.isPending} data-cy="company-users-create-submit">
          {t('company.create.submit')}
        </Button>
      </div>
    </form>
  );
}

export interface ChangeCompanyPlanFormProps {
  user: CompanyUserDto;
  onDone: () => void;
}

/** "Change plan": User, Pro or Premium, with no end date. The member signs in again to get the new plan. */
export function ChangeCompanyPlanForm({ user, onDone }: ChangeCompanyPlanFormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const change = useChangeCompanyUserPlan();
  const [plan, setPlan] = useState<CompanyPlan>(planOf(user));
  const [error, setError] = useState<string | null>(null);
  useModalDirty(plan !== planOf(user));

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    setError(null);
    change.mutate(
      { userId: user.id, data: { plan } },
      {
        onSuccess: () => {
          toast.show({ message: t('company.changePlan.done'), tone: 'success', 'data-cy': 'company-users-plan-toast' });
          invalidateCompany(queryClient);
          onDone();
        },
        onError: (failure) => {
          setError(describeCompanyError(t, failure));
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="company-users-plan-form">
      <Select
        label={t('company.changePlan.label')}
        value={plan}
        options={planOptions(t)}
        onChange={(event) => {
          setPlan(toPlan(event.target.value));
        }}
        data-cy="company-users-plan-select"
      />
      {error ? (
        <p className={styles.formError} role="alert" data-cy="company-users-plan-error">
          {error}
        </p>
      ) : null}
      <div className={styles.formActions}>
        <ModalCancel size="md" onClose={onDone} data-cy="company-users-plan-cancel" />
        <Button type="submit" variant="primary" size="md" loading={change.isPending} data-cy="company-users-plan-submit">
          {t('company.changePlan.submit')}
        </Button>
      </div>
    </form>
  );
}

export interface DeleteCompanyUserDialogProps {
  /** The member to delete; the dialog is open while this is set. */
  user: CompanyUserDto | null;
  onClose: () => void;
  /** Called after the member was deleted (the detail page leaves the member's page). */
  onDeleted?: () => void;
}

/** Confirmation for soft-deleting a member. Restoring stays with FridgeFork staff. */
export function DeleteCompanyUserDialog({ user, onClose, onDeleted }: DeleteCompanyUserDialogProps) {
  const { t } = useTranslation();
  const cancelRef = useRef<HTMLButtonElement>(null);
  const name = user ? (user.displayName ?? user.email) : '';
  return (
    <Modal
      open={user !== null}
      onClose={onClose}
      title={t('company.delete.title')}
      description={t('company.delete.body', { name })}
      initialFocusRef={cancelRef}
      data-cy="company-users-delete-dialog"
    >
      {user ? <DeleteForm key={user.id} user={user} cancelRef={cancelRef} onClose={onClose} onDeleted={onDeleted} /> : null}
    </Modal>
  );
}

interface DeleteFormProps {
  user: CompanyUserDto;
  cancelRef: RefObject<HTMLButtonElement | null>;
  onClose: () => void;
  onDeleted: (() => void) | undefined;
}

function DeleteForm({ user, cancelRef, onClose, onDeleted }: DeleteFormProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const remove = useSoftDeleteCompanyUser();
  const [error, setError] = useState<string | null>(null);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    setError(null);
    remove.mutate(
      { userId: user.id },
      {
        onSuccess: () => {
          toast.show({ message: t('company.delete.done'), tone: 'success', 'data-cy': 'company-users-delete-toast' });
          invalidateCompany(queryClient);
          onClose();
          onDeleted?.();
        },
        onError: (failure) => {
          setError(describeCompanyError(t, failure));
        },
      },
    );
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="company-users-delete-form">
      {error ? (
        <p className={styles.formError} role="alert" data-cy="company-users-delete-error">
          {error}
        </p>
      ) : null}
      <div className={styles.formActions}>
        <Button ref={cancelRef} variant="ghost" size="md" onClick={onClose} data-cy="company-users-delete-cancel">
          {t('company.delete.cancel')}
        </Button>
        <Button type="submit" variant="danger" size="md" loading={remove.isPending} data-cy="company-users-delete-confirm">
          {t('company.delete.confirm')}
        </Button>
      </div>
    </form>
  );
}
