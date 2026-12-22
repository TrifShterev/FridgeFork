import { useId, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { Course } from '../catalogue';
import { cx } from '../cx';
import { formatDuration } from '../format';
import { formatNumber, type CardNutrition } from '../nutritionFormat';
import { CheckIcon } from '../Icon/icons';
import { TicketPhoto } from '../RecipeTicket/TicketPhoto';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './MenuTicket.module.css';

export interface MenuTicketCourse {
  /** starter, main or dessert. */
  course: Course;
  /** Plain text (never HTML). */
  title: string;
  href: string;
  minutes: number;
  imageUrl?: string | null;
  /** Stable text (the slug) that picks the placeholder photo. */
  seed: string;
  /** Energy per serving of this course. The menu shows its per-person total only when every course has one. */
  nutrition?: CardNutrition | null;
  /** This course comes from another cuisine (shows the "borrowed" note). */
  borrowed?: boolean;
  /** The recipe is no longer listed: the title is plain text, not a link. */
  gone?: boolean;
}

export interface MenuTicketProps {
  /** 1-based position, printed as "MENU 1". */
  index: number;
  /** Menu name, e.g. "Italian menu". Plain text. */
  title: string;
  courses: readonly MenuTicketCourse[];
  totalMinutes: number;
  /** Names of products the menu is missing. Empty = "Nothing missing". */
  missing: readonly string[];
  /** Link target of "Cook this menu →". Omit to hide the pill. */
  cookHref?: string;
  /** Save button (a slot, so ui/ stays free of feature code). */
  saveAction?: ReactNode;
  /** "Plan it" button (a slot). */
  planAction?: ReactNode;
  /** Extra action such as "Add missing to shopping list" (a slot). */
  footerAction?: ReactNode;
  /** Greyed out, no actions. */
  unavailable?: boolean;
  className?: string;
  /** Renders a `<div>` instead of the `<li>` when the ticket is not a direct child of a list (e.g. already inside an `<li>`). */
  standalone?: boolean;
  /** Root selector (default "menu-ticket"). Children: `-header`, `-title`, `-photos`, `-course-<course>`, `-recipe` (the course links), `-total`, `-missing`, `-borrowed`, `-nutrition`, `-save-slot`, `-plan-slot` (the slot wrappers; the buttons inside carry their own `-save` / `-plan`), `-footer-action`, `-cook`. */
  'data-cy'?: string;
}

/** Per-person energy of a three-course menu: the sum of its courses, only when all three have a value (never a partial sum). */
function menuEnergy(courses: readonly MenuTicketCourse[]): { kcal: number; estimated: boolean } | null {
  if (courses.length !== 3) return null;
  let kcal = 0;
  let estimated = false;
  for (const row of courses) {
    if (row.gone || !row.nutrition) return null;
    kcal += row.nutrition.kcal;
    estimated ||= row.nutrition.status === 'medium';
  }
  return { kcal: Math.round(kcal / 10) * 10, estimated };
}

/** A three-course menu as a longer order ticket: photo strip, printed course lines, totals. Renders an `<li>`. */
export function MenuTicket({
  index,
  title,
  courses,
  totalMinutes,
  missing,
  cookHref,
  saveAction,
  planAction,
  footerAction,
  unavailable = false,
  className,
  standalone = false,
  'data-cy': dataCy = 'menu-ticket',
}: MenuTicketProps) {
  const Wrapper = standalone ? 'div' : 'li';
  const { t, i18n } = useTranslation();
  const titleId = useId();
  const sel = (suffix: string) => `${dataCy}-${suffix}`;

  const perPerson = menuEnergy(courses);

  return (
    <Wrapper className={styles.item}>
      <article className={cx(styles.ticket, unavailable && styles.unavailable, className)} aria-labelledby={titleId} data-cy={dataCy}>
        <span className={styles.clip} aria-hidden="true" />
        <div className={styles.paper}>
          <header className={styles.header} data-cy={sel('header')}>
            <span>{t('menuTicket.header', { n: index })}</span>
            <span data-cy={sel('total-header')}>{t('menuTicket.total', { time: formatDuration(t, totalMinutes) })}</span>
          </header>

          <div className={styles.body}>
            <h3 id={titleId} className={styles.title} data-cy={sel('title')}>
              {title}
            </h3>

            <ul className={styles.photos} aria-hidden="true" data-cy={sel('photos')}>
              {courses.map((row) => (
                <li key={row.course}>
                  <TicketPhoto imageUrl={row.imageUrl} alt="" course={row.course} seed={row.seed} data-cy={sel(`photo-${row.course}`)} />
                </li>
              ))}
            </ul>

            <ol className={styles.courses}>
              {courses.map((row) => (
                <li key={row.course} className={styles.course} data-cy={sel(`course-${row.course}`)}>
                  <span className={styles.courseName}>{t(`course.${row.course}`)}</span>
                  {unavailable || row.gone ? (
                    <span className={cx(styles.dish, row.gone && styles.gone)} data-cy={row.gone ? sel('gone') : undefined}>
                      {row.title}
                    </span>
                  ) : (
                    <Link to={row.href} className={styles.dish} data-cy={sel('recipe')}>
                      {row.title}
                    </Link>
                  )}
                  <span className={styles.minutes}>{row.gone ? '' : formatDuration(t, row.minutes)}</span>
                  {row.borrowed ? (
                    <span className={styles.borrowed} data-cy={sel('borrowed')}>
                      {t('results.borrowed')}
                    </span>
                  ) : null}
                </li>
              ))}
            </ol>

            <p className={styles.total} data-cy={sel('total')}>
              {t('menuTicket.total', { time: formatDuration(t, totalMinutes) })}
            </p>
            {perPerson ? (
              <p className={styles.energy} data-cy={sel('nutrition')}>
                {perPerson.estimated ? (
                  <>
                    <span aria-hidden="true">≈ </span>
                    <VisuallyHidden>{t('nutrition.approximately')} </VisuallyHidden>
                  </>
                ) : null}
                {t('nutrition.menuPerPerson', { value: formatNumber(i18n.language, perPerson.kcal) })}
              </p>
            ) : null}
            <p className={cx(styles.status, missing.length > 0 ? styles.missing : styles.complete)} data-cy={sel('missing')}>
              {missing.length > 0 ? (
                t('recipeCard.missing', { items: missing.join(', ') })
              ) : (
                <>
                  <CheckIcon size={14} />
                  {t('recipeCard.nothingMissing')}
                </>
              )}
            </p>

            {!unavailable && footerAction && missing.length > 0 ? (
              <div className={styles.slot} data-cy={sel('footer-action')}>
                {footerAction}
              </div>
            ) : null}
          </div>

          {!unavailable && (saveAction || planAction || cookHref) ? (
            <footer className={styles.footer}>
              {saveAction ? (
                <div className={styles.slot} data-cy={sel('save-slot')}>
                  {saveAction}
                </div>
              ) : null}
              {planAction ? (
                <div className={styles.slot} data-cy={sel('plan-slot')}>
                  {planAction}
                </div>
              ) : null}
              {cookHref ? (
                <Link to={cookHref} className={styles.cook} data-cy={sel('cook')}>
                  {t('menuTicket.cookMenu')}
                </Link>
              ) : null}
            </footer>
          ) : null}
        </div>
      </article>
    </Wrapper>
  );
}
