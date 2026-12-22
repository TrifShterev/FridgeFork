import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  getGetNutritionReviewStatsQueryKey,
  getListNutritionReviewQueryKey,
  useConfirmNutritionMatchesAll,
} from '../../../api/generated/endpoints/admin/admin';
import type { ConfirmNutritionAllRequest } from '../../../api/generated/model/confirmNutritionAllRequest';
import type { ConfirmNutritionAllResponse } from '../../../api/generated/model/confirmNutritionAllResponse';
import type { NutritionConfirmAllScope } from '../../../api/generated/model/nutritionConfirmAllScope';
import { describeNutritionError, skipReasonKey } from './nutritionHelpers';

/** The queue filters, exactly as the list query sends them (no page or page size). */
export type ConfirmAllFilters = Omit<ConfirmNutritionAllRequest, 'scope' | 'dryRun' | 'limit'>;

interface Totals {
  confirmed: number;
  notSuggested: number;
  alreadyReviewed: number;
  foodUnusable: number;
  conflict: number;
  notFound: number;
  recipesMarkedStale: number;
}

const EMPTY_TOTALS: Totals = { confirmed: 0, notSuggested: 0, alreadyReviewed: 0, foodUnusable: 0, conflict: 0, notFound: 0, recipesMarkedStale: 0 };

export type ConfirmAllPhase = 'idle' | 'checking' | 'preview' | 'running';

interface Options {
  filters: ConfirmAllFilters;
  /** Called when a run ends (done, stopped or failed): clear the selection and show the message. */
  onFinished: (message: { result: string | null; error: string | null }) => void;
}

/** "Confirm all suggested" / "Confirm all": dry-run preview, then a loop of server batches with a Stop between calls. */
export function useConfirmAll({ filters, onFinished }: Options) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const mutation = useConfirmNutritionMatchesAll();
  const [phase, setPhase] = useState<ConfirmAllPhase>('idle');
  const [scope, setScope] = useState<NutritionConfirmAllScope | null>(null);
  const [preview, setPreview] = useState<ConfirmNutritionAllResponse | null>(null);
  const [done, setDone] = useState(0);
  const [previewError, setPreviewError] = useState<string | null>(null);
  const stopRef = useRef(false);

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: getListNutritionReviewQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getGetNutritionReviewStatsQueryKey() });
  };

  const close = () => {
    if (phase === 'running') return;
    setPhase('idle');
    setScope(null);
    setPreview(null);
    setPreviewError(null);
  };

  const check = async (next: NutritionConfirmAllScope) => {
    setScope(next);
    setPreview(null);
    setPreviewError(null);
    setPhase('checking');
    try {
      const response = await mutation.mutateAsync({ data: { ...filters, scope: next, dryRun: true } });
      setPreview(response);
      setPhase('preview');
    } catch (failure) {
      setPreviewError(describeNutritionError(t, failure));
      setPhase('preview');
    }
  };

  const describe = (totals: Totals): string => {
    const reasons: [Parameters<typeof skipReasonKey>[0], number][] = [
      ['notSuggested', totals.notSuggested],
      ['alreadyReviewed', totals.alreadyReviewed],
      ['foodUnusable', totals.foodUnusable],
      ['conflict', totals.conflict],
    ];
    const skipped = reasons.reduce((sum, [, count]) => sum + count, 0);
    return [
      t('admin.nutrition.bulk.confirmed', { count: totals.confirmed }),
      skipped > 0
        ? t('admin.nutrition.bulk.skipped', {
            count: skipped,
            reasons: reasons
              .filter(([, count]) => count > 0)
              .map(([reason, count]) => `${t(skipReasonKey(reason))} (${String(count)})`)
              .join(', '),
          })
        : '',
      totals.notFound > 0 ? t('admin.nutrition.bulk.notFound', { count: totals.notFound }) : '',
      totals.recipesMarkedStale > 0 ? t('admin.nutrition.bulkAll.recipesStale', { count: totals.recipesMarkedStale }) : '',
    ]
      .filter((part) => part !== '')
      .join(' ');
  };

  const run = async () => {
    if (scope === null) return;
    stopRef.current = false;
    const isStopped = () => stopRef.current;
    setDone(0);
    setPhase('running');
    const totals: Totals = { ...EMPTY_TOTALS };
    const outcome: { error: string | null } = { error: null };
    try {
      for (;;) {
        const response = await mutation.mutateAsync({ data: { ...filters, scope, dryRun: false } });
        totals.confirmed += response.confirmed;
        totals.notSuggested += response.skipped.notSuggested;
        totals.alreadyReviewed += response.skipped.alreadyReviewed;
        totals.foodUnusable += response.skipped.foodUnusable;
        totals.conflict += response.skipped.conflict;
        totals.notFound += response.notFound;
        totals.recipesMarkedStale += response.recipesMarkedStale ?? 0;
        setDone(totals.confirmed);
        if (isStopped() || response.remaining <= 0 || response.confirmed <= 0) break;
      }
    } catch (failure) {
      outcome.error = describeNutritionError(t, failure);
    }
    const failed = outcome.error;
    const summary = totals.confirmed > 0 || failed === null ? describe(totals) : '';
    setPhase('idle');
    setScope(null);
    setPreview(null);
    refresh();
    onFinished({ result: failed === null ? summary : null, error: failed === null ? null : [failed, summary].filter((part) => part !== '').join(' ') });
  };

  return {
    phase,
    scope,
    preview,
    previewError,
    done,
    open: phase !== 'idle',
    check,
    run,
    close,
    stop: () => {
      stopRef.current = true;
    },
  };
}
