import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  useCheckAiFeature,
  useListAiModels,
  useRunAiModelTest,
  useUpdateAiFeature,
} from '../../../api/generated/endpoints/admin/admin';
import type { AiFeatureDto } from '../../../api/generated/model/aiFeatureDto';
import type { AiModelDto } from '../../../api/generated/model/aiModelDto';
import type { AiModelTestRunDto } from '../../../api/generated/model/aiModelTestRunDto';
import type { AiModelTestStatusDto } from '../../../api/generated/model/aiModelTestStatusDto';
import type { CheckAiFeatureResponse } from '../../../api/generated/model/checkAiFeatureResponse';
import type { UpdateAiFeatureRequest } from '../../../api/generated/model/updateAiFeatureRequest';
import { Button } from '../../../ui/Button/Button';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Select } from '../../../ui/Select/Select';
import { Skeleton } from '../../../ui/Skeleton/Skeleton';
import { useToast } from '../../../ui/Toast/toastContext';
import { useIsDirty } from '../../../ui/UnsavedChanges/useIsDirty';
import adminStyles from '../Admin.module.css';
import styles from './Ai.module.css';
import { IssueList, TestRunSummary } from './AiParts';
import { describeAiError, featureName, invalidateAi, isConfigChanged, useAiFormat } from './aiShared';

interface FormState {
  enabled: boolean;
  primaryId: string;
  fallbackId: string;
  attemptSeconds: string;
  totalSeconds: string;
  maxRetries: string;
  transientRetries: string;
  temperature: string;
  maxOutputTokens: string;
  structuredOutputs: boolean;
  imageFirst: boolean;
  dataCollectionDeny: boolean;
}

function secondsText(ms: number | null): string {
  return ms === null ? '' : String(ms / 1000);
}

function numberText(value: number | null): string {
  return value === null ? '' : String(value);
}

function initialState(feature: AiFeatureDto): FormState {
  const p = feature.parameters;
  return {
    enabled: feature.enabled,
    primaryId: feature.primary.id,
    fallbackId: feature.fallback?.id ?? '',
    attemptSeconds: secondsText(p.attemptTimeoutMs),
    totalSeconds: secondsText(p.totalTimeoutMs),
    maxRetries: numberText(p.maxRetries),
    transientRetries: numberText(p.transientRetries),
    temperature: numberText(p.temperature),
    maxOutputTokens: numberText(p.maxOutputTokens),
    structuredOutputs: p.structuredOutputs,
    imageFirst: p.imageFirst,
    dataCollectionDeny: p.dataCollectionDeny,
  };
}

/** Empty = "use the global value" (null); otherwise a finite number within the bounds, or undefined for invalid text. */
function optionalNumber(text: string, options: { min: number; integer?: boolean; max?: number }): number | null | undefined {
  const trimmed = text.trim().replace(',', '.');
  if (trimmed === '') return null;
  const value = Number(trimmed);
  if (!Number.isFinite(value) || value < options.min) return undefined;
  if (options.max !== undefined && value > options.max) return undefined;
  if (options.integer === true && !Number.isInteger(value)) return undefined;
  return value;
}

interface Parsed {
  request: UpdateAiFeatureRequest | null;
  errors: Partial<Record<'attempt' | 'total' | 'retries' | 'transient' | 'temperature' | 'tokens', true>>;
}

function parseForm(form: FormState, rowVersion: string): Parsed {
  const attempt = optionalNumber(form.attemptSeconds, { min: 0.001 });
  const total = optionalNumber(form.totalSeconds, { min: 0.001 });
  const retries = optionalNumber(form.maxRetries, { min: 0, integer: true, max: 10 });
  const transient = optionalNumber(form.transientRetries, { min: 0, integer: true, max: 10 });
  const temperature = optionalNumber(form.temperature, { min: 0, max: 2 });
  const tokens = optionalNumber(form.maxOutputTokens, { min: 1, integer: true });
  const errors: Parsed['errors'] = {};
  if (attempt === undefined) errors.attempt = true;
  if (total === undefined) errors.total = true;
  if (typeof attempt === 'number' && typeof total === 'number' && total < attempt) errors.total = true;
  if (retries === undefined) errors.retries = true;
  if (transient === undefined) errors.transient = true;
  if (temperature === undefined) errors.temperature = true;
  if (tokens === undefined) errors.tokens = true;
  if (
    Object.keys(errors).length > 0 ||
    attempt === undefined ||
    total === undefined ||
    retries === undefined ||
    transient === undefined ||
    temperature === undefined ||
    tokens === undefined
  ) {
    return { request: null, errors };
  }
  return {
    errors,
    request: {
      enabled: form.enabled,
      primaryModelId: form.primaryId,
      fallbackModelId: form.fallbackId === '' ? null : form.fallbackId,
      attemptTimeoutMs: attempt === null ? null : Math.round(attempt * 1000),
      totalTimeoutMs: total === null ? null : Math.round(total * 1000),
      maxRetries: retries,
      transientRetries: transient,
      temperature,
      maxOutputTokens: tokens,
      structuredOutputs: form.structuredOutputs,
      imageFirst: form.imageFirst,
      dataCollectionDeny: form.dataCollectionDeny,
      rowVersion,
    },
  };
}

/** Edit one feature's route: switch, models (with a live compatibility check and test status) and advanced parameters. */
export function FeatureEditor({ feature, onClose }: { feature: AiFeatureDto; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [form, setForm] = useState<FormState>(() => initialState(feature));
  const { dirty } = useIsDirty(form);
  const models = useListAiModels({ query: { staleTime: 15_000 } });
  const check = useCheckAiFeature();
  const runTest = useRunAiModelTest();
  const save = useUpdateAiFeature();
  const [result, setResult] = useState<CheckAiFeatureResponse | null>(null);
  const [lastRun, setLastRun] = useState<{ modelId: string; run: AiModelTestRunDto } | null>(null);
  const [testError, setTestError] = useState<string | null>(null);
  const [saveError, setSaveError] = useState<{ message: string; stale: boolean } | null>(null);
  const sequence = useRef(0);

  const parsed = parseForm(form, feature.rowVersion);
  const { mutate: runCheck } = check;
  const { primaryId, fallbackId, enabled, structuredOutputs } = form;

  // Re-check whenever the proposed route changes; a late answer to an older proposal is dropped.
  const recheck = () => {
    if (primaryId === '') return;
    const mine = ++sequence.current;
    runCheck(
      { key: feature.key, data: { enabled, primaryModelId: primaryId, fallbackModelId: fallbackId === '' ? null : fallbackId, structuredOutputs } },
      {
        onSuccess: (response) => {
          if (mine === sequence.current) setResult(response);
        },
      },
    );
  };
  useEffect(recheck, [primaryId, fallbackId, enabled, structuredOutputs]); // eslint-disable-line react-hooks/exhaustive-deps -- recheck only reads these four values

  const set = <K extends keyof FormState>(key: K, value: FormState[K]) => {
    setForm((previous) => ({ ...previous, [key]: value }));
  };

  const registered = models.data?.items ?? [];
  const optionsFor = (excludeNone: boolean, current: string) => {
    const usable = registered.filter((model) => model.enabled || model.id === current);
    const list = usable.map((model) => ({ value: model.id, label: `${model.displayName} (${model.slug})` }));
    return excludeNone ? list : [{ value: '', label: t('admin.ai.editor.noFallback') }, ...list];
  };

  const onRunTest = (model: AiModelTestStatusDto) => {
    setTestError(null);
    runTest.mutate(
      { id: model.modelId, data: { featureKey: feature.key } },
      {
        onSuccess: (run) => {
          setLastRun({ modelId: model.modelId, run });
          recheck();
          void invalidateAi(queryClient);
        },
        onError: (error) => {
          setTestError(describeAiError(t, error));
        },
      },
    );
  };

  const onSave = () => {
    if (!parsed.request) return;
    setSaveError(null);
    save.mutate(
      { key: feature.key, data: parsed.request },
      {
        onSuccess: () => {
          void invalidateAi(queryClient);
          toast.show({ message: t('admin.ai.editor.saved'), tone: 'success', 'data-cy': 'admin-ai-feature-saved-toast' });
          onClose();
        },
        onError: (error) => {
          setSaveError({ message: describeAiError(t, error), stale: isConfigChanged(error) });
        },
      },
    );
  };

  const canSave = result?.canSave === true && parsed.request !== null && !save.isPending;
  const p = feature.parameters;
  const seconds = (ms: number) => String(ms / 1000);

  return (
    <Modal
      open
      onClose={onClose}
      title={t('admin.ai.editor.title', { name: featureName(t, feature.key) })}
      dirty={dirty}
      confirmCloseWhenDirty
      className={styles.wideDialog}
      data-cy="admin-ai-feature-editor"
    >
      <form
        className={styles.form}
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          if (canSave) onSave();
        }}
      >
        <Checkbox
          checked={form.enabled}
          onChange={(value) => {
            set('enabled', value);
          }}
          label={t('admin.ai.editor.enabled')}
          data-cy="admin-ai-feature-enabled-input"
        />

        {models.isPending ? (
          <Skeleton shape="block" />
        ) : (
          <div className={styles.fields}>
            <Select
              label={t('admin.ai.editor.primary')}
              value={form.primaryId}
              options={optionsFor(true, form.primaryId)}
              onChange={(event) => {
                set('primaryId', event.target.value);
              }}
              data-cy="admin-ai-feature-primary-select"
            />
            <Select
              label={t('admin.ai.editor.fallback')}
              value={form.fallbackId}
              options={optionsFor(false, form.fallbackId)}
              onChange={(event) => {
                set('fallbackId', event.target.value);
              }}
              data-cy="admin-ai-feature-fallback-select"
            />
          </div>
        )}
        {models.isError ? <p className={adminStyles.warnText}>{describeAiError(t, models.error)}</p> : null}

        <div className={styles.stack} aria-live="polite" data-cy="admin-ai-feature-check">
          {check.isPending && result === null ? <Skeleton shape="text" /> : null}
          {result ? <IssueList issues={result.issues} data-cy="admin-ai-feature-issues" /> : null}
          {result ? (
            <>
              <TestStatus
                status={result.primary}
                registered={registered}
                lastRun={lastRun}
                busy={runTest.isPending}
                onRun={onRunTest}
                role="primary"
              />
              {result.fallback ? (
                <TestStatus
                  status={result.fallback}
                  registered={registered}
                  lastRun={lastRun}
                  busy={runTest.isPending}
                  onRun={onRunTest}
                  role="fallback"
                />
              ) : null}
            </>
          ) : null}
          {testError ? (
            <p className={adminStyles.warnText} role="alert" data-cy="admin-ai-feature-test-error">
              {testError}
            </p>
          ) : null}
        </div>

        <details className={styles.advanced} data-cy="admin-ai-feature-advanced">
          <summary data-cy="admin-ai-feature-advanced-toggle">{t('admin.ai.editor.advanced')}</summary>
          <p className={styles.fieldNote}>{t('admin.ai.editor.advancedHint')}</p>
          <div className={styles.fields}>
            <Input
              label={t('admin.ai.editor.attemptTimeout')}
              inputMode="decimal"
              value={form.attemptSeconds}
              placeholder={seconds(p.effectiveAttemptTimeoutMs)}
              onChange={(event) => {
                set('attemptSeconds', event.target.value);
              }}
              {...(parsed.errors.attempt ? { error: t('admin.ai.editor.invalidNumber') } : {})}
              data-cy="admin-ai-feature-attempt-timeout"
            />
            <Input
              label={t('admin.ai.editor.totalTimeout')}
              inputMode="decimal"
              value={form.totalSeconds}
              placeholder={seconds(p.effectiveTotalTimeoutMs)}
              onChange={(event) => {
                set('totalSeconds', event.target.value);
              }}
              {...(parsed.errors.total ? { error: t('admin.ai.editor.invalidTotal') } : {})}
              data-cy="admin-ai-feature-total-timeout"
            />
            <Input
              label={t('admin.ai.editor.maxRetries')}
              inputMode="numeric"
              value={form.maxRetries}
              placeholder={String(p.effectiveMaxRetries)}
              onChange={(event) => {
                set('maxRetries', event.target.value);
              }}
              {...(parsed.errors.retries ? { error: t('admin.ai.editor.invalidNumber') } : {})}
              data-cy="admin-ai-feature-max-retries"
            />
            <Input
              label={t('admin.ai.editor.transientRetries')}
              inputMode="numeric"
              value={form.transientRetries}
              placeholder={String(p.effectiveTransientRetries)}
              onChange={(event) => {
                set('transientRetries', event.target.value);
              }}
              {...(parsed.errors.transient ? { error: t('admin.ai.editor.invalidNumber') } : {})}
              data-cy="admin-ai-feature-transient-retries"
            />
            <Input
              label={t('admin.ai.editor.temperature')}
              inputMode="decimal"
              value={form.temperature}
              placeholder={String(p.effectiveTemperature)}
              onChange={(event) => {
                set('temperature', event.target.value);
              }}
              {...(parsed.errors.temperature ? { error: t('admin.ai.editor.invalidNumber') } : {})}
              data-cy="admin-ai-feature-temperature"
            />
            <Input
              label={t('admin.ai.editor.maxOutputTokens')}
              inputMode="numeric"
              value={form.maxOutputTokens}
              placeholder={String(p.effectiveMaxOutputTokens)}
              onChange={(event) => {
                set('maxOutputTokens', event.target.value);
              }}
              {...(parsed.errors.tokens ? { error: t('admin.ai.editor.invalidNumber') } : {})}
              data-cy="admin-ai-feature-max-output-tokens"
            />
          </div>
          <Checkbox
            checked={form.structuredOutputs}
            onChange={(value) => {
              set('structuredOutputs', value);
            }}
            label={t('admin.ai.editor.structuredOutputs')}
            description={t('admin.ai.editor.structuredOutputsHint')}
            data-cy="admin-ai-feature-structured-outputs"
          />
          {feature.needsImage ? (
            <>
              <Checkbox
                checked={form.imageFirst}
                onChange={(value) => {
                  set('imageFirst', value);
                }}
                label={t('admin.ai.editor.imageFirst')}
                data-cy="admin-ai-feature-image-first"
              />
              <Checkbox
                checked={form.dataCollectionDeny}
                onChange={(value) => {
                  set('dataCollectionDeny', value);
                }}
                label={t('admin.ai.editor.dataCollectionDeny')}
                description={t('admin.ai.editor.dataCollectionDenyHint')}
                data-cy="admin-ai-feature-data-collection-deny"
              />
            </>
          ) : null}
        </details>

        {saveError ? (
          <div className={`${adminStyles.bannerError}`} role="alert" data-cy="admin-ai-feature-save-error">
            <span>{saveError.message}</span>
            {saveError.stale ? (
              <Button
                variant="secondary"
                size="sm"
                onClick={() => {
                  void invalidateAi(queryClient);
                  onClose();
                }}
                data-cy="admin-ai-feature-reload"
              >
                {t('admin.ai.editor.reload')}
              </Button>
            ) : null}
          </div>
        ) : null}

        <div className={styles.dialogActions}>
          <Button variant="ghost" onClick={onClose} data-cy="admin-ai-feature-cancel">
            {t('common.cancel')}
          </Button>
          <Button
            type="submit"
            loading={save.isPending}
            disabled={!canSave}
            data-cy="admin-ai-feature-save"
          >
            {t('admin.ai.editor.save')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

function TestStatus({
  status,
  registered,
  lastRun,
  busy,
  onRun,
  role,
}: {
  status: AiModelTestStatusDto;
  registered: readonly AiModelDto[];
  lastRun: { modelId: string; run: AiModelTestRunDto } | null;
  busy: boolean;
  onRun: (status: AiModelTestStatusDto) => void;
  role: 'primary' | 'fallback';
}) {
  const { t } = useTranslation();
  const format = useAiFormat();
  const model = registered.find((candidate) => candidate.id === status.modelId);
  const name = model?.displayName ?? status.slug;
  const shownRun = lastRun?.modelId === status.modelId ? lastRun.run : null;
  let text: string;
  if (status.satisfied && status.latestPassing) {
    text = t('admin.ai.editor.testPassedOn', { date: format.dateTime(status.latestPassing.createdAt) });
  } else if (status.testRequired) {
    text = t('admin.ai.editor.testRequired');
  } else {
    text = t('admin.ai.editor.testNotNeeded');
  }
  return (
    <div className={styles.testBox} data-cy={`admin-ai-feature-test-${role}`}>
      <strong>
        {role === 'primary' ? t('admin.ai.editor.primary') : t('admin.ai.editor.fallback')}: {name}
      </strong>
      <span data-cy={`admin-ai-feature-test-${role}-status`}>{text}</span>
      {shownRun ? <TestRunSummary run={shownRun} data-cy={`admin-ai-feature-test-${role}-result`} /> : null}
      {status.satisfied ? null : (
        <Button
          variant="secondary"
          size="sm"
          loading={busy}
          onClick={() => {
            onRun(status);
          }}
          data-cy={`admin-ai-feature-run-test-${role}`}
        >
          {t('admin.ai.editor.runTest')}
        </Button>
      )}
    </div>
  );
}
