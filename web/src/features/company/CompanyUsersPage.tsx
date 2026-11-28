import { keepPreviousData } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { Link, useSearchParams } from 'react-router';
import { useGetMyCompany, useListCompanyUsers } from '../../api/generated/endpoints/company/company';
import type { CompanyUserDto } from '../../api/generated/model/companyUserDto';
import type { ListCompanyUsersParams } from '../../api/generated/model/listCompanyUsersParams';
import { UserStatusFilter } from '../../api/generated/model/userStatusFilter';
import { QueryErrorView } from '../../app/QueryErrorView';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Button } from '../../ui/Button/Button';
import { formatDate } from '../../ui/format';
import { PlusIcon } from '../../ui/Icon/icons';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import styles from '../admin/Admin.module.css';
import { AdminPager, ResultCount } from '../admin/AdminListControls';
import { useListTop } from '../admin/adminListHelpers';
import recipeStyles from '../admin/AdminRecipes.module.css';
import userStyles from '../admin/AdminUsers.module.css';
import { ChangeCompanyPlanForm, CreateCompanyUserForm, DeleteCompanyUserDialog } from './CompanyUserForms';
import { planOf } from './companyPlan';

const PAGE_SIZE = 20;
const STATUSES = [UserStatusFilter.active, UserStatusFilter.deleted, UserStatusFilter.all] as const;

const planTone: Record<string, TagTone> = { user: 'neutral', pro: 'success', premium: 'success' };

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

/** The company's people: search, filter, create, change plan and soft-delete. Opens a member's fridges, menus and shopping list. */
export function CompanyUsersPage() {
  const { t } = useTranslation();
  const listTop = useListTop();
  const [searchParams, setSearchParams] = useSearchParams();
  const [creating, setCreating] = useState(false);
  const [changing, setChanging] = useState<CompanyUserDto | null>(null);
  const [deleting, setDeleting] = useState<CompanyUserDto | null>(null);

  const search = searchParams.get('q')?.trim() ?? '';
  const status = oneOf(STATUSES, searchParams.get('status')) ?? UserStatusFilter.active;
  const page = Math.max(1, Number(searchParams.get('page')) || 1);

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

  const params: ListCompanyUsersParams = {
    page,
    pageSize: PAGE_SIZE,
    ...(search ? { q: search } : {}),
    ...(status !== UserStatusFilter.active ? { status } : {}),
  };
  const list = useListCompanyUsers(params, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  // Same query as the company layout, so it is already cached. The server decides; `canCreateUsers` is only displayed.
  const company = useGetMyCompany({ query: { staleTime: 15_000 } });
  const limitReached = company.data?.canCreateUsers === false;
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="company-users-loading">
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
      <p className={styles.empty} data-cy="company-users-empty">
        {t('company.users.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <ul className={styles.rows} data-cy="company-users-list" aria-busy={list.isPlaceholderData}>
          {list.data.items.map((item) => (
            <CompanyUserRow
              key={item.id}
              item={item}
              onChangePlan={() => {
                setChanging(item);
              }}
              onDelete={() => {
                setDeleting(item);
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
          data-cy="company-users"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="company-users">
      <div className={recipeStyles.titleRow}>
        <h1 className={styles.title} data-cy="company-users-title">
          {t('company.users.title')}
        </h1>
        <Button
          variant="primary"
          size="md"
          iconStart={<PlusIcon />}
          onClick={() => {
            setCreating(true);
          }}
          disabled={limitReached}
          aria-describedby={limitReached ? 'company-user-limit-reached' : undefined}
          data-cy="company-users-create"
        >
          {t('company.create.open')}
        </Button>
      </div>
      <p className={styles.lead}>{t('company.users.lead')}</p>
      {company.data ? (
        <div className={styles.rowMain} data-cy="company-user-quota-region">
          <p className={styles.hint} data-cy="company-user-quota">
            {t('company.users.quota', { used: company.data.usersCreated, limit: company.data.userLimit })}
          </p>
          {limitReached ? (
            <p id="company-user-limit-reached" className={styles.bannerInfo} role="status" data-cy="company-user-limit-reached">
              {t('company.users.limitReached')}
            </p>
          ) : null}
        </div>
      ) : null}
      <BlogLink article={BLOG_ARTICLE.restaurantKitchens} textKey="blogLinks.companyTips" data-cy="company-users-blog-link" />

      <div className={styles.filters} role="search" data-cy="company-users-filters">
        <Input
          className={styles.filterSearch}
          label={t('company.users.search')}
          type="search"
          value={searchText}
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          autoComplete="off"
          maxLength={100}
          data-cy="company-users-filter-search"
        />
        <Select
          label={t('company.users.statusLabel')}
          value={status}
          options={STATUSES.map((value) => ({ value, label: t(`company.users.status.${value}`) }))}
          onChange={(event) => {
            // "active" is the default, so it stays out of the URL.
            update({ status: event.target.value === UserStatusFilter.active ? null : event.target.value });
          }}
          data-cy="company-users-filter-status"
        />
      </div>

      <ResultCount
        innerRef={listTop.ref}
        text={list.data ? t('company.users.count', { count: list.data.totalCount }) : ''}
        data-cy="company-users-count"
      />

      {body}

      <Modal
        open={creating}
        onClose={() => {
          setCreating(false);
        }}
        title={t('company.create.title')}
        description={t('company.create.lead')}
        confirmCloseWhenDirty
        data-cy="company-users-create-dialog"
      >
        <CreateCompanyUserForm
          onDone={() => {
            setCreating(false);
          }}
        />
      </Modal>

      <Modal
        open={changing !== null}
        onClose={() => {
          setChanging(null);
        }}
        title={t('company.changePlan.title')}
        {...(changing ? { description: t('company.changePlan.lead', { name: changing.displayName ?? changing.email }) } : {})}
        confirmCloseWhenDirty
        data-cy="company-users-plan-dialog"
      >
        {changing ? (
          <ChangeCompanyPlanForm
            user={changing}
            onDone={() => {
              setChanging(null);
            }}
          />
        ) : null}
      </Modal>

      <DeleteCompanyUserDialog
        user={deleting}
        onClose={() => {
          setDeleting(null);
        }}
      />
    </div>
  );
}

interface CompanyUserRowProps {
  item: CompanyUserDto;
  onChangePlan: () => void;
  onDelete: () => void;
}

function CompanyUserRow({ item, onChangePlan, onDelete }: CompanyUserRowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const isDeleted = item.deletedAt !== null;
  // Display only, to hide what the server would refuse (it checks again): never yourself, another company admin or a deleted member.
  const reason = item.isSelf
    ? t('company.users.disabledSelf')
    : item.isCompanyAdmin
      ? t('company.users.disabledAdmin')
      : isDeleted
        ? t('company.users.disabledDeleted')
        : null;
  const reasonId = `company-users-reason-${item.id}`;
  const name = item.displayName ?? item.email;

  return (
    <li className={styles.row} data-cy="company-users-row">
      <div className={styles.rowMain}>
        {reason === null ? (
          <Link to={paths.companyUser(lang, item.id)} className={styles.rowTitle} data-cy="company-users-row-open">
            {item.email}
          </Link>
        ) : (
          <p className={styles.rowTitle} data-cy="company-users-row-email">
            {item.email}
          </p>
        )}
        <p className={styles.rowMeta}>
          {item.displayName ?? t('company.users.noName')}
          {' · '}
          {t('company.users.createdOn', { date: formatDate(lang, item.createdAt) })}
        </p>
        <div className={recipeStyles.tags}>
          <Tag tone={planTone[planOf(item)] ?? 'neutral'} data-cy="company-users-row-plan">
            {t(`company.plan.${planOf(item)}`)}
          </Tag>
          {item.isCompanyAdmin ? (
            <Tag tone="notice" data-cy="company-users-row-admin">
              {t('company.users.adminTag')}
            </Tag>
          ) : null}
          {item.isSelf ? (
            <Tag tone="neutral" data-cy="company-users-row-self">
              {t('company.users.selfTag')}
            </Tag>
          ) : null}
          {isDeleted && item.deletedAt !== null ? (
            <Tag tone="missing" data-cy="company-users-row-deleted">
              {t('company.users.deletedOn', { date: formatDate(lang, item.deletedAt) })}
            </Tag>
          ) : item.lockedOut ? (
            <Tag tone="missing" data-cy="company-users-row-locked">
              {t('company.users.lockedOut')}
            </Tag>
          ) : null}
        </div>
      </div>
      <div className={userStyles.rowActions}>
        {reason === null ? (
          <>
            <Button
              variant="outline"
              size="sm"
              aria-label={t('company.changePlan.actionFor', { name })}
              onClick={onChangePlan}
              data-cy="company-users-row-change-plan"
            >
              {t('company.changePlan.action')}
            </Button>
            <Button
              variant="outline"
              size="sm"
              aria-label={t('company.delete.actionFor', { name })}
              onClick={onDelete}
              data-cy="company-users-row-delete"
            >
              {t('company.delete.action')}
            </Button>
          </>
        ) : (
          <span id={reasonId} className={styles.hint} data-cy="company-users-row-reason">
            {reason}
          </span>
        )}
      </div>
    </li>
  );
}
