import { cx } from '../cx';
import styles from './Button.module.css';

export type ButtonVariant = 'primary' | 'dark' | 'outline' | 'secondary' | 'gold' | 'ghost' | 'tint' | 'link' | 'danger';
export type ButtonSize = 'sm' | 'md' | 'lg' | 'xl';

export interface ButtonLookProps {
  /** Visual style. primary = berry pill, tint = berry-tint pill, ghost = berry outline, dark = ink, outline = bordered, secondary = white with soft border, danger = destructive action (red). */
  variant?: ButtonVariant;
  size?: ButtonSize;
  /** Full-width button. */
  block?: boolean;
}

export function buttonClasses({ variant = 'primary', size = 'md', block = false }: ButtonLookProps, extra?: string): string {
  return cx(styles.button, styles[size], styles[variant], block && styles.block, extra);
}

export const spinnerClass = styles.spinner;
