import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { MealPlanEntryDto } from '../../../api/generated/model/mealPlanEntryDto';
import type { MealSlot } from '../../../api/generated/model/mealSlot';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { cx } from '../../../ui/cx';
import { LockIcon, PlusIcon } from '../../../ui/Icon/icons';
import { useNextPlan } from '../../pro/useNextPlan';
import { KitchenAddToList } from '../KitchenAddToList';
import { useMenuTitle } from '../kitchenText';
import { formatDay, formatEntryTime, MEAL_SLOTS } from './plannerDates';
import styles from './Planner.module.css';

export interface DayBlockProps {
  /** `yyyy-MM-dd`. */
  date: string;
  /** The day's entries, ordered by slot then position. */
  entries: readonly MealPlanEntryDto[];
  /** The day is past the last date the plan allows. */
  locked: boolean;
  today: boolean;
  /** Show the date above the slots (the week view); the day view has it in the page title. */
  showHead: boolean;
  /** Id of the entry being removed, to show it busy. */
  removingId: string | null;
  onOpenDay: (date: string) => void;
  onAdd: (date: string, slot: MealSlot) => void;
  onMove: (entry: MealPlanEntryDto) => void;
  onRemove: (entry: MealPlanEntryDto) => void;
}

/** One day of the planner: four meal slots, each with its entries and a "+" to plan something. */
export function DayBlock({ date, entries, locked, today, showHead, removingId, onOpenDay, onAdd, onMove, onRemove }: DayBlockProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const nextPlan = useNextPlan();
  const menuTitle = useMenuTitle();
  const dayName = formatDay(lang, date, { weekday: 'long', day: 'numeric', month: 'short' });

  return (
    <section
      className={cx(styles.day, today && styles.dayToday, locked && styles.dayLocked)}
      aria-label={dayName}
      aria-current={today ? 'date' : undefined}
      data-cy="kitchen-planner-day"
      data-date={date}
    >
      {showHead || locked ? (
        <div className={styles.dayHead}>
          {showHead ? (
            <h3 className={styles.dayName}>
              <button
                type="button"
                className={styles.dayLink}
                onClick={() => {
                  onOpenDay(date);
                }}
                data-cy="kitchen-planner-day-open"
              >
                {dayName}
              </button>
            </h3>
          ) : null}
          {locked ? (
            <p className={styles.lock} data-cy="kitchen-planner-locked">
              <LockIcon size={14} /> {t('kitchen.planner.locked')}{' '}
              <Link to={nextPlan === null ? paths.pro(lang) : paths.pro(lang, { plan: nextPlan })} className={styles.lockLink} data-cy="kitchen-planner-locked-pro">
                {t(nextPlan === 'premium' ? 'upsell.goPremium' : 'upsell.getPro')}
              </Link>
            </p>
          ) : null}
        </div>
      ) : null}

      <div className={styles.slots}>
        {MEAL_SLOTS.map((slot) => {
          const inSlot = entries.filter((entry) => entry.slot === slot);
          const slotName = t(`kitchen.slot.${slot}`);
          return (
            <div key={slot} className={styles.slot} data-cy={`kitchen-planner-slot-${slot}`}>
              <div className={styles.slotHead}>
                <h4 className={styles.slotName}>{slotName}</h4>
                {locked ? null : (
                  <Button
                    variant="outline"
                    size="sm"
                    aria-label={t('kitchen.planner.addAria', { slot: slotName, date: dayName })}
                    onClick={() => {
                      onAdd(date, slot);
                    }}
                    data-cy={`kitchen-planner-add-${slot}`}
                  >
                    <PlusIcon />
                  </Button>
                )}
              </div>
              {inSlot.length === 0 ? (
                <p className={styles.slotEmpty}>{t('kitchen.planner.slotEmpty')}</p>
              ) : (
                <ul className={styles.entries}>
                  {inSlot.map((entry) => {
                    const { recipe, menu } = entry.target;
                    const title = recipe?.title ?? (menu ? menuTitle(menu) : null);
                    const shown = title ?? t('kitchen.planner.entryGone');
                    return (
                      <li key={entry.id} className={styles.entry} data-cy="kitchen-planner-entry" data-entry-id={entry.id}>
                        <div className={styles.entryMain}>
                          {entry.time ? (
                            <span className={styles.entryTime} data-cy="kitchen-planner-entry-time">
                              {formatEntryTime(lang, entry.time)}
                            </span>
                          ) : null}
                          {recipe ? (
                            <Link to={paths.recipe(lang, recipe.slug)} className={styles.entryTitle} data-cy="kitchen-planner-entry-title">
                              {shown}
                            </Link>
                          ) : (
                            <span className={title === null ? styles.entryGone : styles.entryTitle} data-cy={title === null ? 'kitchen-planner-entry-unavailable' : 'kitchen-planner-entry-title'}>
                              {shown}
                            </span>
                          )}
                          {menu ? <span className={styles.entryMeta}>{t('kitchen.planner.menuKind')}</span> : null}
                          {menu ? (
                            <ul className={styles.entryCourses} data-cy="kitchen-planner-menu-courses">
                              {menu.items.map((item) => (
                                <li key={item.recipeId} className={styles.entryCourse}>
                                  {item.recipe ? (
                                    <Link to={paths.recipe(lang, item.recipe.slug)} className={styles.entryCourseLink} data-cy="kitchen-planner-menu-recipe">
                                      {item.recipe.title}
                                    </Link>
                                  ) : (
                                    <span data-cy="kitchen-planner-menu-unavailable">{t('dashboard.menuDishGone')}</span>
                                  )}
                                </li>
                              ))}
                            </ul>
                          ) : null}
                          {entry.servings === null ? null : (
                            <span className={styles.entryMeta} data-cy="kitchen-planner-entry-servings">
                              {t('recipeCard.servings', { count: entry.servings })}
                            </span>
                          )}
                        </div>
                        <div className={styles.entryActions}>
                          <KitchenAddToList
                            recipeIds={recipe ? [recipe.recipeId] : (menu?.items.flatMap((item) => (item.recipe === null ? [] : [item.recipeId])) ?? [])}
                            servings={recipe && entry.servings !== null ? entry.servings : undefined}
                            title={shown}
                            data-cy="kitchen-planner-entry-add-to-list"
                          />
                          <Button
                            variant="outline"
                            size="sm"
                            aria-label={t('kitchen.planner.moveAria', { title: shown })}
                            onClick={() => {
                              onMove(entry);
                            }}
                            data-cy="kitchen-planner-entry-move"
                          >
                            {t('kitchen.planner.move')}
                          </Button>
                          <Button
                            variant="outline"
                            size="sm"
                            loading={removingId === entry.id}
                            aria-label={t('kitchen.planner.removeAria', { title: shown })}
                            onClick={() => {
                              onRemove(entry);
                            }}
                            data-cy="kitchen-planner-entry-remove"
                          >
                            {t('dashboard.remove')}
                          </Button>
                        </div>
                      </li>
                    );
                  })}
                </ul>
              )}
            </div>
          );
        })}
      </div>
    </section>
  );
}
