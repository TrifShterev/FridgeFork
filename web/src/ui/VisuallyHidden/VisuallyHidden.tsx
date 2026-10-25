import type { HTMLAttributes } from 'react';
import { cx } from '../cx';
import styles from './VisuallyHidden.module.css';

/** Text for screen readers only. */
export function VisuallyHidden({ className, ...rest }: HTMLAttributes<HTMLSpanElement> & { 'data-cy'?: string }) {
  return <span {...rest} className={cx(styles.hidden, className)} />;
}
