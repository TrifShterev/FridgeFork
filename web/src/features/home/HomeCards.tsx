import { useQueryClient } from '@tanstack/react-query';
import { useMemo, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { mediaUrl } from '../../api/http';
import {
  getGetDashboardQueryKey,
  getGetShoppingListQueryKey,
  useAddMyMealPlanToShoppingList,
  useGetMyFridge,
  useListMyRecipes,
} from '../../api/generated/endpoints/me/me';
import type { MealPlanEntryDto } from '../../api/generated/model/mealPlanEntryDto';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatIsoDate, parseIsoDate, todayIso } from '../../lib/dates';
import { ArrowRightIcon, CalendarIcon, CartIcon, FridgeIcon, PlusIcon } from '../../ui/Icon/icons';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { toCourse } from '../../ui/catalogue';
import { BookmarkIcon } from '../../ui/Icon/icons';
import { TicketPhoto } from '../../ui/RecipeTicket/TicketPhoto';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { SummaryCard } from '../../ui/SummaryCard/SummaryCard';
import { useToast } from '../../ui/Toast/toastContext';
import { useCapabilities } from '../auth/session';
import { useDashboard } from '../dashboard/useDashboard';
import { useMealPlan, useMyCookbooks } from '../kitchen/kitchenData';
import { addDays } from '../kitchen/planner/plannerDates';
import { usePantryReminder } from '../shoppingList/usePantryReminder';
import { useKitchenFailure } from '../kitchen/useKitchenFailure';
import { UpsellCta } from '../pro/UpsellPrompt';
import { useShoppingList, useShoppingListActions } from '../shoppingList/useShoppingList';
import styles from './HomeCards.module.css';

/** "Expiring soon" means within this many days (overdue items count too). */
const SOON_DAYS = 3;
const ROWS = 3;

interface CardShellProps {
  tone: 'lavender' | 'mint' | 'peach' | 'rose';
  name: 'fridge' | 'planner' | 'shopping' | 'kitchen';
  icon: ReactNode;
  /** Short label above the value. */
  label: string;
  state: 'loading' | 'error' | 'ready';
  onRetry: () => void;
  value?: ReactNode;
  hint?: ReactNode;
  children?: ReactNode;
  /** The card's main link ("View my fridge"). */
  to: string;
  linkLabel: string;
}

/** One Kitchen Home card: it loads on its own, so one failing request never blanks the others. */
function CardShell({ tone, name, icon, label, state, onRetry, value, hint, children, to, linkLabel }: CardShellProps) {
  const { t } = useTranslation();
  const cy = `home-card-${name}`;
  return (
    <SummaryCard
      tone={tone}
      icon={icon}
      label={label}
      className={styles.card}
      value={state === 'ready' ? value : state === 'loading' ? <Skeleton shape="heading" width="sm" /> : t('kitchenHome.cardFailed')}
      {...(state === 'ready' && hint !== undefined ? { hint } : {})}
      data-cy={cy}
    >
      {state === 'loading' ? (
        <SkeletonGroup label={t('common.loading')} className={styles.loading} data-cy={`${cy}-loading`}>
          <Skeleton />
          <Skeleton width="md" />
        </SkeletonGroup>
      ) : null}
      {state === 'error' ? (
        <div>
          <Button variant="outline" size="sm" onClick={onRetry} data-cy={`${cy}-retry`}>
            {t('errors.retry')}
          </Button>
        </div>
      ) : null}
      {state === 'ready' ? children : null}
      <Link to={to} className={styles.link} data-cy={`${cy}-link`}>
        {linkLabel}
        <ArrowRightIcon size={16} />
      </Link>
    </SummaryCard>
  );
}

function daysFromToday(iso: string): number | null {
  const date = parseIsoDate(iso);
  const today = parseIsoDate(todayIso());
  if (date === null || today === null) return null;
  return Math.round((date.getTime() - today.getTime()) / 86_400_000);
}

function FridgeCard() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const query = useGetMyFridge({ query: { staleTime: 60_000 } });
  const items = query.data?.items;
  const dated = useMemo(
    () =>
      (items ?? [])
        .flatMap((item) => (item.expiresOn ? [{ name: item.name, expiresOn: item.expiresOn }] : []))
        .sort((a, b) => a.expiresOn.localeCompare(b.expiresOn)),
    [items],
  );
  const soon = dated.filter((item) => (daysFromToday(item.expiresOn) ?? Number.POSITIVE_INFINITY) <= SOON_DAYS).length;
  return (
    <CardShell
      tone="lavender"
      name="fridge"
      icon={<FridgeIcon size={16} />}
      label={t('kitchenHome.fridgeTitle')}
      state={query.isError ? 'error' : items === undefined ? 'loading' : 'ready'}
      onRetry={() => {
        void query.refetch();
      }}
      value={t('kitchenHome.fridge.count', { count: items?.length ?? 0 })}
      hint={
        items?.length === 0
          ? t('kitchenHome.fridge.empty')
          : soon > 0
            ? t('kitchenHome.fridge.expiring', { count: soon })
            : t('kitchenHome.fridge.noneExpiring')
      }
      to={paths.fridge(lang)}
      linkLabel={t('kitchenHome.fridgeLink')}
    >
      {dated.length > 0 ? (
        <ul className={styles.rows} data-cy="home-card-fridge-soonest">
          {dated.slice(0, ROWS).map((item) => (
            <li key={`${item.name}:${item.expiresOn}`} className={styles.row}>
              <span className={styles.rowName}>{item.name}</span>
              <span className={styles.rowMeta}>{formatIsoDate(lang, item.expiresOn)}</span>
            </li>
          ))}
        </ul>
      ) : null}
    </CardShell>
  );
}

/** The recipe whose photo stands for a planned entry: the recipe itself, or the main course of a menu. */
function entryRecipe(entry: MealPlanEntryDto) {
  if (entry.target.recipe) return entry.target.recipe;
  const items = entry.target.menu?.items ?? [];
  return (items.find((item) => item.course === 'main') ?? items[0])?.recipe ?? null;
}

function PlannerCard() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const failed = useKitchenFailure();
  const { canUsePlanner } = useCapabilities();
  const from = todayIso();
  const to = addDays(from, 6);
  const plan = useMealPlan(from, to, canUsePlanner);
  const remindPantry = usePantryReminder();
  const toList = useAddMyMealPlanToShoppingList();
  const dinners = useMemo(() => {
    const byDate = new Map<string, MealPlanEntryDto>();
    for (const entry of [...(plan.data?.entries ?? [])].sort((a, b) => a.position - b.position)) {
      if (entry.slot === 'dinner' && !byDate.has(entry.date)) byDate.set(entry.date, entry);
    }
    return byDate;
  }, [plan.data]);
  const days = Array.from({ length: 7 }, (_, index) => addDays(from, index));
  const planned = plan.data?.entries.length ?? 0;
  const weekday = new Intl.DateTimeFormat(lang, { weekday: 'short' });

  const addWeek = () => {
    toList.mutate(
      { data: { from, to } },
      {
        onSuccess: (result) => {
          void queryClient.invalidateQueries({ queryKey: getGetShoppingListQueryKey() });
          void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
          toast.show({
            message: t('kitchen.planner.listAdded', {
              added: result.added,
              updated: result.updated,
              skipped: result.skippedCount,
              recipes: result.recipeCount,
            }),
            tone: 'success',
            durationMs: 9000,
            action: { label: t('shoppingList.viewList'), to: paths.shoppingList(lang) },
            'data-cy': 'home-planner-list-toast',
          });
          remindPantry(result.pantryStaplesAdded);
        },
        onError: failed,
      },
    );
  };

  if (!canUsePlanner) {
    return (
      <SummaryCard
        tone="mint"
        icon={<CalendarIcon size={16} />}
        label={t('kitchenHome.plannerTitle')}
        value={t('kitchenHome.planner.lockedTitle')}
        hint={t('kitchenHome.planner.lockedBody')}
        className={styles.card}
        data-cy="home-card-planner"
      >
        <div>
          <UpsellCta size="md" data-cy="home-card-planner-locked-pro" />
        </div>
      </SummaryCard>
    );
  }

  return (
    <CardShell
      tone="mint"
      name="planner"
      icon={<CalendarIcon size={16} />}
      label={t('kitchenHome.plannerTitle')}
      state={plan.isError ? 'error' : plan.data === undefined ? 'loading' : 'ready'}
      onRetry={() => {
        void plan.refetch();
      }}
      value={t('kitchenHome.planner.planned', { count: planned })}
      hint={t('kitchenHome.planner.dinners')}
      to={paths.kitchen(lang, 'planner')}
      linkLabel={t('kitchenHome.plannerLink')}
    >
      <ol className={styles.strip} data-cy="home-card-planner-strip">
        {days.map((day) => {
          const date = parseIsoDate(day);
          const dayName = date ? weekday.format(date) : day;
          const entry = dinners.get(day);
          const recipe = entry ? entryRecipe(entry) : null;
          const title = recipe?.title ?? '';
          return (
            <li key={day} className={styles.day}>
              <span className={styles.dayName}>{dayName}</span>
              {entry && recipe ? (
                <Link to={paths.recipe(lang, recipe.slug)} className={styles.dayCell} aria-label={`${dayName}: ${title}`} data-cy="home-card-planner-day">
                  <TicketPhoto imageUrl={mediaUrl(recipe.imageUrl)} alt="" course={toCourse(recipe.course)} seed={recipe.slug} data-cy="home-card-planner-photo" />
                </Link>
              ) : (
                <Link
                  to={paths.kitchen(lang, 'planner')}
                  className={styles.dayAdd}
                  aria-label={t('kitchen.planner.addAria', { slot: t('kitchen.slot.dinner'), date: formatIsoDate(lang, day) })}
                  data-cy="home-card-planner-add"
                >
                  <PlusIcon size={14} />
                </Link>
              )}
            </li>
          );
        })}
      </ol>
      {planned > 0 ? (
        <div>
          <Button variant="outline" size="sm" loading={toList.isPending} iconStart={<CartIcon size={16} />} onClick={addWeek} data-cy="home-card-planner-to-list">
            {t('kitchen.planner.listButton.week')}
          </Button>
        </div>
      ) : null}
    </CardShell>
  );
}

function ShoppingCard() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canUseShoppingList } = useCapabilities();
  const query = useShoppingList(canUseShoppingList);
  const actions = useShoppingListActions();
  const list = query.data;

  if (!canUseShoppingList) {
    return (
      <SummaryCard
        tone="peach"
        icon={<CartIcon size={16} />}
        label={t('kitchenHome.shoppingTitle')}
        value={t('kitchenHome.shopping.lockedTitle')}
        hint={t('kitchenHome.shopping.lockedBody')}
        className={styles.card}
        data-cy="home-card-shopping"
      >
        <div>
          <UpsellCta size="md" data-cy="home-card-shopping-locked-pro" />
        </div>
      </SummaryCard>
    );
  }
  const open = (list?.items ?? []).filter((item) => !item.isChecked).slice(0, ROWS);
  const bought = list?.checkedCount ?? 0;
  return (
    <CardShell
      tone="peach"
      name="shopping"
      icon={<CartIcon size={16} />}
      label={t('kitchenHome.shoppingTitle')}
      state={query.isError ? 'error' : list === undefined ? 'loading' : 'ready'}
      onRetry={() => {
        void query.refetch();
      }}
      value={list?.totalCount === 0 ? t('kitchenHome.shopping.empty') : t('kitchenHome.shopping.bought', { checked: bought, total: list?.totalCount ?? 0 })}
      to={paths.shoppingList(lang)}
      linkLabel={t('kitchenHome.shoppingLink')}
    >
      {open.length > 0 ? (
        <ul className={styles.checks} data-cy="home-card-shopping-items">
          {open.map((item) => (
            <li key={item.productId}>
              <Checkbox
                checked={item.isChecked}
                label={item.name}
                onChange={(checked) => {
                  actions.setChecked(item.productId, checked);
                }}
                data-cy="home-card-shopping-item"
              />
            </li>
          ))}
        </ul>
      ) : null}
      {bought > 0 ? (
        <Link to={paths.shoppingList(lang)} className={styles.link} data-cy="home-card-shopping-move">
          {t('kitchenHome.shopping.move', { count: bought })}
        </Link>
      ) : null}
    </CardShell>
  );
}

function KitchenCard() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canUseCookbooks, canSubmitRecipes } = useCapabilities();
  const dashboard = useDashboard(true);
  const cookbooks = useMyCookbooks(canUseCookbooks);
  const mine = useListMyRecipes({ query: { enabled: canSubmitRecipes, staleTime: 30_000 } });
  const data = dashboard.data;
  const of = (count: number, limit: number | null) => (limit === null ? String(count) : `${String(count)} / ${String(limit)}`);
  return (
    <CardShell
      tone="rose"
      name="kitchen"
      icon={<BookmarkIcon size={16} />}
      label={t('kitchenHome.kitchenTitle')}
      state={dashboard.isError ? 'error' : data === undefined ? 'loading' : 'ready'}
      onRetry={() => {
        void dashboard.refetch();
      }}
      value={t('kitchenHome.kitchen.saved', { count: data?.savedRecipeCount ?? 0 })}
      to={paths.dashboard(lang)}
      linkLabel={t('kitchenHome.kitchenLink')}
    >
      <dl className={styles.facts} data-cy="home-card-kitchen-facts">
        <div className={styles.fact}>
          <dt>{t('kitchenHome.kitchen.recipes')}</dt>
          <dd data-cy="home-card-kitchen-recipes">{of(data?.savedRecipeCount ?? 0, data?.savedRecipeLimit ?? null)}</dd>
        </div>
        <div className={styles.fact}>
          <dt>{t('kitchenHome.kitchen.menus')}</dt>
          <dd data-cy="home-card-kitchen-menus">{of(data?.savedMenuCount ?? 0, data?.savedMenuLimit ?? null)}</dd>
        </div>
        {canUseCookbooks && cookbooks.data ? (
          <div className={styles.fact}>
            <dt>{t('kitchenHome.kitchen.cookbooks')}</dt>
            <dd data-cy="home-card-kitchen-cookbooks">{of(cookbooks.data.count, cookbooks.data.limit)}</dd>
          </div>
        ) : null}
        {canSubmitRecipes && mine.data ? (
          <div className={styles.fact}>
            <dt>{t('kitchenHome.kitchen.mine')}</dt>
            <dd data-cy="home-card-kitchen-mine">{mine.data.items.length}</dd>
          </div>
        ) : null}
      </dl>
    </CardShell>
  );
}

/** The four Kitchen Home cards: fridge, planner, shopping list and My Kitchen, each with its own counts and states. */
export function HomeCards() {
  return (
    <ul className={styles.grid} data-cy="home-cards">
      <li className={styles.item}>
        <FridgeCard />
      </li>
      <li className={styles.item}>
        <PlannerCard />
      </li>
      <li className={styles.item}>
        <ShoppingCard />
      </li>
      <li className={styles.item}>
        <KitchenCard />
      </li>
    </ul>
  );
}
