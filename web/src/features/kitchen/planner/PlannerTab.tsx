import { useQueryClient } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import {
  getGetDashboardQueryKey,
  useAddMyMealPlanEntry,
  useAddMyMealPlanToShoppingList,
  useDeleteMyMealPlanEntry,
} from '../../../api/generated/endpoints/me/me';
import { getGetShoppingListQueryKey } from '../../../api/generated/endpoints/me/me';
import type { MealPlanEntryDto } from '../../../api/generated/model/mealPlanEntryDto';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { todayIso } from '../../../lib/dates';
import { tierParams, usePlanLimits } from '../../../lib/planLimits';
import { Button } from '../../../ui/Button/Button';
import { cx } from '../../../ui/cx';
import { CalendarIcon, ChevronLeftIcon, ArrowRightIcon, ListIcon } from '../../../ui/Icon/icons';
import { LockedFeature } from '../../../ui/LockedFeature/LockedFeature';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useToast } from '../../../ui/Toast/toastContext';
import { useCapabilities } from '../../auth/session';
import { useInvalidateKitchen, useMealPlan } from '../kitchenData';
import { useMenuTitle } from '../kitchenText';
import { useKitchenFailure } from '../useKitchenFailure';
import { AddEntryModal } from './AddEntryModal';
import { DayBlock } from './DayBlock';
import { MoveEntryModal } from './MoveEntryModal';
import { MonthGrid } from './MonthGrid';
import {
  daysOf,
  formatRangeTitle,
  MEAL_SLOTS,
  PLANNER_VIEWS,
  quarterMonths,
  stepAnchor,
  toAnchor,
  toPlannerView,
  visibleRange,
  type PlannerView,
} from './plannerDates';
import { UpsellCta } from '../../pro/UpsellPrompt';
import styles from './Planner.module.css';

type Dialog = { type: 'add'; date: string; slot: MealSlot } | { type: 'move'; entry: MealPlanEntryDto };

/**
 * My Kitchen, Planner tab: a calendar of what to cook, in Day, Week, Month and Quarter views. The view and date are
 * in the address (`?tab=planner&view=week&date=2026-11-16`). Only the visible dates are fetched. Free sees what Pro adds.
 */
export function PlannerTab() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const menuTitle = useMenuTitle();
  const { canUsePlanner, canUseShoppingList } = useCapabilities();
  const limits = usePlanLimits();
  const [params, setParams] = useSearchParams();
  const view = toPlannerView(params.get('view'));
  const anchor = toAnchor(params.get('date'));
  const range = visibleRange(view, anchor);
  const plan = useMealPlan(range.from, range.to, canUsePlanner);
  const removeEntry = useDeleteMyMealPlanEntry();
  const addEntryAgain = useAddMyMealPlanEntry();
  const toList = useAddMyMealPlanToShoppingList();
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const todayDate = todayIso();

  const entriesByDate = useMemo(() => {
    const byDate = new Map<string, MealPlanEntryDto[]>();
    const sorted = [...(plan.data?.entries ?? [])].sort(
      (a, b) => MEAL_SLOTS.indexOf(a.slot) - MEAL_SLOTS.indexOf(b.slot) || a.position - b.position,
    );
    for (const entry of sorted) {
      const list = byDate.get(entry.date);
      if (list) list.push(entry);
      else byDate.set(entry.date, [entry]);
    }
    return byDate;
  }, [plan.data]);

  if (!canUsePlanner) {
    return (
      <div className={styles.planner}>
        <LockedFeature
          icon={<CalendarIcon size={22} />}
          title={t('kitchen.planner.lockedTitle')}
          body={t('kitchen.planner.lockedBody', tierParams(limits.pro))}
          actions={
            <UpsellCta showPrice data-cy="kitchen-planner-locked-pro" />
          }
          data-cy="kitchen-planner-locked-card"
        />
      </div>
    );
  }

  const navigate = (next: { view?: PlannerView; date?: string }) => {
    setParams(
      (previous) => {
        const merged = new URLSearchParams(previous);
        merged.set('tab', 'planner');
        merged.set('view', next.view ?? view);
        merged.set('date', next.date ?? anchor);
        return merged;
      },
      { replace: true },
    );
  };
  const openDay = (date: string) => {
    navigate({ view: 'day', date });
  };

  const lastPlannable = plan.data?.lastPlannableDate ?? null;
  const entryCount = daysOf(range).reduce((sum, day) => sum + (entriesByDate.get(day)?.length ?? 0), 0);
  const removingId = removeEntry.isPending ? removeEntry.variables.entryId : null;

  const onRemove = (entry: MealPlanEntryDto) => {
    removeEntry.mutate(
      { entryId: entry.id },
      {
        onSuccess: () => {
          invalidate('plan');
          toast.show({
            message: t('kitchen.planner.removed'),
            tone: 'success',
            'data-cy': 'kitchen-planner-removed-toast',
            ...(entry.target.isAvailable
              ? {
                  action: {
                    label: t('common.undo'),
                    onClick: () => {
                      addEntryAgain.mutate(
                        {
                          data: {
                            date: entry.date,
                            slot: entry.slot,
                            target: { kind: entry.target.kind, id: entry.target.id },
                            servings: entry.servings,
                            position: entry.position,
                          },
                        },
                        {
                          onSuccess: () => {
                            invalidate('plan');
                          },
                          onError: failed,
                        },
                      );
                    },
                  },
                }
              : {}),
          });
        },
        onError: failed,
      },
    );
  };

  const onShoppingList = () => {
    toList.mutate(
      { data: range },
      {
        onSuccess: (result) => {
          void queryClient.invalidateQueries({ queryKey: getGetShoppingListQueryKey() });
          void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
          toast.show({
            message: [
              t('kitchen.planner.listAdded', {
                added: result.added,
                updated: result.updated,
                skipped: result.skippedCount,
                recipes: result.recipeCount,
              }),
              result.partlyInFridgeCount > 0
                ? t('kitchen.planner.listPartlyInFridge', { count: result.partlyInFridgeCount })
                : '',
              result.inFridgeCount > 0 ? t('kitchen.planner.listInFridge', { count: result.inFridgeCount }) : '',
            ]
              .filter((part) => part !== '')
              .join(' '),
            tone: 'success',
            durationMs: 9000,
            action: { label: t('shoppingList.viewList'), to: paths.shoppingList(lang) },
            'data-cy': 'kitchen-planner-list-toast',
          });
        },
        onError: failed,
      },
    );
  };

  const closeDialog = () => {
    setDialog(null);
  };
  const dialogTitle = (entry: MealPlanEntryDto): string => entry.target.recipe?.title ?? (entry.target.menu ? menuTitle(entry.target.menu) : t('kitchen.planner.entryGone'));
  const dayProps = {
    todayDate,
    removingId,
    onOpenDay: openDay,
    onAdd: (date: string, slot: MealSlot) => {
      setDialog({ type: 'add', date, slot });
    },
    onMove: (entry: MealPlanEntryDto) => {
      setDialog({ type: 'move', entry });
    },
    onRemove,
  };
  const isLocked = (date: string) => lastPlannable !== null && date > lastPlannable;

  let body;
  if (plan.isError) {
    body = (
      <QueryErrorView
        error={plan.error}
        onRetry={() => {
          void plan.refetch();
        }}
      />
    );
  } else if (!plan.data) {
    body = (
      <SkeletonGroup label={t('common.loading')} data-cy="kitchen-planner-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (view === 'day' || view === 'week') {
    body = (
      <div className={cx(styles.days, view === 'week' && styles.daysWeek)} data-cy={`kitchen-planner-${view}`}>
        {daysOf(range).map((day) => (
          <DayBlock
            key={day}
            date={day}
            entries={entriesByDate.get(day) ?? []}
            locked={isLocked(day)}
            today={day === todayDate}
            showHead={view === 'week'}
            removingId={dayProps.removingId}
            onOpenDay={dayProps.onOpenDay}
            onAdd={dayProps.onAdd}
            onMove={dayProps.onMove}
            onRemove={dayProps.onRemove}
          />
        ))}
      </div>
    );
  } else {
    const months = view === 'month' ? [anchor] : quarterMonths(anchor);
    body = (
      <div className={cx(styles.months, view === 'month' ? styles.monthsMonth : styles.monthsQuarter)} data-cy={`kitchen-planner-${view}`}>
        {months.map((month) => (
          <MonthGrid
            key={month}
            month={month}
            entriesByDate={entriesByDate}
            todayDate={todayDate}
            lastPlannable={lastPlannable}
            showName={view === 'quarter'}
            onOpenDay={openDay}
          />
        ))}
      </div>
    );
  }

  return (
    <section className={styles.planner} aria-label={t('kitchen.planner.title')} data-cy="kitchen-planner">
      <div className={styles.toolbar}>
        <div className={styles.nav}>
          <Button
            variant="outline"
            size="md"
            aria-label={t('kitchen.planner.prev')}
            onClick={() => {
              navigate({ date: stepAnchor(view, anchor, -1) });
            }}
            data-cy="kitchen-planner-prev"
          >
            <ChevronLeftIcon />
          </Button>
          <Button
            variant="outline"
            size="md"
            onClick={() => {
              navigate({ date: todayDate });
            }}
            data-cy="kitchen-planner-today"
          >
            {t('kitchen.planner.today')}
          </Button>
          <Button
            variant="outline"
            size="md"
            aria-label={t('kitchen.planner.next')}
            onClick={() => {
              navigate({ date: stepAnchor(view, anchor, 1) });
            }}
            data-cy="kitchen-planner-next"
          >
            <ArrowRightIcon size={16} />
          </Button>
        </div>
        <h2 className={styles.title} aria-live="polite" data-cy="kitchen-planner-title">
          {formatRangeTitle(lang, view, anchor)}
        </h2>
        <div className={styles.views} role="group" aria-label={t('kitchen.planner.viewLabel')} data-cy="kitchen-planner-views">
          {PLANNER_VIEWS.map((value) => (
            <button
              key={value}
              type="button"
              className={styles.view}
              aria-pressed={view === value}
              onClick={() => {
                navigate({ view: value });
              }}
              data-cy={`kitchen-planner-view-${value}`}
            >
              {t(`kitchen.planner.views.${value}`)}
            </button>
          ))}
        </div>
      </div>

      {canUseShoppingList ? (
        <div className={styles.listBar}>
          <Button
            variant="secondary"
            size="md"
            iconStart={<ListIcon />}
            disabled={entryCount === 0}
            loading={toList.isPending}
            onClick={onShoppingList}
            data-cy="kitchen-planner-shopping-list"
          >
            {t(`kitchen.planner.listButton.${view}`)}
          </Button>
          <span className={styles.muted} data-cy="kitchen-planner-count">
            {t('kitchen.planner.entryCount', { count: entryCount })}
          </span>
        </div>
      ) : null}

      {body}

      {dialog?.type === 'add' ? <AddEntryModal date={dialog.date} slot={dialog.slot} onClose={closeDialog} /> : null}
      {dialog?.type === 'move' ? <MoveEntryModal entry={dialog.entry} title={dialogTitle(dialog.entry)} onClose={closeDialog} /> : null}
    </section>
  );
}
