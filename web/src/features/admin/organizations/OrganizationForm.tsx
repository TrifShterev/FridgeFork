import { useQueryClient } from '@tanstack/react-query';
import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useCreateOrganization, useUpdateOrganization } from '../../../api/generated/endpoints/admin/admin';
import type { OrganizationDetailDto } from '../../../api/generated/model/organizationDetailDto';
import { isApiError } from '../../../api/problem';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { ModalCancel } from '../../../ui/Modal/ModalCancel';
import { useModalDirty } from '../../../ui/Modal/modalContext';
import { Select } from '../../../ui/Select/Select';
import { useToast } from '../../../ui/Toast/toastContext';
import { countryOptions } from '../../auth/signup/countries';
import styles from '../AdminUsers.module.css';
import { describeOrganizationError, invalidateOrganizations } from './organizationErrors';

export interface OrganizationFormProps {
  /** The organization being edited; without it the form creates one. */
  organization?: OrganizationDetailDto;
  /** Called after a save, with the saved organization. */
  onDone: (saved?: OrganizationDetailDto) => void;
  /** Called to close without saving (the modal's cancel). */
  onCancel?: () => void;
}

interface FieldErrors {
  form?: string;
  name?: string;
  registryId?: string;
  vatNumber?: string;
}

/**
 * Create or edit an organization: name, official registry ID (EIK, VAT or Y-tunnus), an optional country and an optional
 * EU VAT number. PUT replaces everything, so the VAT number is always sent: leaving it out would remove the stored one.
 */
export function OrganizationForm({ organization, onDone, onCancel }: OrganizationFormProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const create = useCreateOrganization();
  const update = useUpdateOrganization();
  const [name, setName] = useState(organization?.name ?? '');
  const [registryId, setRegistryId] = useState(organization?.registryId ?? '');
  const [country, setCountry] = useState(organization?.countryCode ?? '');
  const [vatNumber, setVatNumber] = useState(organization?.vatNumber ?? '');
  const [errors, setErrors] = useState<FieldErrors>({});
  useModalDirty(
    name !== (organization?.name ?? '') ||
      registryId !== (organization?.registryId ?? '') ||
      country !== (organization?.countryCode ?? '') ||
      vatNumber !== (organization?.vatNumber ?? ''),
  );
  const pending = create.isPending || update.isPending;

  // The first option is "no country" (optional field), not a disabled placeholder.
  const options = countryOptions(lang, t('admin.organizations.noCountry')).map((option, index) =>
    index === 0 ? { ...option, disabled: false } : option,
  );

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const next: FieldErrors = {};
    if (name.trim() === '') next.name = t('admin.organizations.errors.nameRequired');
    if (registryId.trim() === '') next.registryId = t('admin.organizations.errors.registryRequired');
    setErrors(next);
    if (Object.keys(next).length > 0) return;

    const data = { name: name.trim(), registryId: registryId.trim(), countryCode: country === '' ? null : country, vatNumber: vatNumber.trim() === '' ? null : vatNumber.trim() };
    const handlers = {
      onSuccess: (saved: OrganizationDetailDto) => {
        toast.show({
          message: t(organization ? 'admin.organizations.updated' : 'admin.organizations.created'),
          tone: 'success',
          'data-cy': 'admin-org-saved-toast',
        });
        // The server normalizes the number (upper case, no spaces or dots): show what it kept.
        setVatNumber(saved.vatNumber ?? '');
        invalidateOrganizations(queryClient);
        onDone(saved);
      },
      onError: (failure: unknown) => {
        if (isApiError(failure) && failure.status === 409 && failure.problem.code === 'registry-id-taken') {
          setErrors({ registryId: t('admin.organizations.errors.registry-id-taken') });
        } else if (isApiError(failure) && failure.status === 400 && failure.problem.errors) {
          const out: FieldErrors = {};
          for (const [field, messages] of Object.entries(failure.problem.errors)) {
            const key = field.toLowerCase();
            // The server's message is in the request language and says what is wrong (with an example).
            if (key.includes('vat')) out.vatNumber = messages.join(' ');
            else if (key.includes('registry')) out.registryId = t('admin.organizations.errors.registryInvalid');
            else if (key.includes('name')) out.name = t('admin.organizations.errors.nameInvalid');
          }
          setErrors(Object.keys(out).length > 0 ? out : { form: describeOrganizationError(t, failure) });
        } else if (isApiError(failure) && (failure.status === 502 || failure.problem.code === 'payment-provider-error')) {
          setErrors({ form: t('admin.organizations.errors.paymentProvider') });
        } else setErrors({ form: describeOrganizationError(t, failure) });
      },
    };
    if (organization) update.mutate({ id: organization.id, data }, handlers);
    else create.mutate({ data }, handlers);
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="admin-org-form">
      <Input
        label={t('admin.organizations.name')}
        value={name}
        onChange={(event) => {
          setName(event.target.value);
        }}
        autoComplete="off"
        maxLength={200}
        {...(errors.name ? { error: errors.name } : {})}
        data-cy="admin-org-name"
      />
      <Input
        label={t('admin.organizations.registryId')}
        value={registryId}
        onChange={(event) => {
          setRegistryId(event.target.value);
        }}
        autoComplete="off"
        maxLength={64}
        hint={t('admin.organizations.registryHelp')}
        {...(errors.registryId ? { error: errors.registryId } : {})}
        data-cy="admin-org-registry-id"
      />
      <Select
        label={t('admin.organizations.country')}
        value={country}
        options={options}
        onChange={(event) => {
          setCountry(event.target.value);
        }}
        data-cy="admin-org-country"
      />
      <Input
        label={t('admin.organizations.vatNumber')}
        value={vatNumber}
        onChange={(event) => {
          setVatNumber(event.target.value);
        }}
        autoComplete="off"
        autoCapitalize="characters"
        spellCheck={false}
        maxLength={32}
        hint={t('admin.organizations.vatHelp')}
        {...(errors.vatNumber ? { error: errors.vatNumber } : {})}
        data-cy="admin-org-vat-number"
        hintDataCy="admin-org-vat-help"
      />
      {errors.form ? (
        <p className={styles.formError} role="alert" data-cy="admin-org-error">
          {errors.form}
        </p>
      ) : null}
      <div className={styles.formActions}>
        {onCancel ? <ModalCancel size="md" onClose={onCancel} data-cy="admin-org-cancel" /> : null}
        <Button type="submit" variant="primary" size="md" loading={pending} data-cy="admin-org-submit">
          {t('admin.organizations.submit')}
        </Button>
      </div>
    </form>
  );
}
