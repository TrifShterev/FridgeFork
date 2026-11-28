import { useEffect, useRef, useState, type ReactNode } from 'react';
import { cx } from '../../ui/cx';
import type { SpinPhase, SpinShowSkipProps } from './useSpinShow';
import styles from './TicketRail.module.css';

/** True while the last input was the keyboard: only then does the script focus on the heading show a ring. */
let keyboardUsed = false;

export interface TicketRailProps {
  /** From `useSpinShow`. `idle` and `done` show the tickets; the other phases show `printer`. */
  phase: SpinPhase;
  /** Id of the heading (the section's accessible name), e.g. "results-recipes-title". */
  headingId: string;
  /** Heading shown before the first spin and whenever no show is running. */
  title: string;
  /** Heading once a show has finished, e.g. "Order up! Your 3 recipes". Falls back to `title`. */
  doneTitle?: string;
  /** Heading while the show runs, e.g. "Printing your tickets…". */
  printingTitle: string;
  /** The `TicketPrinter`, shown while a show is running. */
  printer?: ReactNode;
  /** `<li>` tickets (RecipeTicket or MenuTicket). Tilt is for 3 or fewer; more tickets lie flat. */
  children: ReactNode;
  /** Number of tickets (decides tilt). */
  count: number;
  /** Click, Escape, Enter or Space on the rail while a show runs skips it. */
  skipProps?: SpinShowSkipProps;
  className?: string;
  /** Selector of the heading (e.g. "results-recipes-heading"). */
  headingDataCy: string;
  /** Selector of the ticket list (e.g. "results-recipes-grid"). */
  gridDataCy: string;
  /** Selector of the section (default "spin-rail"). */
  'data-cy'?: string;
}

/** Section with a heading, a 12px steel rail, and either the printer (show running) or the tickets hanging from the rail. */
export function TicketRail({
  phase,
  headingId,
  title,
  doneTitle,
  printingTitle,
  printer,
  children,
  count,
  skipProps,
  className,
  headingDataCy,
  gridDataCy,
  'data-cy': dataCy = 'spin-rail',
}: TicketRailProps) {
  const headingRef = useRef<HTMLHeadingElement>(null);
  const active = phase === 'ringing' || phase === 'spinning' || phase === 'printing';

  // Tickets drop onto the rail only after a show (derived while rendering, once a show has started).
  const [dropAfterShow, setDropAfterShow] = useState(false);
  if (active && !dropAfterShow) setDropAfterShow(true);

  // After the show, focus moves to the heading so keyboard and screen-reader users land on the result.
  useEffect(() => {
    const onKey = () => {
      keyboardUsed = true;
    };
    const onPointer = () => {
      keyboardUsed = false;
    };
    document.addEventListener('keydown', onKey, true);
    document.addEventListener('pointerdown', onPointer, true);
    return () => {
      document.removeEventListener('keydown', onKey, true);
      document.removeEventListener('pointerdown', onPointer, true);
    };
  }, []);

  const wasActive = useRef(false);
  useEffect(() => {
    if (wasActive.current && phase === 'done') {
      // Programmatic focus shows a ring only for keyboard users (browsers without `focusVisible` ignore the option).
      headingRef.current?.focus({ focusVisible: keyboardUsed });
    }
    wasActive.current = active;
  }, [active, phase]);

  const scrolls = count > 3;
  const heading = active ? printingTitle : phase === 'done' ? (doneTitle ?? title) : title;

  return (
    <section className={cx(styles.rail, className)} aria-labelledby={headingId} aria-busy={active} data-cy={dataCy}>
      <h2 id={headingId} ref={headingRef} tabIndex={-1} className={styles.heading} data-cy={headingDataCy}>
        {heading}
      </h2>
      {active ? (
        <>
          <div className={styles.steel} aria-hidden="true" />
          {/* The printer is decorative; the click or key skip lives here because the tickets are not on the rail yet.
              Skip is also offered as a real button next to the loader (data-cy spin-skip). */}
          <div className={styles.printing} onClick={skipProps?.onClick} onKeyDown={skipProps?.onKeyDown}>
            {printer}
          </div>
        </>
      ) : (
        // More than 3 tickets hang on ONE rail that scrolls sideways (snap, thin visible scrollbar, the next ticket
        // peeks in): a wrapped second row would hang below the rail with no rail of its own.
        <div
          className={cx(styles.track, scrolls && styles.scrolls)}
          {...(scrolls ? { tabIndex: 0, role: 'region', 'aria-label': heading } : {})}
          data-cy={`${gridDataCy}-track`}
        >
          <div className={styles.steel} aria-hidden="true" />
          <ul className={cx(styles.grid, scrolls && styles.flat, dropAfterShow && phase === 'done' && styles.drop)} data-cy={gridDataCy}>
            {children}
          </ul>
        </div>
      )}
    </section>
  );
}
