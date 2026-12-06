import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useListAiFeatures } from '../../../api/generated/endpoints/admin/admin';
import type { AiFeatureDto } from '../../../api/generated/model/aiFeatureDto';
import { AiExecutionMode } from '../../../api/generated/model/aiExecutionMode';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { Button } from '../../../ui/Button/Button';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import styles from './Ai.module.css';
import { featureDescription, featureName, useAiFormat, type AiFormat } from './aiShared';
import { FeatureEditor } from './FeatureEditor';

/** One card per AI feature: its route, state and the last 24 hours. */
export function FeaturesTab() {
  const { t } = useTranslation();
  const features = useListAiFeatures({ query: { staleTime: 15_000 } });
  const format = useAiFormat();
  const [editing, setEditing] = useState<AiFeatureDto | null>(null);

  if (features.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.grid} data-cy="admin-ai-features-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (features.isError) {
    return (
      <QueryErrorView
        error={features.error}
        onRetry={() => {
          void features.refetch();
        }}
      />
    );
  }

  return (
    <div className={styles.stack} data-cy="admin-ai-features">
      <p className={styles.hint}>{t('admin.ai.features.lead')}</p>
      <div className={styles.grid}>
        {features.data.items.map((feature) => (
          <FeatureCard
            key={feature.key}
            feature={feature}
            format={format}
            onEdit={() => {
              setEditing(feature);
            }}
          />
        ))}
      </div>
      {editing ? (
        <FeatureEditor
          key={`${editing.key}-${editing.rowVersion}`}
          feature={editing}
          onClose={() => {
            setEditing(null);
          }}
        />
      ) : null}
    </div>
  );
}

function FeatureCard({ feature, format, onEdit }: { feature: AiFeatureDto; format: AiFormat; onEdit: () => void }) {
  const { t } = useTranslation();
  const usage = feature.last24h;
  const description = featureDescription(t, feature.key);
  return (
    <article
      className={`${styles.card} ${feature.enabled ? '' : styles.cardOff}`}
      aria-labelledby={`admin-ai-feature-title-${feature.key}`}
      data-cy={`admin-ai-feature-${feature.key}`}
    >
      <div className={styles.cardHead}>
        <h3 id={`admin-ai-feature-title-${feature.key}`} className={styles.cardTitle} data-cy={`admin-ai-feature-${feature.key}-name`}>
          {featureName(t, feature.key)}
        </h3>
        <div className={styles.tags}>
          <Tag tone={feature.enabled ? 'success' : 'neutral'} data-cy={`admin-ai-feature-${feature.key}-enabled`}>
            {feature.enabled ? t('admin.ai.features.enabled') : t('admin.ai.features.disabled')}
          </Tag>
          <Tag tone="diet" data-cy={`admin-ai-feature-${feature.key}-mode`}>
            {feature.mode === AiExecutionMode.batch ? t('admin.ai.features.modeBatch') : t('admin.ai.features.modeSync')}
          </Tag>
          {feature.userFacing ? <Tag tone="notice">{t('admin.ai.features.userFacing')}</Tag> : null}
          {feature.needsImage ? <Tag tone="notice">{t('admin.ai.features.image')}</Tag> : null}
          {feature.existing ? <Tag tone="pantry" data-cy={`admin-ai-feature-${feature.key}-existing`}>{t('admin.ai.features.existing')}</Tag> : null}
          {feature.notBuilt ? <Tag tone="missing" data-cy={`admin-ai-feature-${feature.key}-not-built`}>{t('admin.ai.features.notBuilt')}</Tag> : null}
        </div>
      </div>
      {description ? <p className={styles.hint}>{description}</p> : null}
      <div className={styles.route}>
        <span data-cy={`admin-ai-feature-${feature.key}-primary`}>
          {t('admin.ai.features.primary')}: <span className={styles.slug}>{feature.primary.slug}</span>
        </span>
        <span data-cy={`admin-ai-feature-${feature.key}-fallback`}>
          {t('admin.ai.features.fallback')}:{' '}
          {feature.fallback ? <span className={styles.slug}>{feature.fallback.slug}</span> : t('admin.ai.features.noFallback')}
        </span>
      </div>
      <div className={styles.metrics} data-cy={`admin-ai-feature-${feature.key}-usage`}>
        <span>{t('admin.ai.features.calls24h', { value: format.int(usage.calls) })}</span>
        <span>{t('admin.ai.features.errorRate', { value: format.percent(usage.errorRate) })}</span>
        <span>{t('admin.ai.features.fallbackRate', { value: format.percent(usage.fallbackRate) })}</span>
      </div>
      {feature.notBuilt ? null : (
        <div className={styles.actions}>
          <Button variant="secondary" size="sm" onClick={onEdit} data-cy={`admin-ai-feature-${feature.key}-edit`}>
            {t('admin.ai.features.edit')}
          </Button>
        </div>
      )}
    </article>
  );
}
