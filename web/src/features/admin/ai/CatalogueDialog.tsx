import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAddAiModel, useListAiCatalogue } from '../../../api/generated/endpoints/admin/admin';
import type { AiCatalogueModelDto } from '../../../api/generated/model/aiCatalogueModelDto';
import type { ListAiCatalogueParams } from '../../../api/generated/model/listAiCatalogueParams';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import adminStyles from '../Admin.module.css';
import styles from './Ai.module.css';
import { describeAiError, invalidateAi, slugSafe, useAiFormat } from './aiShared';

const TAKE = 50;
type BatchFilter = 'any' | 'batch' | 'sync';

/** "Add from OpenRouter": search the provider's catalogue and register a model (the registry then tests and assigns it). */
export function CatalogueDialog({ onClose }: { onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const format = useAiFormat();
  const add = useAddAiModel();
  const [search, setSearch] = useState('');
  const [image, setImage] = useState(false);
  const [batch, setBatch] = useState<BatchFilter>('any');
  const [addingSlug, setAddingSlug] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const debounced = useDebouncedValue(search.trim(), 300);

  const params: ListAiCatalogueParams = {
    take: TAKE,
    ...(debounced ? { search: debounced } : {}),
    ...(image ? { input: 'image' } : {}),
    ...(batch === 'any' ? {} : { batch: batch === 'batch' }),
  };
  const catalogue = useListAiCatalogue(params, { query: { placeholderData: keepPreviousData, staleTime: 60_000 } });

  const doAdd = (model: AiCatalogueModelDto) => {
    setError(null);
    setAddingSlug(model.slug);
    add.mutate(
      { data: { slug: model.slug, displayName: null, enabled: null } },
      {
        onSuccess: () => {
          void invalidateAi(queryClient);
          toast.show({ message: t('admin.ai.catalogue.added', { slug: model.slug }), tone: 'success', 'data-cy': 'admin-ai-catalogue-added-toast' });
        },
        onError: (failure) => {
          setError(describeAiError(t, failure));
        },
        onSettled: () => {
          setAddingSlug(null);
        },
      },
    );
  };

  return (
    <Modal open onClose={onClose} title={t('admin.ai.catalogue.title')} description={t('admin.ai.catalogue.body')} className={styles.wideDialog} data-cy="admin-ai-catalogue">
      <div className={styles.form}>
        <div className={styles.toolbar} role="search">
          <Input
            label={t('admin.ai.catalogue.search')}
            type="search"
            value={search}
            autoComplete="off"
            onChange={(event) => {
              setSearch(event.target.value);
            }}
            data-cy="admin-ai-catalogue-search"
          />
          <Select
            label={t('admin.ai.catalogue.mode')}
            value={batch}
            options={[
              { value: 'any', label: t('admin.ai.catalogue.modeAny') },
              { value: 'batch', label: t('admin.ai.catalogue.modeBatch') },
              { value: 'sync', label: t('admin.ai.catalogue.modeSync') },
            ]}
            onChange={(event) => {
              setBatch(event.target.value === 'batch' ? 'batch' : event.target.value === 'sync' ? 'sync' : 'any');
            }}
            data-cy="admin-ai-catalogue-mode"
          />
          <Checkbox checked={image} onChange={setImage} label={t('admin.ai.catalogue.imageInput')} data-cy="admin-ai-catalogue-image" />
        </div>

        {error ? (
          <p className={adminStyles.warnText} role="alert" data-cy="admin-ai-catalogue-error">
            {error}
          </p>
        ) : null}

        {catalogue.isPending ? (
          <SkeletonGroup label={t('common.loading')} className={styles.stack} data-cy="admin-ai-catalogue-loading">
            <Skeleton shape="block" />
            <Skeleton shape="block" />
          </SkeletonGroup>
        ) : catalogue.isError ? (
          <div className={adminStyles.bannerError} role="alert" data-cy="admin-ai-catalogue-load-error">
            <span>{describeAiError(t, catalogue.error)}</span>
            <Button
              variant="secondary"
              size="sm"
              onClick={() => {
                void catalogue.refetch();
              }}
              data-cy="admin-ai-catalogue-retry"
            >
              {t('errors.retry')}
            </Button>
          </div>
        ) : catalogue.data.items.length === 0 ? (
          <p className={styles.empty} data-cy="admin-ai-catalogue-empty">
            {t('admin.ai.catalogue.empty')}
          </p>
        ) : (
          <>
            <p className={styles.hint} data-cy="admin-ai-catalogue-count">
              {t('admin.ai.catalogue.count', { shown: format.int(catalogue.data.items.length), total: format.int(catalogue.data.total) })}
            </p>
            <ul className={styles.catalogueRows} aria-busy={catalogue.isPlaceholderData} data-cy="admin-ai-catalogue-list">
              {catalogue.data.items.map((model) => {
                const cy = `admin-ai-catalogue-row-${slugSafe(model.slug)}`;
                const added = model.registeredModelId !== null;
                return (
                  <li key={model.slug} className={styles.catalogueRow} data-cy={cy}>
                    <div className={styles.catalogueMain}>
                      <strong>{model.name}</strong>
                      <span className={styles.slug}>{model.slug}</span>
                      <span>
                        {model.capabilities.contextLength === null
                          ? t('admin.ai.catalogue.contextUnknown')
                          : t('admin.ai.catalogue.context', { value: format.int(model.capabilities.contextLength) })}
                        {' · '}
                        {model.capabilities.inputModalities.join(', ')}
                      </span>
                      <span>
                        {t('admin.ai.catalogue.prices', {
                          prompt: format.price(model.pricing.promptPerMillionUsd),
                          completion: format.price(model.pricing.completionPerMillionUsd),
                        })}
                      </span>
                      <div className={styles.tags}>
                        {model.capabilities.supportsStructuredOutputs ? <Tag tone="success">{t('admin.ai.catalogue.structured')}</Tag> : null}
                        {model.capabilities.acceptsImages ? <Tag tone="notice">{t('admin.ai.features.image')}</Tag> : null}
                        {model.batchCapable ? <Tag tone="diet">{t('admin.ai.models.batchCapable')}</Tag> : null}
                        {model.isBatchSlug ? <Tag tone="diet">{t('admin.ai.catalogue.batchId')}</Tag> : null}
                      </div>
                    </div>
                    {added ? (
                      <Tag tone="pantry" data-cy={`${cy}-added`}>
                        {t('admin.ai.catalogue.alreadyAdded')}
                      </Tag>
                    ) : (
                      <Button size="sm" loading={addingSlug === model.slug} disabled={addingSlug !== null} onClick={() => { doAdd(model); }} data-cy={`${cy}-add`}>
                        {t('admin.ai.catalogue.add')}
                      </Button>
                    )}
                  </li>
                );
              })}
            </ul>
          </>
        )}
        <div className={styles.dialogActions}>
          <Button variant="ghost" onClick={onClose} data-cy="admin-ai-catalogue-close-button">
            {t('common.close')}
          </Button>
        </div>
      </div>
    </Modal>
  );
}
