import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams, useSearchParams } from 'react-router';
import { useGetCompanyUser } from '../../api/generated/endpoints/company/company';
import type { CompanyUserDto } from '../../api/generated/model/companyUserDto';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ChevronLeftIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import { Tabs } from '../../ui/Tabs/Tabs';
import adminStyles from '../admin/Admin.module.css';
import styles from './Company.module.css';
import { CompanyMealPlanPanel } from './CompanyMealPlanPanel';
import { CompanyMenusPanel } from './CompanyMenusPanel';
import { CompanyShoppingPanel } from './CompanyShoppingPanel';
import { ChangeCompanyPlanForm, DeleteCompanyUserDialog } from './CompanyUserForms';
import { planOf } from './companyPlan';
import { CompanyUserFridgePanel } from './CompanyUserFridgePanel';

const TABS = ['fridges', 'menus', 'mealPlan', 'shoppingList'] as const;
type TabId = (typeof TABS)[number];

function toTab(value: string | null): TabId {
  return TABS.find((tab) => tab === value) ?? 'fridges';
}

/** One member of the company: their fridges (editable), menus and meal plan (read-only) and shopping list (read-only, with the builder). */
export function CompanyUserDetailPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const query = useGetCompanyUser(id, { query: { enabled: id !== '', staleTime: 15_000 } });

  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={adminStyles.page} data-cy="company-user-loading">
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
  return <UserDetail user={query.data} />;
}

function UserDetail({ user }: { user: CompanyUserDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const [searchParams, setSearchParams] = useSearchParams();
  const [changing, setChanging] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const tab = toTab(searchParams.get('tab'));
  // The server refuses actions on yourself, another company admin and a deleted member; the buttons are hidden to match.
  const manageable = !user.isSelf && !user.isCompanyAdmin && user.deletedAt === null;
  const name = user.displayName ?? user.email;

  return (
    <div className={adminStyles.page} data-cy="company-user">
      <Link to={paths.companyUsers(lang)} className={adminStyles.back} data-cy="company-user-back">
        <ChevronLeftIcon />
        {t('company.detail.back')}
      </Link>
      <div className={styles.detailHead}>
        <h1 className={adminStyles.title} data-cy="company-user-title">
          {name}
        </h1>
        <p className={adminStyles.rowMeta} data-cy="company-user-email">
          {user.email}
        </p>
        <div className={adminStyles.rowTags}>
          <Tag tone="success" data-cy="company-user-plan">
            {t(`company.plan.${planOf(user)}`)}
          </Tag>
          {user.deletedAt === null ? null : (
            <Tag tone="missing" data-cy="company-user-deleted">
              {t('company.users.deleted')}
            </Tag>
          )}
        </div>
        {manageable ? (
          <div className={adminStyles.rowTags}>
            <Button
              variant="outline"
              size="sm"
              onClick={() => {
                setChanging(true);
              }}
              data-cy="company-user-change-plan"
            >
              {t('company.changePlan.action')}
            </Button>
            <Button
              variant="outline"
              size="sm"
              onClick={() => {
                setDeleting(true);
              }}
              data-cy="company-user-delete"
            >
              {t('company.delete.action')}
            </Button>
          </div>
        ) : null}
      </div>

      <div className={styles.tabsWrap}>
        <Tabs
          label={t('company.detail.tabsLabel')}
          value={tab}
          onChange={(next) => {
            setSearchParams(
              (previous) => {
                const params = new URLSearchParams(previous);
                params.set('tab', next);
                return params;
              },
              { replace: true },
            );
          }}
          items={[
            { id: 'fridges', label: t('company.detail.tabs.fridges'), content: <CompanyUserFridgePanel userId={user.id} /> },
            { id: 'menus', label: t('company.detail.tabs.menus'), content: <CompanyMenusPanel userId={user.id} /> },
            { id: 'mealPlan', label: t('company.detail.tabs.mealPlan'), content: <CompanyMealPlanPanel userId={user.id} /> },
            { id: 'shoppingList', label: t('company.detail.tabs.shoppingList'), content: <CompanyShoppingPanel userId={user.id} /> },
          ]}
          data-cy="company-user-tabs"
        />
      </div>

      <Modal
        open={changing}
        onClose={() => {
          setChanging(false);
        }}
        title={t('company.changePlan.title')}
        description={t('company.changePlan.lead', { name })}
        confirmCloseWhenDirty
        data-cy="company-users-plan-dialog"
      >
        <ChangeCompanyPlanForm
          user={user}
          onDone={() => {
            setChanging(false);
          }}
        />
      </Modal>

      <DeleteCompanyUserDialog
        user={deleting ? user : null}
        onClose={() => {
          setDeleting(false);
        }}
        onDeleted={() => {
          void navigate(paths.companyUsers(lang));
        }}
      />
    </div>
  );
}
