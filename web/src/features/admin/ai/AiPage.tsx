import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useGetAiOverview } from '../../../api/generated/endpoints/admin/admin';
import { paths } from '../../../app/paths';
import { QueryErrorView } from '../../../app/QueryErrorView';
import statusStyles from '../../../app/StatusPage.module.css';
import { useLanguage } from '../../../i18n/useLanguage';
import { ButtonLink } from '../../../ui/Button/ButtonLink';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tabs } from '../../../ui/Tabs/Tabs';
import { useCapabilities } from '../../auth/session';
import adminStyles from '../Admin.module.css';
import styles from './Ai.module.css';
import { AiOverview } from './AiOverview';
import { FeaturesTab } from './FeaturesTab';
import { HistoryTab } from './HistoryTab';
import { ModelsTab } from './ModelsTab';
import { SettingsTab } from './SettingsTab';
import { UsageTab } from './UsageTab';

type TabId = 'features' | 'models' | 'usage' | 'settings' | 'history';

/** SuperAdmin: AI management (features, models, usage, settings, history). Everything else gets the 403 view. */
export function AiPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canManageAi } = useCapabilities();

  if (!canManageAi) {
    return (
      <section className={statusStyles.page} aria-labelledby="admin-ai-forbidden-title" data-cy="admin-ai-forbidden">
        <p className={statusStyles.eyebrow}>{t('admin.forbidden.eyebrow')}</p>
        <h1 id="admin-ai-forbidden-title" className={statusStyles.title} data-cy="admin-ai-forbidden-title">
          {t('admin.forbidden.title')}
        </h1>
        <p className={statusStyles.body}>{t('admin.ai.forbiddenBody')}</p>
        <ButtonLink to={paths.adminReview(lang)} variant="dark" size="lg" data-cy="admin-ai-forbidden-back">
          {t('admin.users.forbiddenBack')}
        </ButtonLink>
      </section>
    );
  }
  return <AiManagement />;
}

function AiManagement() {
  const { t } = useTranslation();
  const [tab, setTab] = useState<TabId>('features');
  const overview = useGetAiOverview({ query: { staleTime: 15_000 } });

  return (
    <div className={adminStyles.page} data-cy="admin-ai">
      <h1 className={adminStyles.title} data-cy="admin-ai-title">
        {t('admin.ai.title')}
      </h1>
      <p className={adminStyles.lead}>{t('admin.ai.lead')}</p>

      {overview.isPending ? (
        <SkeletonGroup label={t('common.loading')} className={styles.stats} data-cy="admin-ai-overview-loading">
          <Skeleton shape="block" />
          <Skeleton shape="block" />
        </SkeletonGroup>
      ) : overview.isError ? (
        <QueryErrorView
          error={overview.error}
          onRetry={() => {
            void overview.refetch();
          }}
        />
      ) : (
        <AiOverview overview={overview.data} />
      )}

      <Tabs
        label={t('admin.ai.tabsLabel')}
        value={tab}
        onChange={setTab}
        data-cy="admin-ai-tabs"
        tabDataCy="admin-ai-tab"
        items={[
          { id: 'features', label: t('admin.ai.tabs.features'), content: <FeaturesTab /> },
          { id: 'models', label: t('admin.ai.tabs.models'), content: <ModelsTab /> },
          { id: 'usage', label: t('admin.ai.tabs.usage'), content: <UsageTab /> },
          { id: 'settings', label: t('admin.ai.tabs.settings'), content: <SettingsTab /> },
          { id: 'history', label: t('admin.ai.tabs.history'), content: <HistoryTab /> },
        ]}
      />
    </div>
  );
}
