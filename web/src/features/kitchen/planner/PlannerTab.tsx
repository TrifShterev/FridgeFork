import { useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../../blog/articles';
import { BlogLink } from '../../blog/BlogLink';
import { Link, useSearchParams } from 'react-router';
import {
  useAddMyMealPlanEntry,
  useDeleteMyMealPlanEntry,
} from '../../../api/generated/endpoints/me/me';
import type { MealPlanEntryDto } from '../../../api/generated/model/mealPlanEntryDto';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { todayIso } from '../../../lib/dates';
import { firstPlanWith, usePlanLimitsOrUndefined } from '../../../lib/planLimits';
import { Button } from '../../../ui/Button/Button';
import { cx } from '../../../ui/cx';
import { CalendarIcon, ChevronLeftIcon, ArrowRightIcon, ListIcon, PlusIcon } from '../../../ui/Icon/icons';
import { LockedFeature } from '../../../ui/LockedFeature/LockedFeature';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useIsPhone } from '../../../ui/useIsPhone';
import { useToast } from '../../../ui/Toast/toastContext';
import { useCapabilities } from '../../auth/session';
import { useInvalidateKitchen, useMealPlan } from '../kitchenData';
import { useMenuTitle } from '../kitchenText';
import { useKitchenFailure } from '../useKitchenFailure';
import { AddEntryModal } from './AddEntryModal';
import { DayBlock } from './DayBlock';
import { WeekMatrix } from './WeekMatrix';
import { usePlanToShoppingList } from './usePlanToShoppingList';
import { MoveEntryModal } from './MoveEntryModal';
import { MonthGrid } from './MonthGrid';
import {
  daysOf,
  formatDay,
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
import { proPath, useNextPlan } from '../../pro/useNextPlan';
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
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const menuTitle = useMenuTitle();
  const { canUsePlanner, canUseShoppingList } = useCapabilities();
  const offer = firstPlanWith(usePlanLimitsOrUndefined(), 'plannerDaysAhead');
  const [params, setParams] = useSearchParams();
  const view = toPlannerView(params.get('view'));
  const anchor = toAnchor(params.get('date'));
  const range = visibleRange(view, anchor);
  const plan = useMealPlan(range.from, range.to, canUsePlanner);
  const removeEntry = useDeleteMyMealPlanEntry();
  const addEntryAgain = useAddMyMealPlanEntry();
  const toList = usePlanToShoppingList();
  const [dialog, setDialog] = useState<Dialog | null>(null);
  const phone = useIsPhone();
  const nextPlan = useNextPlan();
  const [picked, setPicked] = useState<string | null>(null);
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
          body={offer ? t('kitchen.planner.lockedBody', { plan: t(`upsell.planName.${offer.plan}`), plannerDays: offer.value }) : ''}
          actions={
            <>
              <UpsellCta showPrice plan={offer?.plan ?? 'pro'} data-cy="kitchen-planner-locked-pro" />
              <BlogLink article={BLOG_ARTICLE.mealPlanning} textKey="blogLinks.plannerBeginners" data-cy="kitchen-planner-locked-blog-link" />
            </>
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

  const horizonDays = plan.data?.plannerDaysAhead ?? null;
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
    toList.run(range);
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
  } else if (view === 'week' && !phone) {
    body = (
      <div data-cy="kitchen-planner-week">
        <WeekMatrix
          days={daysOf(range)}
          entriesByDate={entriesByDate}
          todayDate={todayDate}
          lastPlannable={lastPlannable}
          removingId={removingId}
          onOpenDay={openDay}
          onAdd={dayProps.onAdd}
          onMove={dayProps.onMove}
          onRemove={dayProps.onRemove}
        />
      </div>
    );
  } else if (view === 'week' || view === 'day') {
    const weekDays = daysOf(range);
    const selected = view === 'day' ? range.from : weekDays.includes(picked ?? '') ? (picked ?? range.from) : weekDays.includes(todayDate) ? todayDate : range.from;
    body = (
      <div className={styles.phoneWeek} data-cy={`kitchen-planner-${view}`}>
        {view === 'week' ? (
          <div className={styles.strip} role="group" aria-label={t('kitchen.planner.dayStrip')} data-cy="kitchen-planner-day-strip">
            {weekDays.map((day) => (
              <button
                key={day}
                type="button"
                className={cx(styles.pill, day === selected && styles.pillOn, day === todayDate && styles.pillToday)}
                aria-pressed={day === selected}
                aria-label={`${formatDay(lang, day, { weekday: 'short' })} ${formatDay(lang, day, { day: 'numeric' })}, ${formatDay(lang, day, { weekday: 'long', day: 'numeric', month: 'long' })}`}
                onClick={() => {
                  setPicked(day);
                }}
                data-cy="kitchen-planner-strip-day"
                data-date={day}
              >
                <span className={styles.pillDow}>{formatDay(lang, day, { weekday: 'short' })}</span>
                <span className={styles.pillDom}>{formatDay(lang, day, { day: 'numeric' })}</span>
                {(entriesByDate.get(day)?.length ?? 0) > 0 ? <span className={styles.pillDot} aria-hidden="true" /> : null}
              </button>
            ))}
          </div>
        ) : null}
        <div className={styles.days}>
          <DayBlock
            date={selected}
            entries={entriesByDate.get(selected) ?? []}
            locked={isLocked(selected)}
            today={selected === todayDate}
            showHead={false}
            removingId={dayProps.removingId}
            onOpenDay={dayProps.onOpenDay}
            onAdd={dayProps.onAdd}
            onMove={dayProps.onMove}
            onRemove={dayProps.onRemove}
          />
        </div>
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
        <div className={styles.toolbarActions}>
          <Button
            variant="outline"
            size="md"
            iconStart={<PlusIcon />}
            onClick={() => {
              setDialog({ type: 'add', date: view === 'day' ? anchor : todayDate, slot: 'dinner' });
            }}
            data-cy="kitchen-planner-plan-meal"
          >
            {t('kitchen.planner.planMeal')}
          </Button>
        </div>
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
            loading={toList.pending}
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

      {horizonDays !== null && lastPlannable !== null ? (
        <p className={styles.horizon} data-cy="kitchen-planner-horizon">
          {t('kitchen.planner.horizon', { count: horizonDays, date: formatDay(lang, lastPlannable, { day: 'numeric', month: 'short' }) })}
          {nextPlan === null ? null : (
            <>
              {' '}
              <Link to={proPath(lang, nextPlan)} className={styles.horizonLink} data-cy="kitchen-planner-horizon-upgrade">
                {t(nextPlan === 'premium' ? 'upsell.goPremium' : 'upsell.getPro')}
              </Link>
            </>
          )}
        </p>
      ) : null}

      {dialog?.type === 'add' ? <AddEntryModal date={dialog.date} slot={dialog.slot} onClose={closeDialog} /> : null}
      {dialog?.type === 'move' ? <MoveEntryModal entry={dialog.entry} title={dialogTitle(dialog.entry)} onClose={closeDialog} /> : null}
    </section>
  );
}
