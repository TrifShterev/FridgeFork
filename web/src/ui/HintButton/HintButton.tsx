import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button, type ButtonProps } from '../Button/Button';
import { cx } from '../cx';
import styles from './HintButton.module.css';

export interface HintButtonProps extends Omit<ButtonProps, 'aria-describedby'> {
  /** Plain-text hint. Shown as a tooltip on hover and keyboard focus, and by the "!" icon on tap. */
  hint: string;
  /** Selector for the hint text. The "!" icon gets `${hintDataCy}-info`. */
  hintDataCy?: string;
  /** Class for the wrapper that holds the button, the "!" icon and the hint. */
  wrapperClassName?: string;
}

/**
 * A button with a hint. Hover and keyboard focus show the hint as a tooltip; a small "!" icon next to
 * the button shows the same hint on tap (touch has no hover) or Enter/Space. Both controls are described
 * by the hint (`aria-describedby`). Escape or a tap outside closes a tapped hint.
 */
export function HintButton({ hint, hintDataCy, wrapperClassName, children, ...buttonProps }: HintButtonProps) {
  const { t } = useTranslation();
  const hintId = useId();
  const wrapRef = useRef<HTMLSpanElement>(null);
  const [pinned, setPinned] = useState(false);
  const [engaged, setEngaged] = useState(false); // hovered or focused: the tooltip is showing
  const [dismissed, setDismissed] = useState(false); // Escape hides it until the pointer or focus leaves
  const pointerInRef = useRef(false);
  const focusInRef = useRef(false);

  const sync = () => {
    const next = pointerInRef.current || focusInRef.current;
    setEngaged(next);
    if (!next) setDismissed(false);
  };

  // WCAG 1.4.13: Escape dismisses the tooltip in every mode (hover, focus, tapped).
  useEffect(() => {
    if (!engaged || dismissed) return;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') setDismissed(true);
    };
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
    };
  }, [engaged, dismissed]);

  useEffect(() => {
    if (!pinned) return;
    const onPointerDown = (event: PointerEvent) => {
      if (event.target instanceof Node && wrapRef.current?.contains(event.target)) return;
      setPinned(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') setPinned(false);
    };
    document.addEventListener('pointerdown', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('pointerdown', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
    };
  }, [pinned]);

  return (
    <span
      ref={wrapRef}
      className={cx(styles.wrap, wrapperClassName, dismissed && styles.dismissed)}
      onMouseEnter={() => {
        pointerInRef.current = true;
        sync();
      }}
      onMouseLeave={() => {
        pointerInRef.current = false;
        sync();
      }}
      onFocus={() => {
        focusInRef.current = true;
        sync();
      }}
      onBlur={() => {
        focusInRef.current = false;
        sync();
      }}
    >
      <Button {...buttonProps} aria-describedby={hintId}>
        {children}
      </Button>
      <button
        type="button"
        className={styles.info}
        aria-label={t('hint.show')}
        aria-describedby={hintId}
        aria-expanded={pinned}
        onClick={() => {
          setPinned((value) => !value);
        }}
        data-cy={hintDataCy ? `${hintDataCy}-info` : undefined}
      >
        <span aria-hidden="true">!</span>
      </button>
      <span id={hintId} role="tooltip" className={cx(styles.tooltip, pinned && !dismissed && styles.pinned)} data-cy={hintDataCy}>
        {hint}
      </span>
    </span>
  );
}
