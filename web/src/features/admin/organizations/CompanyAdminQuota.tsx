import { useQueryClient } from '@tanstack/react-query';
import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useSetCompanyUserLimit } from '../../../api/generated/endpoints/admin/admin';
import type { CompanyAdminDto } from '../../../api/generated/model/companyAdminDto';
import { isApiError } from '../../../api/problem';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import { describeOrganizationError, invalidateOrganizations, parseUserLimit } from './organizationErrors';
import styles from './CompanyAdminQuota.module.css';

/** One company admin's seats: "used / limit", a "full" tag, and an inline editor for the SuperAdmin. The server decides; this only displays. */
export function CompanyAdminQuota({ organizationId, admin }: { organizationId: string; admin: CompanyAdminDto }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const save = useSetCompanyUserLimit();
  const [text, setText] = useState(String(admin.userLimit));
  const [error, setError] = useState<string | null>(null);
  const isDeleted = admin.deletedAt !== null;
  const parsed = parseUserLimit(text);
  const full = admin.usersCreated >= admin.userLimit;
  const belowUsed = parsed !== null && parsed < admin.usersCreated;

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (parsed === null) {
      setError(t(text.trim() === '' ? 'admin.organizations.admins.userLimit.required' : 'admin.organizations.admins.userLimit.invalid'));
      return;
    }
    setError(null);
    save.mutate(
      { id: organizationId, userId: admin.userId, data: { userLimit: parsed } },
      {
        onSuccess: (updated) => {
          setText(String(updated.userLimit));
          toast.show({
            message: t('admin.organizations.admins.userLimit.saved', { email: admin.email }),
            tone: 'success',
            'data-cy': 'org-ca-user-limit-saved-toast',
          });
          invalidateOrganizations(queryClient);
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.status === 409 && failure.problem.code === 'user-deleted') invalidateOrganizations(queryClient);
          setError(describeOrganizationError(t, failure));
        },
      },
    );
  };

  return (
    <div className={styles.quota} data-cy="org-ca-quota-region">
      <div className={styles.summary}>
        <span data-cy="org-ca-quota">{t('admin.organizations.admins.userLimit.used', { used: admin.usersCreated, limit: admin.userLimit })}</span>
        {full ? (
          <Tag tone="missing" data-cy="org-ca-quota-full">
            {t('admin.organizations.admins.userLimit.full')}
          </Tag>
        ) : null}
      </div>
      {isDeleted ? null : (
        <form className={styles.edit} onSubmit={submit} noValidate data-cy="org-ca-user-limit-form">
          <Input
            className={styles.input}
            label={t('admin.organizations.admins.userLimit.label')}
            type="number"
            inputMode="numeric"
            min={0}
            max={10000}
            step={1}
            value={text}
            onChange={(event) => {
              setText(event.target.value);
              setError(null);
            }}
            autoComplete="off"
            data-cy="org-ca-user-limit-input"
          />
          <Button type="submit" variant="outline" size="sm" loading={save.isPending} data-cy="org-ca-user-limit-save">
            {t('admin.organizations.admins.userLimit.save')}
          </Button>
        </form>
      )}
      {belowUsed && !isDeleted ? (
        <p className={styles.note} data-cy="org-ca-user-limit-below-used">
          {t('admin.organizations.admins.userLimit.belowUsed', { used: admin.usersCreated })}
        </p>
      ) : null}
      {error ? (
        <p className={styles.error} role="alert" data-cy="org-ca-user-limit-error">
          {error}
        </p>
      ) : null}
    </div>
  );
}
