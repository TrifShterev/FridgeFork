import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetFeatureSwitchQueryKey,
  useGetFeatureSwitch,
  useListRetailerOrganizationOptions,
  useSetFeatureSwitch,
  useSetOrganizationFeatureOverride,
} from '../../../api/generated/endpoints/admin/admin';
import { getGetCurrentUserQueryKey } from '../../../api/generated/endpoints/me/me';
import { FeatureSource } from '../../../api/generated/model/featureSource';
import type { FeatureSwitchDto } from '../../../api/generated/model/featureSwitchDto';
import { OrganizationFeatureMode } from '../../../api/generated/model/organizationFeatureMode';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { invalidatePlans } from '../../../lib/usePlanPrices';
import { Button } from '../../../ui/Button/Button';
import { formatDate } from '../../../ui/format';
import { Input } from '../../../ui/Input/Input';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import adminStyles from '../Admin.module.css';
import { describeAdminError } from '../adminErrors';
import userStyles from '../AdminUsers.module.css';
import styles from './Features.module.css';

/** Feature keys served by `/admin/features/{key}`, each with its i18n title and description. */
const FEATURES = [
  { key: 'smart-basket', title: 'admin.features.smartBasket.title', description: 'admin.features.smartBasket.description' },
  { key: 'nutrition', title: 'admin.features.nutrition.title', description: 'admin.features.nutrition.description' },
] as const;

/** Admin → Feature switches: one card per feature (Smart Shopping Basket, Nutrition) with a global on/off and per-company overrides. */
export function FeaturesPage() {
  const { t } = useTranslation();

  return (
    <div className={adminStyles.page} data-cy="admin-features-page">
      <h1 className={adminStyles.title} data-cy="admin-features-title">
        {t('admin.features.title')}
      </h1>
      <p className={adminStyles.lead}>{t('admin.features.lead')}</p>
      {FEATURES.map((item) => (
        <FeatureCard key={item.key} featureKey={item.key} titleKey={item.title} descriptionKey={item.description} />
      ))}
    </div>
  );
}

interface FeatureCardProps {
  featureKey: string;
  titleKey: 'admin.features.smartBasket.title' | 'admin.features.nutrition.title';
  descriptionKey: 'admin.features.smartBasket.description' | 'admin.features.nutrition.description';
}

function FeatureCard({ featureKey, titleKey, descriptionKey }: FeatureCardProps) {
  const { t } = useTranslation();
  const feature = useGetFeatureSwitch(featureKey, { query: { staleTime: 10_000 } });

  if (feature.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={adminStyles.listSkeleton} data-cy={`admin-features-${featureKey}-loading`}>
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (feature.isError) {
    return (
      <QueryErrorView
        error={feature.error}
        onRetry={() => {
          void feature.refetch();
        }}
      />
    );
  }
  return <FeatureCardBody featureKey={featureKey} titleKey={titleKey} descriptionKey={descriptionKey} data={feature.data} />;
}

function FeatureCardBody({ featureKey, titleKey, descriptionKey, data }: FeatureCardProps & { data: FeatureSwitchDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const setGlobal = useSetFeatureSwitch();
  const setOrg = useSetOrganizationFeatureOverride();
  const [error, setError] = useState<string | null>(null);
  const [orgSearch, setOrgSearch] = useState('');
  const debouncedSearch = useDebouncedValue(orgSearch.trim(), 300);
  const [newOrgId, setNewOrgId] = useState('');
  const [newMode, setNewMode] = useState<OrganizationFeatureMode>(OrganizationFeatureMode.on);
  const organizations = useListRetailerOrganizationOptions(
    { q: debouncedSearch === '' ? undefined : debouncedSearch, limit: 20 },
    { query: { staleTime: 30_000 } },
  );

  const saved = (updated: FeatureSwitchDto) => {
    setError(null);
    queryClient.setQueryData(getGetFeatureSwitchQueryKey(featureKey), updated);
    void queryClient.invalidateQueries({ queryKey: getGetFeatureSwitchQueryKey(featureKey) });
    void queryClient.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() });
    invalidatePlans(queryClient);
    toast.show({ message: t('admin.features.saved'), tone: 'success', 'data-cy': 'admin-features-saved-toast' });
  };
  const failed = (failure: unknown) => {
    setError(describeAdminError(t, failure));
  };

  const toggle = () => {
    setGlobal.mutate({ key: featureKey, data: { enabled: !data.enabled } }, { onSuccess: saved, onError: failed });
  };

  const changeMode = (organizationId: string, mode: OrganizationFeatureMode, after?: () => void) => {
    setOrg.mutate(
      { key: featureKey, organizationId, data: { mode } },
      {
        onSuccess: (updated) => {
          saved(updated);
          after?.();
        },
        onError: failed,
      },
    );
  };

  const modeOptions = [
    { value: OrganizationFeatureMode.inherit, label: t('admin.features.mode.inherit') },
    { value: OrganizationFeatureMode.on, label: t('admin.features.mode.on') },
    { value: OrganizationFeatureMode.off, label: t('admin.features.mode.off') },
  ];
  const addModeOptions = modeOptions.filter((option) => option.value !== OrganizationFeatureMode.inherit);
  const organizationOptions = [
    { value: '', label: t('admin.features.chooseCompany'), disabled: true },
    ...(organizations.data?.items ?? []).map((item) => ({
      value: item.id,
      label: item.isActive ? item.name : `${item.name} (${t('admin.features.deactivated')})`,
    })),
  ];

  return (
    <section className={styles.card} aria-labelledby={`admin-features-${featureKey}-title`} data-cy={`admin-features-${featureKey}`}>
      <div>
        <h2 id={`admin-features-${featureKey}-title`} className={styles.cardTitle}>
          {t(titleKey)}
        </h2>
        <p className={adminStyles.lead}>{t(descriptionKey)}</p>
      </div>

      <div className={styles.section}>
        <div className={styles.globalRow}>
          <span id={`admin-features-${featureKey}-global-label`} className={styles.switchLabel}>
            {t('admin.features.global')}
          </span>
          <button
            type="button"
            role="switch"
            aria-checked={data.enabled}
            aria-labelledby={`admin-features-${featureKey}-global-label`}
            className={styles.switch}
            disabled={setGlobal.isPending}
            onClick={toggle}
            data-cy="admin-features-global-toggle"
          >
            <span className={styles.knob} aria-hidden="true" />
          </button>
          <Tag tone={data.enabled ? 'success' : 'neutral'}>{data.enabled ? t('admin.features.on') : t('admin.features.off')}</Tag>
        </div>
        <p className={adminStyles.hint} data-cy="admin-features-global-source">
          {data.source === FeatureSource.admin && data.updatedAt !== null
            ? t('admin.features.sourceAdmin', { date: formatDate(lang, data.updatedAt) })
            : t('admin.features.sourceConfiguration', {
                state: data.configurationEnabled ? t('admin.features.on') : t('admin.features.off'),
              })}
        </p>
      </div>

      <div className={styles.section}>
        <h3 className={styles.sectionTitle}>{t('admin.features.companies')}</h3>
        <p className={adminStyles.hint}>{t('admin.features.companiesNote')}</p>
        {data.organizations.length === 0 ? (
          <p className={adminStyles.empty} data-cy="admin-features-org-empty">
            {t('admin.features.noOverrides')}
          </p>
        ) : (
          <ul className={adminStyles.rows} data-cy="admin-features-org-list">
            {data.organizations.map((org) => (
              <li key={org.organizationId} className={styles.orgRow} data-cy="admin-features-org-row">
                <div className={adminStyles.rowMain}>
                  <span className={adminStyles.rowTitle}>{org.organizationName}</span>
                  <p className={adminStyles.rowMeta}>
                    {org.enabled ? t('admin.features.mode.on') : t('admin.features.mode.off')}
                    {' · '}
                    {t('admin.features.updatedOn', { date: formatDate(lang, org.updatedAt) })}
                  </p>
                </div>
                {org.isDeactivated ? <Tag tone="neutral">{t('admin.features.deactivated')}</Tag> : null}
                <Select
                  className={styles.orgSelect}
                  label={t('admin.features.modeFor', { name: org.organizationName })}
                  value={org.enabled ? OrganizationFeatureMode.on : OrganizationFeatureMode.off}
                  options={modeOptions}
                  disabled={setOrg.isPending}
                  onChange={(event) => {
                    const mode = modeOptions.find((option) => option.value === event.target.value);
                    if (mode) changeMode(org.organizationId, mode.value);
                  }}
                  data-cy="admin-features-org-mode"
                />
              </li>
            ))}
          </ul>
        )}

        <div className={styles.addForm}>
          <Input
            label={t('admin.features.companySearch')}
            type="search"
            value={orgSearch}
            maxLength={100}
            autoComplete="off"
            onChange={(event) => {
              setOrgSearch(event.target.value);
            }}
            data-cy="admin-features-org-add-search"
          />
          <Select
            label={t('admin.features.addCompany')}
            value={newOrgId}
            options={organizationOptions}
            onChange={(event) => {
              setNewOrgId(event.target.value);
            }}
            data-cy="admin-features-org-add-picker"
          />
          <Select
            label={t('admin.features.addMode')}
            value={newMode}
            options={addModeOptions}
            onChange={(event) => {
              setNewMode(event.target.value === OrganizationFeatureMode.off ? OrganizationFeatureMode.off : OrganizationFeatureMode.on);
            }}
            data-cy="admin-features-org-add-mode"
          />
          {error ? (
            <p className={userStyles.formError} role="alert" data-cy="admin-features-error">
              {error}
            </p>
          ) : null}
          <div className={userStyles.formActions}>
            <Button
              variant="primary"
              size="md"
              disabled={newOrgId === ''}
              loading={setOrg.isPending}
              onClick={() => {
                changeMode(newOrgId, newMode, () => {
                  setNewOrgId('');
                });
              }}
              data-cy="admin-features-org-add-save"
            >
              {t('admin.features.save')}
            </Button>
          </div>
        </div>
      </div>
    </section>
  );
}
