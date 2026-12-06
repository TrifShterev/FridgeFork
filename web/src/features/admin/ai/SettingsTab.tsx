import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useGetAiOverview, useUpdateAiSettings } from '../../../api/generated/endpoints/admin/admin';
import type { AiSettingsDto } from '../../../api/generated/model/aiSettingsDto';
import type { UpdateAiSettingsRequest } from '../../../api/generated/model/updateAiSettingsRequest';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { Button } from '../../../ui/Button/Button';
import { Checkbox } from '../../../ui/Checkbox/Checkbox';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useToast } from '../../../ui/Toast/toastContext';
import { useIsDirty } from '../../../ui/UnsavedChanges/useIsDirty';
import { useUnsavedChangesGuard } from '../../../ui/UnsavedChanges/useUnsavedChangesGuard';
import adminStyles from '../Admin.module.css';
import styles from './Ai.module.css';
import { describeAiError, invalidateAi } from './aiShared';

interface FormState {
  aiEnabled: boolean;
  requestsPerMinute: string;
  maxRequestsPerDay: string;
  maxRetryAttempts: string;
  retryBaseSeconds: string;
  maxRetrySeconds: string;
  attemptSeconds: string;
  totalSeconds: string;
  temperature: string;
  maxOutputTokens: string;
  bulkMaxOutputTokens: string;
  structuredOutputs: boolean;
}

type FieldName = Exclude<keyof FormState, 'aiEnabled' | 'structuredOutputs'>;

interface FieldSpec {
  name: FieldName;
  min: number;
  max: number;
  integer: boolean;
  /** Seconds in the UI, milliseconds on the wire. */
  seconds: boolean;
  dataCy: string;
  labelKey:
    | 'admin.ai.settings.requestsPerMinute'
    | 'admin.ai.settings.maxRequestsPerDay'
    | 'admin.ai.settings.maxRetryAttempts'
    | 'admin.ai.settings.retryBaseDelay'
    | 'admin.ai.settings.maxRetryDelay'
    | 'admin.ai.settings.attemptTimeout'
    | 'admin.ai.settings.totalTimeout'
    | 'admin.ai.settings.temperature'
    | 'admin.ai.settings.maxOutputTokens'
    | 'admin.ai.settings.bulkMaxOutputTokens';
}

/** Bounds as the API enforces them (seconds fields are the millisecond bounds divided by 1000). */
const FIELDS: readonly FieldSpec[] = [
  { name: 'requestsPerMinute', min: 1, max: 1000, integer: true, seconds: false, dataCy: 'requests-per-minute', labelKey: 'admin.ai.settings.requestsPerMinute' },
  { name: 'maxRequestsPerDay', min: 1, max: 100_000, integer: true, seconds: false, dataCy: 'max-requests-per-day', labelKey: 'admin.ai.settings.maxRequestsPerDay' },
  { name: 'maxRetryAttempts', min: 1, max: 10, integer: true, seconds: false, dataCy: 'max-retry-attempts', labelKey: 'admin.ai.settings.maxRetryAttempts' },
  { name: 'retryBaseSeconds', min: 0.1, max: 60, integer: false, seconds: true, dataCy: 'retry-base-delay', labelKey: 'admin.ai.settings.retryBaseDelay' },
  { name: 'maxRetrySeconds', min: 1, max: 600, integer: false, seconds: true, dataCy: 'retry-max-delay', labelKey: 'admin.ai.settings.maxRetryDelay' },
  { name: 'attemptSeconds', min: 5, max: 1800, integer: false, seconds: true, dataCy: 'attempt-timeout', labelKey: 'admin.ai.settings.attemptTimeout' },
  { name: 'totalSeconds', min: 5, max: 7200, integer: false, seconds: true, dataCy: 'total-timeout', labelKey: 'admin.ai.settings.totalTimeout' },
  { name: 'temperature', min: 0, max: 2, integer: false, seconds: false, dataCy: 'temperature', labelKey: 'admin.ai.settings.temperature' },
  { name: 'maxOutputTokens', min: 256, max: 262_144, integer: true, seconds: false, dataCy: 'max-output-tokens', labelKey: 'admin.ai.settings.maxOutputTokens' },
  { name: 'bulkMaxOutputTokens', min: 256, max: 262_144, integer: true, seconds: false, dataCy: 'bulk-max-output-tokens', labelKey: 'admin.ai.settings.bulkMaxOutputTokens' },
];

function toForm(s: AiSettingsDto): FormState {
  return {
    aiEnabled: s.aiEnabled,
    requestsPerMinute: String(s.requestsPerMinute),
    maxRequestsPerDay: String(s.maxRequestsPerDay),
    maxRetryAttempts: String(s.maxRetryAttempts),
    retryBaseSeconds: String(s.retryBaseDelayMs / 1000),
    maxRetrySeconds: String(s.maxRetryDelayMs / 1000),
    attemptSeconds: String(s.attemptTimeoutMs / 1000),
    totalSeconds: String(s.totalTimeoutMs / 1000),
    temperature: String(s.temperature),
    maxOutputTokens: String(s.maxOutputTokens),
    bulkMaxOutputTokens: String(s.bulkMaxOutputTokens),
    structuredOutputs: s.structuredOutputs,
  };
}

function parse(text: string, spec: FieldSpec): number | null {
  const trimmed = text.trim().replace(',', '.');
  if (trimmed === '') return null;
  const value = Number(trimmed);
  if (!Number.isFinite(value) || value < spec.min || value > spec.max) return null;
  if (spec.integer && !Number.isInteger(value)) return null;
  return value;
}

/** The global AI settings. The kill switch asks for confirmation before turning AI off. */
export function SettingsTab() {
  const { t } = useTranslation();
  const overview = useGetAiOverview({ query: { staleTime: 15_000 } });

  if (overview.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.stack} data-cy="admin-ai-settings-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (overview.isError) {
    return (
      <QueryErrorView
        error={overview.error}
        onRetry={() => {
          void overview.refetch();
        }}
      />
    );
  }
  return <SettingsForm key={String(overview.data.configVersion)} settings={overview.data.settings} />;
}

function SettingsForm({ settings }: { settings: AiSettingsDto }) {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const update = useUpdateAiSettings();
  const [form, setForm] = useState<FormState>(() => toForm(settings));
  const { dirty } = useIsDirty(form);
  const guard = useUnsavedChangesGuard(dirty);
  const [confirmOff, setConfirmOff] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const keepRef = useRef<HTMLButtonElement>(null);

  const values = new Map<FieldName, number | null>(FIELDS.map((spec) => [spec.name, parse(form[spec.name], spec)]));
  const invalid = (name: FieldName) => values.get(name) === null;
  const baseValue = values.get('retryBaseSeconds') ?? null;
  const maxValue = values.get('maxRetrySeconds') ?? null;
  const attemptValue = values.get('attemptSeconds') ?? null;
  const totalValue = values.get('totalSeconds') ?? null;
  const maxDelayBelowBase = baseValue !== null && maxValue !== null && maxValue < baseValue;
  const totalBelowAttempt = attemptValue !== null && totalValue !== null && totalValue < attemptValue;
  const valid = FIELDS.every((spec) => !invalid(spec.name)) && !maxDelayBelowBase && !totalBelowAttempt;

  const set = <K extends keyof FormState>(key: K, value: FormState[K]) => {
    setForm((previous) => ({ ...previous, [key]: value }));
  };

  const num = (name: FieldName): number => values.get(name) ?? 0;
  const request = (): UpdateAiSettingsRequest => ({
    aiEnabled: form.aiEnabled,
    requestsPerMinute: num('requestsPerMinute'),
    maxRequestsPerDay: num('maxRequestsPerDay'),
    maxRetryAttempts: num('maxRetryAttempts'),
    retryBaseDelayMs: Math.round(num('retryBaseSeconds') * 1000),
    maxRetryDelayMs: Math.round(num('maxRetrySeconds') * 1000),
    attemptTimeoutMs: Math.round(num('attemptSeconds') * 1000),
    totalTimeoutMs: Math.round(num('totalSeconds') * 1000),
    temperature: num('temperature'),
    maxOutputTokens: num('maxOutputTokens'),
    bulkMaxOutputTokens: num('bulkMaxOutputTokens'),
    structuredOutputs: form.structuredOutputs,
  });

  const save = () => {
    setError(null);
    update.mutate(
      { data: request() },
      {
        onSuccess: () => {
          guard.allowNavigation();
          void invalidateAi(queryClient);
          toast.show({ message: t('admin.ai.settings.saved'), tone: 'success', 'data-cy': 'admin-ai-settings-saved-toast' });
        },
        onError: (failure) => {
          setError(describeAiError(t, failure));
        },
      },
    );
  };

  return (
    <form
      className={styles.form}
      noValidate
      onSubmit={(event) => {
        event.preventDefault();
        if (valid && dirty) save();
      }}
      data-cy="admin-ai-settings"
    >
      {guard.dialog}
      <p className={styles.hint}>{t('admin.ai.settings.lead')}</p>
      <Checkbox
        checked={form.aiEnabled}
        onChange={(value) => {
          if (value) set('aiEnabled', true);
          else setConfirmOff(true);
        }}
        label={t('admin.ai.settings.killSwitch')}
        description={t('admin.ai.settings.killSwitchHint')}
        data-cy="admin-ai-settings-kill-switch"
      />
      <div className={styles.fields}>
        {FIELDS.map((spec) => {
          const belowBase = spec.name === 'maxRetrySeconds' && maxDelayBelowBase;
          const belowAttempt = spec.name === 'totalSeconds' && totalBelowAttempt;
          const message = invalid(spec.name)
            ? t('admin.ai.settings.range', { min: spec.min, max: spec.max })
            : belowBase
              ? t('admin.ai.settings.maxDelayBelowBase')
              : belowAttempt
                ? t('admin.ai.settings.totalBelowAttempt')
                : undefined;
          return (
            <Input
              key={spec.name}
              label={t(spec.labelKey)}
              inputMode={spec.integer ? 'numeric' : 'decimal'}
              value={form[spec.name]}
              onChange={(event) => {
                set(spec.name, event.target.value);
              }}
              {...(message ? { error: message } : {})}
              data-cy={`admin-ai-settings-${spec.dataCy}`}
            />
          );
        })}
      </div>
      <Checkbox
        checked={form.structuredOutputs}
        onChange={(value) => {
          set('structuredOutputs', value);
        }}
        label={t('admin.ai.settings.structuredOutputs')}
        description={t('admin.ai.settings.structuredOutputsHint')}
        data-cy="admin-ai-settings-structured-outputs"
      />
      {error ? (
        <div className={adminStyles.bannerError} role="alert" data-cy="admin-ai-settings-error">
          {error}
        </div>
      ) : null}
      <div className={styles.actions}>
        <Button type="submit" loading={update.isPending} disabled={!valid || !dirty} data-cy="admin-ai-settings-save">
          {t('admin.ai.settings.save')}
        </Button>
      </div>

      <Modal
        open={confirmOff}
        onClose={() => {
          setConfirmOff(false);
        }}
        title={t('admin.ai.settings.confirmOffTitle')}
        description={t('admin.ai.settings.confirmOffBody')}
        initialFocusRef={keepRef}
        data-cy="admin-ai-settings-kill-confirm"
      >
        <div className={styles.dialogActions}>
          <Button
            ref={keepRef}
            variant="ghost"
            onClick={() => {
              setConfirmOff(false);
            }}
            data-cy="admin-ai-settings-kill-cancel"
          >
            {t('admin.ai.settings.keepOn')}
          </Button>
          <Button
            variant="danger"
            onClick={() => {
              set('aiEnabled', false);
              setConfirmOff(false);
            }}
            data-cy="admin-ai-settings-kill-confirm-button"
          >
            {t('admin.ai.settings.turnOff')}
          </Button>
        </div>
      </Modal>
    </form>
  );
}
