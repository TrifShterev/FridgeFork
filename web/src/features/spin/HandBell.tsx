import { useEffect, useId, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { cx } from '../../ui/cx';
import { useReducedMotion } from '../../ui/useReducedMotion';
import styles from './HandBell.module.css';

/** The bell swings once, then calls `onRing`. Must match the `ring` keyframes in HandBell.module.css. */
const SWING_MS = 450;

export interface HandBellProps {
  /** Called after the bell has swung once (at once under reduced motion). */
  onRing: () => void;
  /** Off: native `disabled` (e.g. while a spin is running). */
  disabled?: boolean;
  /** A visible reason the bell is off (e.g. "Next spin in 2 h 10 min"; it may hold a paragraph, so it sits in a div). The bell then stays focusable with `aria-disabled`. */
  reason?: ReactNode;
  /** `lg` is the hero bell; `sm` is the 0.55 scale for mobile and the landing page. */
  size?: 'lg' | 'sm';
  /** Override the decorative note for contexts with a distinct call to action. */
  note?: string;
  /** Override the screen-reader label for contexts with a distinct action. */
  label?: string;
  className?: string;
  /** Root selector (default "spin-bell"). The reason line gets `<data-cy>-reason`. */
  'data-cy'?: string;
}

/** The golden hand bell that starts "Spin the Fork". A real button; the drawing and note are decorative. */
export function HandBell({ onRing, disabled = false, reason, size = 'lg', note, label, className, 'data-cy': dataCy = 'spin-bell' }: HandBellProps) {
  const { t } = useTranslation();
  const reasonId = useId();
  const reducedMotion = useReducedMotion();
  const [swinging, setSwinging] = useState(false);
  const timer = useRef<number | null>(null);
  const hasReason = reason !== undefined && reason !== null && reason !== false;

  useEffect(
    () => () => {
      if (timer.current !== null) window.clearTimeout(timer.current);
    },
    [],
  );

  const ring = () => {
    if (timer.current !== null) return;
    if (reducedMotion) {
      onRing();
      return;
    }
    setSwinging(true);
    timer.current = window.setTimeout(() => {
      timer.current = null;
      setSwinging(false);
      onRing();
    }, SWING_MS);
  };

  return (
    <div className={cx(styles.root, size === 'sm' && styles.sm, className)}>
      <button
        type="button"
        className={cx(styles.button, !disabled && !hasReason && styles.ready, swinging && styles.swinging)}
        aria-disabled={hasReason ? true : undefined}
        aria-describedby={hasReason ? reasonId : undefined}
        disabled={disabled && !hasReason}
        onClick={() => {
          if (disabled || hasReason) return;
          ring();
        }}
        data-cy={dataCy}
      >
        <svg className={styles.drawing} viewBox="0 0 120 140" width="120" height="140" aria-hidden="true" focusable="false">
          <g className={styles.bell}>
            <rect className={styles.handle} x="53" y="82" width="14" height="46" rx="7" />
            <rect className={styles.grip} x="50" y="122" width="20" height="10" rx="5" />
            <path className={styles.dome} d="M20 84c0-26 15-46 40-46s40 20 40 46v6H20z" />
            <path className={styles.shine} d="M34 80c1-14 8-26 18-31" />
            <rect className={styles.lip} x="14" y="84" width="92" height="12" rx="6" />
            <circle className={styles.knob} cx="60" cy="34" r="6" />
            <path className={styles.swish} d="M10 56c-4 8-4 16 0 24M110 56c4 8 4 16 0 24M2 50c-6 12-6 26 0 38M118 50c6 12 6 26 0 38" />
          </g>
        </svg>
        <span className={styles.note}>{note ?? t('spin.bell.note')}</span>
        <span className={styles.srOnly}> {label ?? t('spin.bell.label')}</span>
      </button>
      {hasReason ? (
        <div id={reasonId} className={styles.reason} data-cy={`${dataCy}-reason`}>
          {reason}
        </div>
      ) : null}
    </div>
  );
}
