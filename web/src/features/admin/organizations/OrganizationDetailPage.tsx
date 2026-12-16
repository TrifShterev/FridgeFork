import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import {
  useDeactivateOrganization,
  useDeleteOrganization,
  useGetOrganization,
  useReactivateOrganization,
  useRevokeCompanyAdmin,
} from '../../../api/generated/endpoints/admin/admin';
import type { CompanyAdminDto } from '../../../api/generated/model/companyAdminDto';
import type { OrganizationDetailDto } from '../../../api/generated/model/organizationDetailDto';
import { paths } from '../../../app/paths';
import { QueryErrorView } from '../../../app/QueryErrorView';
import statusStyles from '../../../app/StatusPage.module.css';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { ButtonLink } from '../../../ui/Button/ButtonLink';
import { formatDate } from '../../../ui/format';
import { ChevronLeftIcon, PlusIcon } from '../../../ui/Icon/icons';
import { Modal } from '../../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import { useCapabilities } from '../../auth/session';
import styles from '../Admin.module.css';
import userStyles from '../AdminUsers.module.css';
import { CompanyAdminForm } from './CompanyAdminForm';
import { CompanyAdminQuota } from './CompanyAdminQuota';
import { OrganizationBusinessSection } from './OrganizationBusinessSection';
import { OrganizationForm } from './OrganizationForm';
import { describeOrganizationError, invalidateOrganizations } from './organizationErrors';

type Confirm = 'deactivate' | 'reactivate' | 'delete';

/** SuperAdmin: one organization. Edit it, switch it off or on, delete it when empty, and manage its company admins. */
export function OrganizationDetailPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canManageOrganizations } = useCapabilities();
  const { id = '' } = useParams();
  const query = useGetOrganization(id, { query: { enabled: id !== '' && canManageOrganizations, staleTime: 0 } });

  if (!canManageOrganizations) {
    return (
      <section className={statusStyles.page} aria-labelledby="admin-org-forbidden-title" data-cy="admin-org-forbidden">
        <p className={statusStyles.eyebrow}>{t('admin.forbidden.eyebrow')}</p>
        <h1 id="admin-org-forbidden-title" className={statusStyles.title} data-cy="admin-org-forbidden-title">
          {t('admin.forbidden.title')}
        </h1>
        <p className={statusStyles.body}>{t('admin.organizations.forbiddenBody')}</p>
        <ButtonLink to={paths.adminReview(lang)} variant="dark" size="lg" data-cy="admin-org-forbidden-back">
          {t('admin.users.forbiddenBack')}
        </ButtonLink>
      </section>
    );
  }
  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="admin-org-detail-loading">
        <Skeleton shape="heading" width="md" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (query.isError) {
    return (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }
  return <OrganizationDetail organization={query.data} />;
}

function OrganizationDetail({ organization }: { organization: OrganizationDetailDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const deactivate = useDeactivateOrganization();
  const reactivate = useReactivateOrganization();
  const remove = useDeleteOrganization();
  const revoke = useRevokeCompanyAdmin();
  const cancelRef = useRef<HTMLButtonElement>(null);
  const [confirm, setConfirm] = useState<Confirm | null>(null);
  const [adding, setAdding] = useState(false);
  const [revoking, setRevoking] = useState<CompanyAdminDto | null>(null);
  const [error, setError] = useState<string | null>(null);

  const mutation = confirm === 'deactivate' ? deactivate : confirm === 'reactivate' ? reactivate : remove;

  const runConfirm = () => {
    if (confirm === null) return;
    setError(null);
    mutation.mutate(
      { id: organization.id },
      {
        onSuccess: () => {
          toast.show({
            message: t(`admin.organizations.${confirm}.done`),
            tone: 'success',
            'data-cy': `admin-org-${confirm}-toast`,
          });
          invalidateOrganizations(queryClient);
          setConfirm(null);
          if (confirm === 'delete') void navigate(paths.adminOrganizations(lang));
        },
        onError: (failure) => {
          setError(describeOrganizationError(t, failure));
        },
      },
    );
  };

  const runRevoke = () => {
    if (revoking === null) return;
    setError(null);
    revoke.mutate(
      { id: organization.id, userId: revoking.userId },
      {
        onSuccess: () => {
          toast.show({ message: t('admin.organizations.admins.revoked'), tone: 'success', 'data-cy': 'admin-org-revoked-toast' });
          invalidateOrganizations(queryClient);
          setRevoking(null);
        },
        onError: (failure) => {
          setRevoking(null);
          setError(describeOrganizationError(t, failure));
        },
      },
    );
  };

  const closeConfirm = () => {
    setConfirm(null);
    setError(null);
  };

  return (
    <div className={styles.page} data-cy="admin-org-detail">
      <Link to={paths.adminOrganizations(lang)} className={styles.back} data-cy="admin-org-back">
        <ChevronLeftIcon />
        {t('admin.organizations.back')}
      </Link>
      <h1 className={styles.title} data-cy="admin-org-detail-title">
        {organization.name}
      </h1>
      <div className={styles.rowTags}>
        <Tag tone={organization.isActive ? 'success' : 'missing'} data-cy="admin-org-detail-status">
          {t(organization.isActive ? 'admin.organizations.status.active' : 'admin.organizations.status.deactivated')}
        </Tag>
        <Tag tone="neutral" data-cy="admin-org-detail-members">
          {t('admin.organizations.members', { count: organization.memberCount })}
        </Tag>
        <Tag tone="neutral" data-cy="admin-org-detail-created">
          {t('admin.organizations.createdOn', { date: formatDate(lang, organization.createdAt) })}
        </Tag>
      </div>
      <div className={styles.rowTags}>
        <ButtonLink
          to={`${paths.adminUsers(lang)}?organizationId=${encodeURIComponent(organization.id)}`}
          variant="outline"
          size="md"
          data-cy="admin-org-members-link"
        >
          {t('admin.organizations.viewMembers')}
        </ButtonLink>
      </div>

      <section className={styles.fieldset} aria-labelledby="admin-org-edit-title" data-cy="admin-org-edit">
        <h2 id="admin-org-edit-title" className={styles.legend}>
          {t('admin.organizations.editTitle')}
        </h2>
        {/* Keyed by the saved version so the fields show what the server kept (for example the normalised registry ID). */}
        <OrganizationForm key={organization.updatedAt} organization={organization} onDone={() => undefined} />
      </section>

      <section aria-labelledby="admin-org-state-title" data-cy="admin-org-state">
        <h2 id="admin-org-state-title" className={styles.legend}>
          {t('admin.organizations.stateTitle')}
        </h2>
        {error && confirm === null ? (
          <p className={styles.bannerError} role="alert" data-cy="admin-org-action-error">
            {error}
          </p>
        ) : null}
        <div className={styles.rowTags}>
          {organization.isActive ? (
            <Button
              variant="outline"
              size="md"
              onClick={() => {
                setConfirm('deactivate');
              }}
              data-cy="admin-org-deactivate"
            >
              {t('admin.organizations.deactivate.action')}
            </Button>
          ) : (
            <Button
              variant="outline"
              size="md"
              onClick={() => {
                setConfirm('reactivate');
              }}
              data-cy="admin-org-reactivate"
            >
              {t('admin.organizations.reactivate.action')}
            </Button>
          )}
          <Button
            variant="danger"
            size="md"
            onClick={() => {
              setConfirm('delete');
            }}
            data-cy="admin-org-delete"
          >
            {t('admin.organizations.delete.action')}
          </Button>
        </div>
      </section>

      <OrganizationBusinessSection organization={organization} />

      <section aria-labelledby="admin-org-admins-title" data-cy="admin-org-admins">
        <div className={styles.rowTags}>
          <h2 id="admin-org-admins-title" className={styles.legend}>
            {t('admin.organizations.admins.title')}
          </h2>
          <Button
            variant="primary"
            size="sm"
            iconStart={<PlusIcon />}
            onClick={() => {
              setAdding(true);
            }}
            data-cy="admin-org-admin-add"
          >
            {t('admin.organizations.admins.create')}
          </Button>
        </div>
        {organization.companyAdmins.length === 0 ? (
          <p className={styles.empty} data-cy="admin-org-admins-empty">
            {t('admin.organizations.admins.empty')}
          </p>
        ) : (
          <ul className={styles.rows} data-cy="admin-org-admins-list">
            {organization.companyAdmins.map((admin) => (
              <li key={admin.userId} className={styles.row} data-cy="admin-org-admins-row">
                <div className={styles.rowMain}>
                  <p className={styles.rowTitle} data-cy="admin-org-admins-row-email">
                    {admin.email}
                  </p>
                  <p className={styles.rowMeta}>{admin.displayName ?? t('admin.users.noName')}</p>
                  {admin.deletedAt !== null ? (
                    <Tag tone="missing" data-cy="admin-org-admins-row-deleted">
                      {t('admin.users.deletedOn', { date: formatDate(lang, admin.deletedAt) })}
                    </Tag>
                  ) : null}
                  <CompanyAdminQuota key={`${admin.userId}-${admin.userLimit}`} organizationId={organization.id} admin={admin} />
                </div>
                <div className={userStyles.rowActions}>
                  <Button
                    variant="outline"
                    size="sm"
                    aria-label={t('admin.organizations.admins.revokeFor', { email: admin.email })}
                    onClick={() => {
                      setRevoking(admin);
                    }}
                    data-cy="admin-org-admins-row-revoke"
                  >
                    {t('admin.organizations.admins.revoke')}
                  </Button>
                </div>
              </li>
            ))}
          </ul>
        )}
      </section>

      <Modal
        open={confirm !== null}
        onClose={closeConfirm}
        title={confirm === null ? '' : t(`admin.organizations.${confirm}.title`)}
        description={confirm === null ? '' : t(`admin.organizations.${confirm}.body`)}
        initialFocusRef={cancelRef}
        data-cy="admin-org-confirm-dialog"
      >
        <div className={userStyles.form}>
          {error ? (
            <p className={userStyles.formError} role="alert" data-cy="admin-org-confirm-error">
              {error}
            </p>
          ) : null}
          <div className={userStyles.formActions}>
            <Button ref={cancelRef} variant="ghost" size="md" onClick={closeConfirm} data-cy="admin-org-confirm-cancel">
              {t('common.cancel')}
            </Button>
            <Button
              variant={confirm === 'reactivate' ? 'dark' : 'danger'}
              size="md"
              loading={mutation.isPending}
              onClick={runConfirm}
              data-cy="admin-org-confirm"
            >
              {confirm === null ? '' : t(`admin.organizations.${confirm}.confirm`)}
            </Button>
          </div>
        </div>
      </Modal>

      <Modal
        open={adding}
        onClose={() => {
          setAdding(false);
        }}
        title={t('admin.organizations.admins.create')}
        description={t('admin.organizations.admins.lead')}
        confirmCloseWhenDirty
        data-cy="admin-org-admin-dialog"
      >
        <CompanyAdminForm
          organizationId={organization.id}
          onDone={() => {
            setAdding(false);
          }}
        />
      </Modal>

      <Modal
        open={revoking !== null}
        onClose={() => {
          setRevoking(null);
        }}
        title={t('admin.organizations.admins.revokeTitle')}
        description={revoking ? t('admin.organizations.admins.revokeBody', { name: revoking.displayName ?? revoking.email }) : ''}
        data-cy="admin-org-revoke-dialog"
      >
        <div className={userStyles.formActions}>
          <Button
            variant="ghost"
            size="md"
            onClick={() => {
              setRevoking(null);
            }}
            data-cy="admin-org-revoke-cancel"
          >
            {t('common.cancel')}
          </Button>
          <Button variant="danger" size="md" loading={revoke.isPending} onClick={runRevoke} data-cy="admin-org-revoke-confirm">
            {t('admin.organizations.admins.revoke')}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
