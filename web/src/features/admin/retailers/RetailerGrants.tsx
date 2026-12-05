import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetAdminRetailerQueryKey,
  getListAdminRetailersQueryKey,
  getListRetailerGrantsQueryKey,
  useAddRetailerGrant,
  useListRetailerOrganizationOptions,
  useListRetailerGrants,
  useRevokeRetailerGrant,
} from '../../../api/generated/endpoints/admin/admin';
import type { AddRetailerGrantRequest } from '../../../api/generated/model/addRetailerGrantRequest';
import type { RetailerGrantDto } from '../../../api/generated/model/retailerGrantDto';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { formatDate } from '../../../ui/format';
import { TrashIcon } from '../../../ui/Icon/icons';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import adminStyles from '../Admin.module.css';
import userStyles from '../AdminUsers.module.css';
import { describeRetailerError } from './retailerErrors';
import styles from './Retailers.module.css';

const MAX_NOTE = 200;
const MAX_EMAIL = 254;
type Target = 'email' | 'organization';

/** Who may see a restricted shop: direct grants to a user (by e-mail) or to a whole organization, each with an optional note. */
export function RetailerGrants({ retailerId }: { retailerId: string }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [target, setTarget] = useState<Target>('email');
  const grants = useListRetailerGrants(retailerId);
  const [orgSearch, setOrgSearch] = useState('');
  const debouncedOrgSearch = useDebouncedValue(orgSearch.trim(), 300);
  const organizations = useListRetailerOrganizationOptions(
    { q: debouncedOrgSearch === '' ? undefined : debouncedOrgSearch, limit: 20 },
    { query: { enabled: target === 'organization', staleTime: 30_000 } },
  );
  const add = useAddRetailerGrant();
  const revoke = useRevokeRetailerGrant();
  const cancelRef = useRef<HTMLButtonElement>(null);
  const [email, setEmail] = useState('');
  const [organizationId, setOrganizationId] = useState('');
  const [pickedInactive, setPickedInactive] = useState(false);
  const [note, setNote] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [revoking, setRevoking] = useState<RetailerGrantDto | null>(null);

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: getListRetailerGrantsQueryKey(retailerId) });
    void queryClient.invalidateQueries({ queryKey: getListAdminRetailersQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getGetAdminRetailerQueryKey(retailerId) });
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    setError(null);
    if (target === 'email' && !/^\S+@\S+\.\S+$/.test(email.trim())) {
      setError(t('admin.retailers.grants.errors.email'));
      return;
    }
    if (target === 'organization' && organizationId === '') {
      setError(t('admin.retailers.grants.errors.organization'));
      return;
    }
    const data: AddRetailerGrantRequest = {
      userEmail: target === 'email' ? email.trim() : null,
      userId: null,
      organizationId: target === 'organization' ? organizationId : null,
      note: note.trim() === '' ? null : note.trim(),
    };
    add.mutate(
      { id: retailerId, data },
      {
        onSuccess: () => {
          toast.show({ message: t('admin.retailers.grants.added'), tone: 'success', 'data-cy': 'admin-retailers-grant-added-toast' });
          setEmail('');
          setOrganizationId('');
          setPickedInactive(false);
          setNote('');
          refresh();
        },
        onError: (failure) => {
          setError(describeRetailerError(t, failure));
        },
      },
    );
  };

  const confirmRevoke = () => {
    if (revoking === null) return;
    revoke.mutate(
      { id: retailerId, grantId: revoking.id },
      {
        onSuccess: () => {
          toast.show({ message: t('admin.retailers.grants.revoked'), tone: 'success', 'data-cy': 'admin-retailers-grant-revoked-toast' });
          setRevoking(null);
          refresh();
        },
        onError: (failure) => {
          setRevoking(null);
          setError(describeRetailerError(t, failure));
        },
      },
    );
  };

  let list;
  if (grants.isPending) {
    list = (
      <SkeletonGroup label={t('common.loading')} className={adminStyles.listSkeleton} data-cy="admin-retailers-grants-loading">
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (grants.isError) {
    list = (
      <QueryErrorView
        error={grants.error}
        onRetry={() => {
          void grants.refetch();
        }}
      />
    );
  } else if (grants.data.items.length === 0) {
    list = (
      <p className={adminStyles.empty} data-cy="admin-retailers-grants-empty">
        {t('admin.retailers.grants.empty')}
      </p>
    );
  } else {
    list = (
      <ul className={adminStyles.rows} data-cy="admin-retailers-grants-list">
        {grants.data.items.map((grant) => (
          <li key={grant.id} className={styles.grantRow} data-cy="admin-retailers-grant-row">
            <div className={adminStyles.rowMain}>
              <span className={adminStyles.rowTitle} data-cy="admin-retailers-grant-target">
                {grant.organizationName ?? grant.userEmail ?? grant.userId ?? grant.organizationId}
              </span>
              <p className={adminStyles.rowMeta}>
                {t('admin.retailers.grants.grantedOn', { date: formatDate(lang, grant.grantedAt) })}
                {grant.note ? ` · ${grant.note}` : ''}
              </p>
            </div>
            <Tag tone="neutral" data-cy="admin-retailers-grant-kind">
              {t(grant.organizationId === null ? 'admin.retailers.grants.kindUser' : 'admin.retailers.grants.kindOrganization')}
            </Tag>
            <Button
              variant="ghost"
              size="sm"
              iconStart={<TrashIcon size={16} />}
              onClick={() => {
                setRevoking(grant);
              }}
              data-cy="admin-retailers-grant-revoke"
            >
              {t('admin.retailers.grants.revoke')}
            </Button>
          </li>
        ))}
      </ul>
    );
  }

  const organizationOptions = [
    { value: '', label: t('admin.retailers.grants.chooseOrganization'), disabled: true },
    ...(organizations.data?.items ?? []).map((item) => ({
      value: item.id,
      label: item.isActive ? item.name : `${item.name} (${t('admin.retailers.grants.deactivated')})`,
    })),
  ];

  return (
    <div className={adminStyles.page} data-cy="admin-retailers-grants">
      <p className={adminStyles.lead}>{t('admin.retailers.grants.lead')}</p>
      <form className={styles.grantForm} onSubmit={submit} noValidate data-cy="admin-retailers-grant-form">
        <Select
          label={t('admin.retailers.grants.target')}
          value={target}
          options={[
            { value: 'email', label: t('admin.retailers.grants.byEmail') },
            { value: 'organization', label: t('admin.retailers.grants.byOrganization') },
          ]}
          onChange={(event) => {
            setTarget(event.target.value === 'organization' ? 'organization' : 'email');
            setError(null);
          }}
          data-cy="admin-retailers-grant-target-type"
        />
        {target === 'email' ? (
          <Input
            label={t('admin.retailers.grants.email')}
            type="email"
            value={email}
            maxLength={MAX_EMAIL}
            autoComplete="off"
            onChange={(event) => {
              setEmail(event.target.value);
            }}
            data-cy="admin-retailers-grant-email"
          />
        ) : (
          <>
            <Input
              label={t('admin.retailers.grants.organizationSearch')}
              type="search"
              value={orgSearch}
              maxLength={100}
              autoComplete="off"
              onChange={(event) => {
                setOrgSearch(event.target.value);
              }}
              data-cy="admin-retailers-grant-organization-search"
            />
            <Select
              label={t('admin.retailers.grants.organization')}
              value={organizationId}
              options={organizationOptions}
              onChange={(event) => {
                const picked = organizations.data?.items.find((item) => item.id === event.target.value);
                setOrganizationId(event.target.value);
                setPickedInactive(picked ? !picked.isActive : false);
              }}
              data-cy="admin-retailers-grant-organization"
            />
            {pickedInactive ? (
              <p className={userStyles.formError} role="status" data-cy="admin-retailers-grant-organization-inactive">
                {t('admin.retailers.grants.deactivatedNote')}
              </p>
            ) : null}
          </>
        )}
        <Input
          label={t('admin.retailers.grants.note')}
          value={note}
          maxLength={MAX_NOTE}
          autoComplete="off"
          onChange={(event) => {
            setNote(event.target.value);
          }}
          data-cy="admin-retailers-grant-note"
        />
        {error ? (
          <p className={userStyles.formError} role="alert" data-cy="admin-retailers-grant-error">
            {error}
          </p>
        ) : null}
        <div className={userStyles.formActions}>
          <Button type="submit" variant="primary" size="md" loading={add.isPending} data-cy="admin-retailers-grant-add">
            {t('admin.retailers.grants.add')}
          </Button>
        </div>
      </form>
      {list}

      <Modal
        open={revoking !== null}
        onClose={() => {
          setRevoking(null);
        }}
        title={t('admin.retailers.grants.revokeTitle')}
        description={t('admin.retailers.grants.revokeBody', { who: revoking?.organizationName ?? revoking?.userEmail ?? '' })}
        icon={<TrashIcon size={24} />}
        initialFocusRef={cancelRef}
        data-cy="admin-retailers-revoke-dialog"
      >
        <div className={userStyles.formActions}>
          <Button
            ref={cancelRef}
            variant="outline"
            size="md"
            onClick={() => {
              setRevoking(null);
            }}
            data-cy="admin-retailers-revoke-cancel"
          >
            {t('common.cancel')}
          </Button>
          <Button variant="danger" size="md" loading={revoke.isPending} onClick={confirmRevoke} data-cy="admin-retailers-revoke-confirm">
            {t('admin.retailers.grants.revoke')}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
