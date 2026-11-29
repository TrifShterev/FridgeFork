import { useTranslation } from 'react-i18next';
import type { MealPlanEntryDto } from '../../../api/generated/model/mealPlanEntryDto';
import { useLanguage } from '../../../i18n/useLanguage';
import { cx } from '../../../ui/cx';
import { useMenuTitle } from '../kitchenText';
import { formatDay, formatEntryTime, monthWeeks, weekdayNames } from './plannerDates';
import styles from './Planner.module.css';

/** How many planned titles a month cell lists before "+n". */
const CELL_TITLES = 2;

export interface MonthGridProps {
  /** Any date of the month. */
  month: string;
  entriesByDate: ReadonlyMap<string, readonly MealPlanEntryDto[]>;
  todayDate: string;
  /** Days after this date are locked; null when the plan has no limit. */
  lastPlannable: string | null;
  /** Show the month name above the grid (the quarter view). */
  showName: boolean;
  onOpenDay: (date: string) => void;
}

/** A month as a Monday-first grid of days. Each day shows how much is planned; a click opens that day. */
export function MonthGrid({ month, entriesByDate, todayDate, lastPlannable, showName, onOpenDay }: MonthGridProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const menuTitle = useMenuTitle();
  const name = formatDay(lang, month, { month: 'long', year: 'numeric' });
  const weekdays = weekdayNames(lang, 'short');

  return (
    <section className={styles.month} aria-label={name} data-cy="kitchen-planner-month" data-month={month.slice(0, 7)}>
      {showName ? <h3 className={styles.monthName}>{name}</h3> : null}
      <div className={styles.monthGrid}>
        {weekdays.map((weekday) => (
          <span key={weekday} className={styles.weekday} aria-hidden="true">
            {weekday}
          </span>
        ))}
        {monthWeeks(month)
          .flat()
          .map((day, index) => {
            if (day === null) return <span key={`blank-${String(index)}`} className={cx(styles.cell, styles.cellBlank)} aria-hidden="true" />;
            const entries = entriesByDate.get(day) ?? [];
            const locked = lastPlannable !== null && day > lastPlannable;
            const titles = entries.map((entry) => ({
              id: entry.id,
              text: `${entry.time ? `${formatEntryTime(lang, entry.time)} ` : ""}${entry.target.recipe?.title ?? (entry.target.menu ? menuTitle(entry.target.menu) : t('kitchen.planner.entryGone'))}`,
            }));
            const full = formatDay(lang, day, { dateStyle: 'full' });
            return (
              <button
                key={day}
                type="button"
                className={cx(styles.cell, day === todayDate && styles.cellToday, locked && styles.cellLocked)}
                aria-label={t('kitchen.planner.cellAria', { date: full, count: entries.length })}
                aria-current={day === todayDate ? 'date' : undefined}
                onClick={() => {
                  onOpenDay(day);
                }}
                data-cy="kitchen-planner-day-cell"
                data-date={day}
              >
                <span className={styles.cellNumber}>{Number(day.slice(8))}</span>
                {entries.length > 0 ? (
                  <span className={styles.cellCount} data-cy="kitchen-planner-day-count">
                    {entries.length}
                  </span>
                ) : null}
                {entries.length > 0 ? (
                  <ul className={styles.cellTitles} aria-hidden="true">
                    {titles.slice(0, CELL_TITLES).map((title) => (
                      <li key={title.id} className={styles.cellTitle}>
                        {title.text}
                      </li>
                    ))}
                    {titles.length > CELL_TITLES ? <li>{t('kitchen.planner.more', { count: titles.length - CELL_TITLES })}</li> : null}
                  </ul>
                ) : null}
              </button>
            );
          })}
      </div>
    </section>
  );
}
