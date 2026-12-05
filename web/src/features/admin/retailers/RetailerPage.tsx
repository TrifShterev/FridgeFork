import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { useGetAdminRetailer } from '../../../api/generated/endpoints/admin/admin';
import type { AdminRetailerDto } from '../../../api/generated/model/adminRetailerDto';
import { paths } from '../../../app/paths';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { ChevronLeftIcon } from '../../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tabs } from '../../../ui/Tabs/Tabs';
import styles from '../Admin.module.css';
import { RetailerForm } from './RetailerForm';
import { RetailerGrants } from './RetailerGrants';

/** `/admin/retailers/new` and `/admin/retailers/:id`: the form, and for an existing shop a Grants tab. */
export function RetailerPage() {
  const { id } = useParams();
  if (id === undefined) return <RetailerEditor />;
  return <RetailerLoader id={id} />;
}

function RetailerLoader({ id }: { id: string }) {
  const { t } = useTranslation();
  const query = useGetAdminRetailer(id);
  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="admin-retailers-detail-loading">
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
  return <RetailerEditor retailer={query.data} />;
}

type TabId = 'details' | 'grants';

function RetailerEditor({ retailer }: { retailer?: AdminRetailerDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const [tab, setTab] = useState<TabId>('details');

  const form = (
    <RetailerForm
      key={retailer?.updatedAt ?? 'new'}
      {...(retailer ? { retailer } : {})}
      onSaved={(saved) => {
        if (!retailer) void navigate(paths.adminRetailer(lang, saved.id), { replace: true });
      }}
    />
  );

  return (
    <div className={styles.page} data-cy="admin-retailers-detail">
      <Link to={paths.adminRetailers(lang)} className={styles.back} data-cy="admin-retailers-back">
        <ChevronLeftIcon size={16} />
        {t('admin.retailers.back')}
      </Link>
      <h1 className={styles.title} data-cy="admin-retailers-detail-title">
        {retailer ? retailer.name : t('admin.retailers.createTitle')}
      </h1>
      {retailer ? (
        <Tabs
          label={t('admin.retailers.tabsLabel')}
          value={tab}
          onChange={setTab}
          items={[
            { id: 'details', label: t('admin.retailers.tabDetails'), content: form },
            { id: 'grants', label: t('admin.retailers.tabGrants', { count: retailer.grantCount }), content: <RetailerGrants retailerId={retailer.id} /> },
          ]}
          data-cy="admin-retailers-tabs"
        />
      ) : (
        form
      )}
    </div>
  );
}
