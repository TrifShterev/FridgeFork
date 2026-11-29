import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { mediaUrl } from '../../../api/http';
import type { MealPlanEntryDto } from '../../../api/generated/model/mealPlanEntryDto';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { cx } from '../../../ui/cx';
import { ActionMenu, type ActionMenuItem } from '../../../ui/ActionMenu/ActionMenu';
import { ListIcon, LockIcon, PlusIcon } from '../../../ui/Icon/icons';
import { VisuallyHidden } from '../../../ui/VisuallyHidden/VisuallyHidden';
import { useCapabilities } from '../../auth/session';
import { useSaveGate } from '../../auth/saveGateContext';
import { useMenuTitle } from '../kitchenText';
import { formatDay, formatEntryTime, MEAL_SLOTS } from './plannerDates';
import styles from './Planner.module.css';

export interface WeekMatrixProps {
  /** The seven days of the week, Monday first. */
  days: readonly string[];
  entriesByDate: ReadonlyMap<string, readonly MealPlanEntryDto[]>;
  todayDate: string;
  /** Days after this date are locked; null when the plan has no limit. */
  lastPlannable: string | null;
  removingId: string | null;
  onOpenDay: (date: string) => void;
  onAdd: (date: string, slot: MealSlot) => void;
  onMove: (entry: MealPlanEntryDto) => void;
  onRemove: (entry: MealPlanEntryDto) => void;
}

/** The first photo of a planned recipe, or of the first dish of a planned menu. */
function thumbOf(entry: MealPlanEntryDto): string | undefined {
  const { recipe, menu } = entry.target;
  if (recipe) return mediaUrl(recipe.imageUrl);
  for (const item of menu?.items ?? []) {
    const url = mediaUrl(item.recipe?.imageUrl);
    if (url) return url;
  }
  return undefined;
}

interface MatrixEntryProps {
  entry: MealPlanEntryDto;
  removing: boolean;
  onAdd: (date: string, slot: MealSlot) => void;
  onMove: (entry: MealPlanEntryDto) => void;
  onRemove: (entry: MealPlanEntryDto) => void;
}

function MatrixEntry({ entry, removing, onAdd, onMove, onRemove }: MatrixEntryProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const menuTitle = useMenuTitle();
  const { canUseShoppingList } = useCapabilities();
  const { requestAddToList } = useSaveGate();
  const { recipe, menu } = entry.target;
  const gone = recipe === null && menu === null;
  const title = recipe?.title ?? (menu ? menuTitle(menu) : t('kitchen.planner.entryGone'));
  const thumb = thumbOf(entry);
  const recipeIds = recipe ? [recipe.recipeId] : (menu?.items.flatMap((item) => (item.recipe === null ? [] : [item.recipeId])) ?? []);

  const items: ActionMenuItem[] = [];
  if (canUseShoppingList && recipeIds.length > 0) {
    items.push({
      key: 'list',
      label: t('shoppingList.addMissingToList'),
      icon: <ListIcon size={18} />,
      onSelect: () => {
        void requestAddToList({ recipeIds, ...(recipe && entry.servings !== null ? { servings: entry.servings } : {}) });
      },
      'data-cy': 'kitchen-planner-entry-add-to-list',
    });
  }
  items.push(
    {
      key: 'move',
      label: t('kitchen.planner.move'),
      onSelect: () => {
        onMove(entry);
      },
      'data-cy': 'kitchen-planner-entry-move',
    },
    {
      key: 'another',
      label: t('kitchen.planner.addAnother'),
      icon: <PlusIcon size={18} />,
      onSelect: () => {
        onAdd(entry.date, entry.slot);
      },
      'data-cy': 'kitchen-planner-entry-add-another',
    },
    {
      key: 'remove',
      label: t('dashboard.remove'),
      tone: 'danger',
      disabled: removing,
      onSelect: () => {
        onRemove(entry);
      },
      'data-cy': 'kitchen-planner-entry-remove',
    },
  );

  return (
    <li className={styles.mEntry} data-cy="kitchen-planner-entry" data-entry-id={entry.id}>
      <div className={styles.mEntryMain}>
        {thumb ? (
          <img className={styles.mThumb} src={thumb} alt="" width={36} height={36} loading="lazy" decoding="async" />
        ) : (
          <span className={styles.mThumbBlank} aria-hidden="true" />
        )}
        <span className={styles.mEntryText}>
          {entry.time ? (
            <span className={styles.entryTime} data-cy="kitchen-planner-entry-time">
              {formatEntryTime(lang, entry.time)}
            </span>
          ) : null}
          {recipe ? (
            <Link to={paths.recipe(lang, recipe.slug)} className={styles.mEntryTitle} data-cy="kitchen-planner-entry-title">
              {title}
            </Link>
          ) : (
            <span className={gone ? styles.entryGone : styles.mEntryTitle} data-cy={gone ? 'kitchen-planner-entry-unavailable' : 'kitchen-planner-entry-title'}>
              {title}
            </span>
          )}
          {menu ? (
            <span className={styles.mChip} data-cy="kitchen-planner-entry-menu-chip">
              {t('kitchen.planner.menuKind')}
            </span>
          ) : null}
          {entry.servings === null ? null : (
            <span className={styles.entryMeta} data-cy="kitchen-planner-entry-servings">
              {t('recipeCard.servings', { count: entry.servings })}
            </span>
          )}
        </span>
      </div>
      <ActionMenu
        size="sm"
        label={t('kitchen.planner.entryActions', { title })}
        items={items}
        className={styles.mMenu}
        data-cy="kitchen-planner-entry-menu"
      />
    </li>
  );
}

/** The week as a slot × day matrix: a mint cell per slot and day with the planned meals, and a "+" in empty cells. */
export function WeekMatrix({ days, entriesByDate, todayDate, lastPlannable, removingId, onOpenDay, onAdd, onMove, onRemove }: WeekMatrixProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const isLocked = (date: string) => lastPlannable !== null && date > lastPlannable;

  return (
    <div className={styles.matrix} data-cy="kitchen-planner-matrix">
      <div className={styles.mCorner} aria-hidden="true" />
      {days.map((day) => {
        const today = day === todayDate;
        const locked = isLocked(day);
        return (
          <div
            key={day}
            className={cx(styles.mDayHead, today && styles.mDayToday, locked && styles.mDayLocked)}
            aria-current={today ? 'date' : undefined}
            data-cy="kitchen-planner-day"
            data-date={day}
          >
            <button
              type="button"
              className={styles.mDayButton}
              aria-label={`${formatDay(lang, day, { weekday: 'short' })} ${formatDay(lang, day, { day: 'numeric' })}, ${formatDay(lang, day, { weekday: 'long', day: 'numeric', month: 'long' })}`}
              onClick={() => {
                onOpenDay(day);
              }}
              data-cy="kitchen-planner-day-open"
            >
              <span className={styles.mDow}>{formatDay(lang, day, { weekday: 'short' })}</span>
              <span className={styles.mDom}>{formatDay(lang, day, { day: 'numeric' })}</span>
            </button>
            {locked ? (
              <span className={styles.mLock} data-cy="kitchen-planner-locked">
                <LockIcon size={14} />
                <VisuallyHidden>{t('kitchen.planner.locked')}</VisuallyHidden>
              </span>
            ) : null}
          </div>
        );
      })}
      {MEAL_SLOTS.map((slot) => {
        const slotName = t(`kitchen.slot.${slot}`);
        return (
          <div key={slot} className={styles.mRow} data-cy={`kitchen-planner-slot-${slot}`}>
            <div className={styles.mSlotName}>{slotName}</div>
            {days.map((day) => {
              const dayName = formatDay(lang, day, { weekday: 'long', day: 'numeric', month: 'short' });
              const inSlot = (entriesByDate.get(day) ?? []).filter((entry) => entry.slot === slot);
              const locked = isLocked(day);
              return (
                <div
                  key={day}
                  className={cx(styles.mCell, locked && styles.mCellLocked, inSlot.length === 0 && styles.mCellEmpty)}
                  data-cy="kitchen-planner-cell"
                  data-date={day}
                  data-slot={slot}
                >
                  {inSlot.length > 0 ? (
                    <ul className={styles.mEntries}>
                      {inSlot.map((entry) => (
                        <MatrixEntry key={entry.id} entry={entry} removing={removingId === entry.id} onAdd={onAdd} onMove={onMove} onRemove={onRemove} />
                      ))}
                    </ul>
                  ) : locked ? null : (
                    <button
                      type="button"
                      className={styles.mAdd}
                      aria-label={t('kitchen.planner.addAria', { slot: slotName, date: dayName })}
                      onClick={() => {
                        onAdd(day, slot);
                      }}
                      data-cy={`kitchen-planner-add-${slot}`}
                    >
                      <PlusIcon size={16} />
                    </button>
                  )}
                </div>
              );
            })}
          </div>
        );
      })}
    </div>
  );
}
