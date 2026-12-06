import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useListAiModels, useRefreshAiModel, useUpdateAiModel } from '../../../api/generated/endpoints/admin/admin';
import type { AiModelDto } from '../../../api/generated/model/aiModelDto';
import { AiModelSource } from '../../../api/generated/model/aiModelSource';
import { AiModelRole } from '../../../api/generated/model/aiModelRole';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { Button } from '../../../ui/Button/Button';
import { PlusIcon } from '../../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import styles from './Ai.module.css';
import { CatalogueDialog } from './CatalogueDialog';
import { EditModelDialog, RemoveModelDialog, TestModelDialog } from './ModelDialogs';
import { describeAiError, featureName, invalidateAi, slugSafe, useAiFormat, type AiFormat } from './aiShared';

type Dialog =
  | { kind: 'catalogue' }
  | { kind: 'test' | 'edit' | 'remove'; model: AiModelDto }
  | null;

/** The model registry: capabilities, prices, assignments and the latest tests, with the row actions. */
export function ModelsTab() {
  const { t } = useTranslation();
  const models = useListAiModels({ query: { staleTime: 15_000 } });
  const format = useAiFormat();
  const [dialog, setDialog] = useState<Dialog>(null);
  const close = () => {
    setDialog(null);
  };

  if (models.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.stack} data-cy="admin-ai-models-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (models.isError) {
    return (
      <QueryErrorView
        error={models.error}
        onRetry={() => {
          void models.refetch();
        }}
      />
    );
  }

  return (
    <div className={styles.stack} data-cy="admin-ai-models">
      <div className={styles.toolbar}>
        <Button
          iconStart={<PlusIcon size={18} />}
          onClick={() => {
            setDialog({ kind: 'catalogue' });
          }}
          data-cy="admin-ai-models-add"
        >
          {t('admin.ai.models.add')}
        </Button>
        <p className={styles.hint}>{t('admin.ai.models.lead')}</p>
      </div>
      {models.data.items.length === 0 ? (
        <p className={styles.empty} data-cy="admin-ai-models-empty">
          {t('admin.ai.models.empty')}
        </p>
      ) : (
        <div className={styles.scroll} tabIndex={0} role="region" aria-label={t('admin.ai.models.tableLabel')}>
          <table className={styles.table} data-cy="admin-ai-models-table">
            <thead>
              <tr>
                <th scope="col">{t('admin.ai.models.model')}</th>
                <th scope="col">{t('admin.ai.models.context')}</th>
                <th scope="col">{t('admin.ai.models.modalities')}</th>
                <th scope="col" className={styles.num}>
                  {t('admin.ai.models.promptPrice')}
                </th>
                <th scope="col" className={styles.num}>
                  {t('admin.ai.models.completionPrice')}
                </th>
                <th scope="col">{t('admin.ai.models.assigned')}</th>
                <th scope="col">{t('admin.ai.models.tests')}</th>
                <th scope="col">{t('admin.ai.models.actions')}</th>
              </tr>
            </thead>
            <tbody>
              {models.data.items.map((model) => (
                <ModelRow
                  key={model.id}
                  model={model}
                  format={format}
                  onDialog={(kind) => {
                    setDialog({ kind, model });
                  }}
                />
              ))}
            </tbody>
          </table>
        </div>
      )}
      {dialog?.kind === 'catalogue' ? <CatalogueDialog onClose={close} /> : null}
      {dialog?.kind === 'test' ? <TestModelDialog model={dialog.model} onClose={close} /> : null}
      {dialog?.kind === 'edit' ? <EditModelDialog model={dialog.model} onClose={close} /> : null}
      {dialog?.kind === 'remove' ? <RemoveModelDialog model={dialog.model} onClose={close} /> : null}
    </div>
  );
}

function ModelRow({ model, format, onDialog }: { model: AiModelDto; format: AiFormat; onDialog: (kind: 'test' | 'edit' | 'remove') => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const update = useUpdateAiModel();
  const refresh = useRefreshAiModel();
  const cy = `admin-ai-model-${slugSafe(model.slug)}`;
  const caps = model.capabilities;

  const toggle = () => {
    update.mutate(
      { id: model.id, data: { enabled: !model.enabled, displayName: null, sendsTemperature: null, disableReasoning: null, rowVersion: model.rowVersion } },
      {
        onSuccess: () => {
          void invalidateAi(queryClient);
        },
        onError: (error) => {
          toast.show({ message: describeAiError(t, error), tone: 'error', 'data-cy': 'admin-ai-model-error-toast' });
          void invalidateAi(queryClient);
        },
      },
    );
  };
  const doRefresh = () => {
    refresh.mutate(
      { id: model.id },
      {
        onSuccess: () => {
          void invalidateAi(queryClient);
          toast.show({ message: t('admin.ai.models.refreshed', { slug: model.slug }), tone: 'success', 'data-cy': 'admin-ai-model-refreshed-toast' });
        },
        onError: (error) => {
          toast.show({ message: describeAiError(t, error), tone: 'error', 'data-cy': 'admin-ai-model-error-toast' });
        },
      },
    );
  };

  return (
    <tr data-cy={cy}>
      <th scope="row">
        <div data-cy={`${cy}-name`}>{model.displayName}</div>
        <div className={`${styles.slug} ${styles.hint}`} data-cy={`${cy}-slug`}>
          {model.slug}
        </div>
        <div className={styles.tags}>
          <Tag tone={model.source === AiModelSource.seeded ? 'pantry' : 'diet'} data-cy={`${cy}-source`}>
            {model.source === AiModelSource.seeded ? t('admin.ai.models.sourceSeeded') : t('admin.ai.models.sourceAdded')}
          </Tag>
          <Tag tone={model.enabled ? 'success' : 'neutral'} data-cy={`${cy}-enabled`}>
            {model.enabled ? t('admin.ai.models.enabled') : t('admin.ai.models.disabled')}
          </Tag>
          {model.batchCapable ? <Tag tone="notice" data-cy={`${cy}-batch`}>{t('admin.ai.models.batchCapable')}</Tag> : null}
        </div>
      </th>
      <td className={styles.nowrap}>{caps.contextLength === null ? '–' : format.int(caps.contextLength)}</td>
      <td>{caps.known ? caps.inputModalities.join(', ') : t('admin.ai.models.unknownCapabilities')}</td>
      <td className={styles.num}>{format.price(model.pricing.promptPerMillionUsd)}</td>
      <td className={styles.num}>{format.price(model.pricing.completionPerMillionUsd)}</td>
      <td data-cy={`${cy}-assigned`}>
        {model.assignedTo.length === 0
          ? '–'
          : model.assignedTo.map((assignment) => (
              <div key={`${assignment.featureKey}-${assignment.role}`}>
                {featureName(t, assignment.featureKey)} (
                {assignment.role === AiModelRole.primary ? t('admin.ai.features.primary') : t('admin.ai.features.fallback')})
              </div>
            ))}
      </td>
      <td data-cy={`${cy}-tests`}>
        {model.latestTests.length === 0
          ? t('admin.ai.models.neverTested')
          : model.latestTests.map((run) => (
              <div key={run.id}>
                {featureName(t, run.featureKey)}:{' '}
                <span className={run.passed ? styles.pass : styles.fail}>
                  {run.passed ? t('admin.ai.test.passed') : t('admin.ai.test.failed')}
                </span>{' '}
                {format.dateTime(run.createdAt)}
              </div>
            ))}
      </td>
      <td>
        <div className={styles.rowActions}>
          <Button variant="secondary" size="sm" onClick={() => { onDialog('test'); }} data-cy={`${cy}-test`}>
            {t('admin.ai.models.test')}
          </Button>
          <Button variant="secondary" size="sm" loading={refresh.isPending} onClick={doRefresh} data-cy={`${cy}-refresh`}>
            {t('admin.ai.models.refresh')}
          </Button>
          <Button variant="secondary" size="sm" loading={update.isPending} onClick={toggle} data-cy={`${cy}-toggle`}>
            {model.enabled ? t('admin.ai.models.disable') : t('admin.ai.models.enable')}
          </Button>
          <Button variant="secondary" size="sm" onClick={() => { onDialog('edit'); }} data-cy={`${cy}-edit`}>
            {t('admin.ai.models.edit')}
          </Button>
          <Button variant="danger" size="sm" onClick={() => { onDialog('remove'); }} data-cy={`${cy}-remove`}>
            {t('admin.ai.models.remove')}
          </Button>
        </div>
      </td>
    </tr>
  );
}
