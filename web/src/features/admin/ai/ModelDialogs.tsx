import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useListAiFeatures, useRemoveAiModel, useRunAiModelTest, useUpdateAiModel } from '../../../api/generated/endpoints/admin/admin';
import type { AiModelDto } from '../../../api/generated/model/aiModelDto';
import type { AiModelTestRunDto } from '../../../api/generated/model/aiModelTestRunDto';
import { isApiError } from '../../../api/problem';
import { Button } from '../../../ui/Button/Button';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { Skeleton } from '../../../ui/Skeleton/Skeleton';
import { useToast } from '../../../ui/Toast/toastContext';
import adminStyles from '../Admin.module.css';
import styles from './Ai.module.css';
import { TestRunSummary } from './AiParts';
import { describeAiError, featureName, invalidateAi, isConfigChanged, slugSafe } from './aiShared';

/** Run a canary test of a model against one feature and show the result. */
export function TestModelDialog({ model, onClose }: { model: AiModelDto; onClose: () => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const features = useListAiFeatures({ query: { staleTime: 15_000 } });
  const run = useRunAiModelTest();
  const testable = (features.data?.items ?? []).filter((feature) => feature.testable && !feature.notBuilt);
  const [chosen, setChosen] = useState('');
  const featureKey = chosen !== '' ? chosen : (testable[0]?.key ?? '');
  const [result, setResult] = useState<AiModelTestRunDto | null>(null);
  const [error, setError] = useState<string | null>(null);
  const cy = `admin-ai-model-${slugSafe(model.slug)}`;

  const start = () => {
    setError(null);
    setResult(null);
    run.mutate(
      { id: model.id, data: { featureKey } },
      {
        onSuccess: (response) => {
          setResult(response);
          void invalidateAi(queryClient);
        },
        onError: (failure) => {
          setError(describeAiError(t, failure));
        },
      },
    );
  };

  return (
    <Modal open onClose={onClose} title={t('admin.ai.models.testTitle', { name: model.displayName })} data-cy={`${cy}-test-dialog`}>
      <div className={styles.form}>
        <p className={styles.hint}>{t('admin.ai.models.testBody')}</p>
        {features.isPending ? (
          <Skeleton shape="block" />
        ) : (
          <Select
            label={t('admin.ai.models.testFeature')}
            value={featureKey}
            options={testable.map((feature) => ({ value: feature.key, label: featureName(t, feature.key) }))}
            onChange={(event) => {
              setChosen(event.target.value);
            }}
            data-cy={`${cy}-test-feature`}
          />
        )}
        {result ? (
          <p className={styles.testBox} role="status" data-cy={`${cy}-test-result`}>
            <TestRunSummary run={result} data-cy={`${cy}-test-summary`} />
          </p>
        ) : null}
        {error ? (
          <p className={adminStyles.warnText} role="alert" data-cy={`${cy}-test-error`}>
            {error}
          </p>
        ) : null}
        <div className={styles.dialogActions}>
          <Button variant="ghost" onClick={onClose} data-cy={`${cy}-test-close`}>
            {t('common.close')}
          </Button>
          <Button loading={run.isPending} disabled={featureKey === ''} onClick={start} data-cy={`${cy}-test-run`}>
            {t('admin.ai.models.runTest')}
          </Button>
        </div>
      </div>
    </Modal>
  );
}

/** Edit the display name and the two request flags of a model. */
export function EditModelDialog({ model, onClose }: { model: AiModelDto; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const update = useUpdateAiModel();
  const [name, setName] = useState(model.displayName);
  const [sendsTemperature, setSendsTemperature] = useState(model.sendsTemperature);
  const [disableReasoning, setDisableReasoning] = useState(model.disableReasoning);
  const [error, setError] = useState<{ message: string; stale: boolean } | null>(null);
  const cy = `admin-ai-model-${slugSafe(model.slug)}`;
  const dirty = name !== model.displayName || sendsTemperature !== model.sendsTemperature || disableReasoning !== model.disableReasoning;
  const nameInvalid = name.trim() === '' || name.length > 200;

  const save = () => {
    setError(null);
    update.mutate(
      {
        id: model.id,
        data: {
          enabled: null,
          displayName: name.trim(),
          sendsTemperature,
          disableReasoning,
          rowVersion: model.rowVersion,
        },
      },
      {
        onSuccess: () => {
          void invalidateAi(queryClient);
          toast.show({ message: t('admin.ai.models.saved'), tone: 'success', 'data-cy': 'admin-ai-model-saved-toast' });
          onClose();
        },
        onError: (failure) => {
          setError({ message: describeAiError(t, failure), stale: isConfigChanged(failure) });
        },
      },
    );
  };

  return (
    <Modal open onClose={onClose} title={t('admin.ai.models.editTitle', { name: model.displayName })} dirty={dirty} confirmCloseWhenDirty data-cy={`${cy}-edit-dialog`}>
      <form
        className={styles.form}
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          if (!nameInvalid) save();
        }}
      >
        <Input
          label={t('admin.ai.models.displayName')}
          value={name}
          maxLength={200}
          onChange={(event) => {
            setName(event.target.value);
          }}
          {...(nameInvalid ? { error: t('admin.ai.models.nameRequired') } : {})}
          data-cy={`${cy}-edit-name`}
        />
        <Checkbox
          checked={sendsTemperature}
          onChange={setSendsTemperature}
          label={t('admin.ai.models.sendsTemperature')}
          description={t('admin.ai.models.sendsTemperatureHint')}
          data-cy={`${cy}-edit-sends-temperature`}
        />
        <Checkbox
          checked={disableReasoning}
          onChange={setDisableReasoning}
          label={t('admin.ai.models.disableReasoning')}
          description={t('admin.ai.models.disableReasoningHint')}
          data-cy={`${cy}-edit-disable-reasoning`}
        />
        {error ? (
          <div className={adminStyles.bannerError} role="alert" data-cy={`${cy}-edit-error`}>
            <span>{error.message}</span>
            {error.stale ? (
              <Button
                variant="secondary"
                size="sm"
                onClick={() => {
                  void invalidateAi(queryClient);
                  onClose();
                }}
                data-cy={`${cy}-edit-reload`}
              >
                {t('admin.ai.editor.reload')}
              </Button>
            ) : null}
          </div>
        ) : null}
        <div className={styles.dialogActions}>
          <Button variant="ghost" onClick={onClose} data-cy={`${cy}-edit-cancel`}>
            {t('common.cancel')}
          </Button>
          <Button type="submit" loading={update.isPending} disabled={!dirty || nameInvalid} data-cy={`${cy}-edit-save`}>
            {t('admin.ai.editor.save')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

/** Confirm removing a model; a model still assigned answers 409 and the features using it are listed. */
export function RemoveModelDialog({ model, onClose }: { model: AiModelDto; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const remove = useRemoveAiModel();
  const cancelRef = useRef<HTMLButtonElement>(null);
  const [error, setError] = useState<string | null>(null);
  const [inUse, setInUse] = useState(false);
  const cy = `admin-ai-model-${slugSafe(model.slug)}`;

  const confirm = () => {
    setError(null);
    remove.mutate(
      { id: model.id },
      {
        onSuccess: () => {
          void invalidateAi(queryClient);
          toast.show({ message: t('admin.ai.models.removed', { slug: model.slug }), tone: 'success', 'data-cy': 'admin-ai-model-removed-toast' });
          onClose();
        },
        onError: (failure) => {
          setInUse(isApiError(failure) && failure.problem.code === 'ai-model-in-use');
          setError(describeAiError(t, failure));
          void invalidateAi(queryClient);
        },
      },
    );
  };

  return (
    <Modal
      open
      onClose={onClose}
      title={t('admin.ai.models.removeTitle', { name: model.displayName })}
      description={t('admin.ai.models.removeBody', { slug: model.slug })}
      initialFocusRef={cancelRef}
      data-cy={`${cy}-remove-dialog`}
    >
      <div className={styles.form}>
        {error ? (
          <div className={adminStyles.bannerError} role="alert" data-cy={`${cy}-remove-error`}>
            <span>{error}</span>
            {inUse && model.assignedTo.length > 0 ? (
              <ul data-cy={`${cy}-remove-features`}>
                {model.assignedTo.map((assignment) => (
                  <li key={`${assignment.featureKey}-${assignment.role}`}>{featureName(t, assignment.featureKey)}</li>
                ))}
              </ul>
            ) : null}
          </div>
        ) : null}
        <div className={styles.dialogActions}>
          <Button ref={cancelRef} variant="ghost" onClick={onClose} data-cy={`${cy}-remove-cancel`}>
            {t('common.cancel')}
          </Button>
          <Button variant="danger" loading={remove.isPending} onClick={confirm} data-cy={`${cy}-remove-confirm`}>
            {t('admin.ai.models.remove')}
          </Button>
        </div>
      </div>
    </Modal>
  );
}
