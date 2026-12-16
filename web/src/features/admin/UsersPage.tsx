import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { useListUsers } from '../../api/generated/endpoints/admin/admin';
import type { AdminUserDto } from '../../api/generated/model/adminUserDto';
import type { ListUsersParams } from '../../api/generated/model/listUsersParams';
import { PlanRequestFilter } from '../../api/generated/model/planRequestFilter';
import { RequestedPlan } from '../../api/generated/model/requestedPlan';
import { RoleLevel } from '../../api/generated/model/roleLevel';
import { UserStatusFilter } from '../../api/generated/model/userStatusFilter';
import { QueryErrorView } from '../../app/QueryErrorView';
import statusStyles from '../../app/StatusPage.module.css';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { formatDate } from '../../ui/format';
import { PlusIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import { useCapabilities, useCurrentUser } from '../auth/session';
import styles from './Admin.module.css';
import userStyles from './AdminUsers.module.css';
import recipeStyles from './AdminRecipes.module.css';
import { AdminPager, ResultCount, SortSelect } from './AdminListControls';
import { sortedBy, useListTop } from './adminListHelpers';
import { UserBillingDialog } from './UserBillingDialog';
import { UserActionDialog, type UserAction } from './UserActionDialog';
import { ChangeRoleForm, CreateUserForm } from './UserForms';

const PAGE_SIZE = 20;
const ANY = '';
const PLAN_REQUESTS = [
  PlanRequestFilter.any,
  PlanRequestFilter.proMonthly,
  PlanRequestFilter.proYearly,
  PlanRequestFilter.premiumMonthly,
  PlanRequestFilter.premiumYearly,
] as const;
/** The levels an account can have (`none` is not an account). */
const STATUSES = [UserStatusFilter.active, UserStatusFilter.deleted, UserStatusFilter.all] as const;
const ROLES = [RoleLevel.user, RoleLevel.pro, RoleLevel.premium, RoleLevel.admin, RoleLevel.superAdmin] as const;

const roleTone: Record<(typeof ROLES)[number], TagTone> = {
  user: 'neutral',
  pro: 'success',
  premium: 'success',
  admin: 'notice',
  superAdmin: 'notice',
};

const USER_SORTS = ['default', 'emailAsc', 'emailDesc', 'newest', 'oldest', 'role'] as const;
type UserSort = (typeof USER_SORTS)[number];

function userComparator(sort: UserSort, collator: Intl.Collator): ((a: AdminUserDto, b: AdminUserDto) => number) | null {
  switch (sort) {
    case 'emailAsc':
      return (a, b) => collator.compare(a.email, b.email);
    case 'emailDesc':
      return (a, b) => collator.compare(b.email, a.email);
    case 'newest':
      return (a, b) => b.createdAt.localeCompare(a.createdAt);
    case 'oldest':
      return (a, b) => a.createdAt.localeCompare(b.createdAt);
    case 'role':
      return (a, b) => ROLES.indexOf(b.roleLevel as (typeof ROLES)[number]) - ROLES.indexOf(a.roleLevel as (typeof ROLES)[number]);
    case 'default':
      return null;
  }
}

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

/** Admin and above: list accounts, create and change plans, soft-delete. A SuperAdmin also manages Admins, restores and erases. */
export function UsersPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canManageUsers } = useCapabilities();

  if (!canManageUsers) {
    return (
      <section className={statusStyles.page} aria-labelledby="admin-users-forbidden-title" data-cy="admin-users-forbidden">
        <p className={statusStyles.eyebrow}>{t('admin.forbidden.eyebrow')}</p>
        <h1 id="admin-users-forbidden-title" className={statusStyles.title} data-cy="admin-users-forbidden-title">
          {t('admin.forbidden.title')}
        </h1>
        <p className={statusStyles.body}>{t('admin.users.forbiddenBody')}</p>
        <ButtonLink to={paths.adminReview(lang)} variant="dark" size="lg" data-cy="admin-users-forbidden-back">
          {t('admin.users.forbiddenBack')}
        </ButtonLink>
      </section>
    );
  }

  return <UserList />;
}

function UserList() {
  const { t } = useTranslation();
  const me = useCurrentUser();
  const lang = useLanguage();
  const listTop = useListTop();
  const [searchParams, setSearchParams] = useSearchParams();
  const [creating, setCreating] = useState(false);
  const [editing, setEditing] = useState<AdminUserDto | null>(null);
  const [billingFor, setBillingFor] = useState<AdminUserDto | null>(null);
  const [acting, setActing] = useState<{ action: UserAction; user: AdminUserDto } | null>(null);
  const { canManageAdmins } = useCapabilities();

  const search = searchParams.get('q')?.trim() ?? '';
  const role = oneOf(ROLES, searchParams.get('role'));
  const status = oneOf(STATUSES, searchParams.get('status')) ?? UserStatusFilter.active;
  const requestedPlan = oneOf(PLAN_REQUESTS, searchParams.get('requestedPlan'));
  const page = Math.max(1, Number(searchParams.get('page')) || 1);
  const sort = oneOf(USER_SORTS, searchParams.get('sort')) ?? 'default';
  // From the organization page: only the members of that company.
  const organizationId = searchParams.get('organizationId')?.trim() ?? '';

  // The search box keeps its own text so typing does not hit the API per key.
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

  const params: ListUsersParams = {
    page,
    pageSize: PAGE_SIZE,
    ...(search ? { q: search } : {}),
    ...(role ? { role } : {}),
    ...(requestedPlan ? { requestedPlan } : {}),
    ...(organizationId ? { organizationId } : {}),
    ...(status !== UserStatusFilter.active ? { status } : {}),
  };
  const list = useListUsers(params, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-users-loading">
        <Skeleton shape="block" />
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
      <p className={styles.empty} data-cy="admin-users-empty">
        {t('admin.users.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <ul className={styles.rows} data-cy="admin-users-list" aria-busy={list.isPlaceholderData}>
          {sortedBy(list.data.items, userComparator(sort, new Intl.Collator(lang))).map((item) => (
            <UserRow
              key={item.id}
              item={item}
              isSelf={item.id === me?.id}
              canManageAdmins={canManageAdmins}
              onChangeRole={() => {
                setEditing(item);
              }}
              onBilling={() => {
                setBillingFor(item);
              }}
              onAction={(action) => {
                setActing({ action, user: item });
              }}
            />
          ))}
        </ul>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={listTop.focusTop}
          data-cy="admin-users"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="admin-users">
      <div className={recipeStyles.titleRow}>
        <h1 className={styles.title} data-cy="admin-users-title">
          {t('admin.users.title')}
        </h1>
        <Button
          variant="primary"
          size="md"
          iconStart={<PlusIcon />}
          onClick={() => {
            setCreating(true);
          }}
          data-cy="admin-users-create"
        >
          {t('admin.users.create')}
        </Button>
      </div>
      <p className={styles.lead}>{t('admin.users.lead')}</p>

      {organizationId ? (
        <p className={styles.bannerInfo} data-cy="admin-users-org-filter">
          <span data-cy="admin-users-org-filter-name">
            {t('admin.users.orgFilter', { company: list.data?.items[0]?.organizationName ?? '…' })}
          </span>{' '}
          <button
            type="button"
            className={styles.inlineLink}
            onClick={() => {
              update({ organizationId: null });
            }}
            data-cy="admin-users-org-filter-clear"
          >
            {t('admin.users.orgFilterClear')}
          </button>
        </p>
      ) : null}

      <div className={styles.filters} role="search" data-cy="admin-users-filters">
        <Input
          className={styles.filterSearch}
          label={t('admin.users.search')}
          type="search"
          value={searchText}
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          autoComplete="off"
          maxLength={100}
          data-cy="admin-users-filter-search"
        />
        <Select
          label={t('admin.users.roleLabel')}
          value={role ?? ANY}
          options={[
            { value: ANY, label: t('admin.users.anyRole') },
            ...ROLES.map((value) => ({ value, label: t(`admin.users.role.${value}`) })),
          ]}
          onChange={(event) => {
            update({ role: event.target.value });
          }}
          data-cy="admin-users-filter-role"
        />
        <Select
          label={t('admin.users.status.label')}
          value={status}
          options={STATUSES.map((value) => ({ value, label: t(`admin.users.status.${value}`) }))}
          onChange={(event) => {
            // "active" is the default, so it stays out of the URL.
            update({ status: event.target.value === UserStatusFilter.active ? null : event.target.value });
          }}
          data-cy="admin-users-filter-status"
        />
        <Select
          label={t('admin.users.planRequestLabel')}
          value={requestedPlan ?? ANY}
          options={[
            { value: ANY, label: t('admin.users.planRequestAll') },
            { value: PlanRequestFilter.any, label: t('admin.users.planRequestAny') },
            { value: PlanRequestFilter.proMonthly, label: t('admin.users.planRequested.proMonthly') },
            { value: PlanRequestFilter.proYearly, label: t('admin.users.planRequested.proYearly') },
            { value: PlanRequestFilter.premiumMonthly, label: t('admin.users.planRequested.premiumMonthly') },
            { value: PlanRequestFilter.premiumYearly, label: t('admin.users.planRequested.premiumYearly') },
          ]}
          onChange={(event) => {
            update({ requestedPlan: event.target.value });
          }}
          data-cy="admin-users-filter-plan-request"
        />
        <SortSelect<UserSort>
          value={sort}
          options={USER_SORTS.map((value) => ({ value, label: t(`admin.sort.${value}`) }))}
          onChange={(next) => {
            // Sorting is local to the page: keep the page number.
            update({ sort: next === 'default' ? null : next, page: String(page) });
          }}
          data-cy="admin-users-sort"
        />
      </div>

      <ResultCount
        innerRef={listTop.ref}
        text={list.data ? t('admin.users.count', { count: list.data.totalCount }) : ''}
        data-cy="admin-users-count"
      />

      {body}

      <Modal
        open={creating}
        onClose={() => {
          setCreating(false);
        }}
        title={t('admin.users.createTitle')}
        description={t('admin.users.createLead')}
        confirmCloseWhenDirty
        data-cy="admin-users-create-dialog"
      >
        <CreateUserForm
          onDone={() => {
            setCreating(false);
          }}
        />
      </Modal>

      <Modal
        open={editing !== null}
        onClose={() => {
          setEditing(null);
        }}
        title={t('admin.users.changeRole')}
        {...(editing ? { description: t('admin.users.changeRoleLead', { email: editing.email }) } : {})}
        confirmCloseWhenDirty
        data-cy="admin-users-role-dialog"
      >
        {editing ? (
          <ChangeRoleForm
            user={editing}
            onDone={() => {
              setEditing(null);
            }}
          />
        ) : null}
      </Modal>

      <UserBillingDialog
        user={billingFor}
        onClose={() => {
          setBillingFor(null);
        }}
      />

      <UserActionDialog
        target={acting}
        onClose={() => {
          setActing(null);
        }}
      />
    </div>
  );
}

interface UserRowProps {
  item: AdminUserDto;
  isSelf: boolean;
  /** SuperAdmin: may act on Admin accounts, and restore or erase. */
  canManageAdmins: boolean;
  onChangeRole: () => void;
  onBilling: () => void;
  onAction: (action: UserAction) => void;
}

function UserRow({ item, isSelf, canManageAdmins, onChangeRole, onBilling, onAction }: UserRowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const isSuperAdmin = item.roleLevel === RoleLevel.superAdmin;
  const isAdmin = item.roleLevel === RoleLevel.admin;
  const isDeleted = item.deletedAt !== null;
  // Display only, to hide what the server would refuse (it checks again): Admins act below Admin, SuperAdmins also on Admins.
  // A CompanyAdmin account is managed by a SuperAdmin only.
  const reachable = !isSelf && !isSuperAdmin && (!isAdmin || canManageAdmins) && (!item.isCompanyAdmin || canManageAdmins);
  const locked = !reachable || isDeleted;
  const reason = isSelf
    ? t('admin.users.disabledSelf')
    : isSuperAdmin
      ? t('admin.users.disabledSuper')
      : isAdmin && !canManageAdmins
        ? t('admin.users.disabledAdmin')
        : item.isCompanyAdmin && !canManageAdmins
          ? t('admin.users.disabledCompanyAdmin')
          : isDeleted
          ? t('admin.users.disabledDeleted')
          : null;
  const reasonId = `admin-users-reason-${item.id}`;
  const level = item.roleLevel === RoleLevel.none ? RoleLevel.user : item.roleLevel;
  const timeLimited = item.roleLevel === RoleLevel.pro || item.roleLevel === RoleLevel.premium;
  const proExpired = timeLimited && item.proExpiresAt !== null && new Date(item.proExpiresAt) <= new Date();

  return (
    <li className={styles.row} data-cy="admin-users-row">
      <div className={styles.rowMain}>
        <p className={styles.rowTitle} data-cy="admin-users-row-email">
          {item.email}
        </p>
        <p className={styles.rowMeta}>
          {item.displayName ?? t('admin.users.noName')}
          {' · '}
          {t('admin.users.createdOn', { date: formatDate(lang, item.createdAt) })}
        </p>
        <div className={recipeStyles.tags}>
          <Tag tone={roleTone[level]} data-cy="admin-users-row-role">
            {t(`admin.users.role.${level}`)}
          </Tag>
          {timeLimited ? (
            <Tag tone={proExpired ? 'missing' : 'neutral'} data-cy="admin-users-row-pro">
              {item.proExpiresAt === null
                ? t('admin.users.proNoEnd')
                : proExpired
                  ? t('admin.users.proExpired', { date: formatDate(lang, item.proExpiresAt) })
                  : t('admin.users.proUntil', { date: formatDate(lang, item.proExpiresAt) })}
            </Tag>
          ) : null}
          <Tag tone="neutral" data-cy="admin-users-row-region">
            {t(`admin.priceRegion.${item.priceRegion}`)}
          </Tag>
          {item.requestedPlan !== RequestedPlan.none ? (
            <Tag tone="notice" data-cy="admin-users-row-plan-request">
              {t(`admin.users.planRequested.${item.requestedPlan}`)}
            </Tag>
          ) : null}
          <Tag tone={item.twoFactorEnabled ? 'success' : 'neutral'} data-cy="admin-users-row-2fa">
            {item.twoFactorEnabled ? t('admin.users.twoFactorOn') : t('admin.users.twoFactorOff')}
          </Tag>
          {item.organizationName !== null ? (
            <Tag tone="pantry" data-cy="admin-users-row-company">
              {item.organizationName}
            </Tag>
          ) : null}
          {item.isCompanyAdmin ? (
            <Tag tone="notice" data-cy="admin-users-row-company-admin">
              {t('admin.users.companyAdminTag')}
            </Tag>
          ) : null}
          {item.deletedAt !== null ? (
            <Tag tone="missing" data-cy="admin-users-row-deleted">
              {t('admin.users.deletedOn', { date: formatDate(lang, item.deletedAt) })}
            </Tag>
          ) : item.lockedOut ? (
            <Tag tone="missing" data-cy="admin-users-row-locked">
              {t('admin.users.lockedOut')}
            </Tag>
          ) : null}
        </div>
      </div>
      <div className={userStyles.rowActions}>
        <Button
          variant="outline"
          size="sm"
          disabled={locked}
          aria-label={t('admin.users.changeRoleFor', { email: item.email })}
          {...(reason ? { 'aria-describedby': reasonId } : {})}
          onClick={onChangeRole}
          data-cy="admin-users-row-change-role"
        >
          {t('admin.users.changeRole')}
        </Button>
        {!isDeleted ? (
          <Button
            variant="outline"
            size="sm"
            aria-label={t('admin.billing.actionFor', { email: item.email })}
            onClick={onBilling}
            data-cy="admin-users-row-billing"
          >
            {t('admin.billing.action')}
          </Button>
        ) : null}
        {reachable && !isDeleted ? (
          <Button
            variant="outline"
            size="sm"
            aria-label={t('admin.users.delete.actionFor', { email: item.email })}
            onClick={() => {
              onAction('delete');
            }}
            data-cy="admin-users-row-delete"
          >
            {t('admin.users.delete.action')}
          </Button>
        ) : null}
        {canManageAdmins && isDeleted && reachable ? (
          <>
            <Button
              variant="outline"
              size="sm"
              aria-label={t('admin.users.restore.actionFor', { email: item.email })}
              onClick={() => {
                onAction('restore');
              }}
              data-cy="admin-users-row-restore"
            >
              {t('admin.users.restore.action')}
            </Button>
            <Button
              variant="outline"
              size="sm"
              aria-label={t('admin.users.erase.actionFor', { email: item.email })}
              onClick={() => {
                onAction('erase');
              }}
              data-cy="admin-users-row-erase"
            >
              {t('admin.users.erase.action')}
            </Button>
          </>
        ) : null}
        {reason ? (
          <span id={reasonId} className={styles.hint} data-cy="admin-users-row-reason">
            {reason}
          </span>
        ) : null}
      </div>
    </li>
  );
}
