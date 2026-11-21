import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { useListOrganizations } from '../../../api/generated/endpoints/admin/admin';
import type { ListOrganizationsParams } from '../../../api/generated/model/listOrganizationsParams';
import type { OrganizationDto } from '../../../api/generated/model/organizationDto';
import { OrganizationStatusFilter } from '../../../api/generated/model/organizationStatusFilter';
import { paths } from '../../../app/paths';
import { QueryErrorView } from '../../../app/QueryErrorView';
import statusStyles from '../../../app/StatusPage.module.css';
import { useLanguage } from '../../../i18n/useLanguage';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { ButtonLink } from '../../../ui/Button/ButtonLink';
import { formatDate } from '../../../ui/format';
import { PlusIcon } from '../../../ui/Icon/icons';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useCapabilities } from '../../auth/session';
import styles from '../Admin.module.css';
import { AdminPager, ResultCount } from '../AdminListControls';
import { useListTop } from '../adminListHelpers';
import recipeStyles from '../AdminRecipes.module.css';
import { OrganizationForm } from './OrganizationForm';

const PAGE_SIZE = 20;
const STATUSES = [OrganizationStatusFilter.active, OrganizationStatusFilter.deactivated, OrganizationStatusFilter.all] as const;

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

/** SuperAdmin: the organizations (companies with their own administrators). */
export function OrganizationsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canManageOrganizations } = useCapabilities();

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
  return <OrganizationList />;
}

function OrganizationList() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const listTop = useListTop();
  const [searchParams, setSearchParams] = useSearchParams();
  const [creating, setCreating] = useState(false);

  const search = searchParams.get('q')?.trim() ?? '';
  const status = oneOf(STATUSES, searchParams.get('status')) ?? OrganizationStatusFilter.active;
  const page = Math.max(1, Number(searchParams.get('page')) || 1);

  const [searchText, setSearchText] = useState(search);
  const debouncedSearch = useDebouncedValue(searchText, 300);

  const update = (changes: Record<string, string | null>) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null || value === '') next.delete(key);
          else next.set(key, value);
        }
        if (!('page' in changes)) next.delete('page');
        return next;
      },
      { replace: true },
    );
  };

  useEffect(() => {
    const trimmed = debouncedSearch.trim();
    if (trimmed === search) return;
    update({ q: trimmed });
    // Only the debounced text should trigger this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debouncedSearch]);

  const params: ListOrganizationsParams = {
    page,
    pageSize: PAGE_SIZE,
    ...(search ? { q: search } : {}),
    ...(status !== OrganizationStatusFilter.active ? { status } : {}),
  };
  const list = useListOrganizations(params, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-org-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (list.isError) {
    body = (
      <QueryErrorView
        error={list.error}
        onRetry={() => {
          void list.refetch();
        }}
      />
    );
  } else if (list.data.items.length === 0) {
    body = (
      <p className={styles.empty} data-cy="admin-org-empty">
        {t('admin.organizations.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <ul className={styles.rows} aria-busy={list.isPlaceholderData} data-cy="admin-org-list">
          {list.data.items.map((item) => (
            <OrganizationRow key={item.id} item={item} />
          ))}
        </ul>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={listTop.focusTop}
          data-cy="admin-org"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="admin-org">
      <div className={recipeStyles.titleRow}>
        <h1 className={styles.title} data-cy="admin-org-title">
          {t('admin.organizations.title')}
        </h1>
        <Button
          variant="primary"
          size="md"
          iconStart={<PlusIcon />}
          onClick={() => {
            setCreating(true);
          }}
          data-cy="admin-org-create"
        >
          {t('admin.organizations.create')}
        </Button>
      </div>
      <p className={styles.lead}>{t('admin.organizations.lead')}</p>

      <div className={styles.filters} role="search" data-cy="admin-org-filters">
        <Input
          className={styles.filterSearch}
          label={t('admin.organizations.search')}
          type="search"
          value={searchText}
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          autoComplete="off"
          maxLength={100}
          data-cy="admin-org-filter-search"
        />
        <Select
          label={t('admin.organizations.status.label')}
          value={status}
          options={STATUSES.map((value) => ({ value, label: t(`admin.organizations.status.${value}`) }))}
          onChange={(event) => {
            update({ status: event.target.value === OrganizationStatusFilter.active ? null : event.target.value });
          }}
          data-cy="admin-org-filter-status"
        />
      </div>

      <ResultCount
        innerRef={listTop.ref}
        text={list.data ? t('admin.organizations.count', { count: list.data.totalCount }) : ''}
        data-cy="admin-org-count"
      />

      {body}

      <Modal
        open={creating}
        onClose={() => {
          setCreating(false);
        }}
        title={t('admin.organizations.createTitle')}
        confirmCloseWhenDirty
        data-cy="admin-org-create-dialog"
      >
        <OrganizationForm
          onDone={(saved) => {
            setCreating(false);
            if (saved) void navigate(paths.adminOrganization(lang, saved.id));
          }}
          onCancel={() => {
            setCreating(false);
          }}
        />
      </Modal>
    </div>
  );
}

function OrganizationRow({ item }: { item: OrganizationDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const country = item.countryCode ? (new Intl.DisplayNames([lang], { type: 'region' }).of(item.countryCode) ?? item.countryCode) : null;
  return (
    <li className={styles.row} data-cy="admin-org-row">
      <div className={styles.rowMain}>
        <Link to={paths.adminOrganization(lang, item.id)} className={styles.rowTitle} data-cy="admin-org-row-open">
          {item.name}
        </Link>
        <p className={styles.rowMeta}>
          <span data-cy="admin-org-row-registry-id">{item.registryId}</span>
          {country ? ` · ${country}` : ''}
          {' · '}
          {t('admin.organizations.createdOn', { date: formatDate(lang, item.createdAt) })}
        </p>
      </div>
      <div className={styles.rowTags}>
        <Tag tone={item.isActive ? 'success' : 'missing'} data-cy="admin-org-row-status">
          {t(item.isActive ? 'admin.organizations.status.active' : 'admin.organizations.status.deactivated')}
        </Tag>
        <Tag tone="neutral" data-cy="admin-org-row-members">
          {t('admin.organizations.members', { count: item.memberCount })}
        </Tag>
        <Tag tone="neutral" data-cy="admin-org-row-admins">
          {t('admin.organizations.adminCount', { count: item.companyAdminCount })}
        </Tag>
      </div>
    </li>
  );
}
