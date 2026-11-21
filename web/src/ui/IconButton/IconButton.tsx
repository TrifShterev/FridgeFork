import type { ButtonHTMLAttributes, ReactNode, Ref } from 'react';
import { cx } from '../cx';
import styles from './IconButton.module.css';

export interface IconButtonProps extends Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'aria-label' | 'children'> {
  /** The icon (decorative). */
  icon: ReactNode;
  /** Accessible name. Required: an icon-only button has no visible text. */
  'aria-label': string;
  /** `inverse` for buttons on a dark background (toasts). */
  tone?: 'default' | 'inverse';
  /** `sm` keeps a 36px box for dense rows; the default is the 44px target. */
  size?: 'sm' | 'md';
  /** Round (pill) instead of the rounded square. */
  round?: boolean;
  ref?: Ref<HTMLButtonElement>;
  'data-cy'?: string;
}

/** Icon-only button: 44px target, required accessible name, hover and focus-visible states. */
export function IconButton({ icon, tone = 'default', size = 'md', round, className, type = 'button', ...rest }: IconButtonProps) {
  return (
    <button
      {...rest}
      // eslint-disable-next-line react/button-has-type -- type is constrained by ButtonHTMLAttributes and defaults to "button"
      type={type}
      className={cx(styles.button, styles[size], tone === 'inverse' && styles.inverse, round && styles.round, className)}
    >
      {icon}
    </button>
  );
}
