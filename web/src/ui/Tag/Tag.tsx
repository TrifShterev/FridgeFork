import type { ReactNode } from 'react';
import { cx } from '../cx';
import styles from './Tag.module.css';

/** success = "In fridge" / "Uses N of your products", pantry = "Pantry", neutral = "Optional",
 *  missing = "Missing", notice = "Found on the web" / "Automatically translated",
 *  diet = a recipe's diet label ("Vegan", "Gluten-free"): soft sage on cream. */
export type TagTone = 'success' | 'pantry' | 'neutral' | 'missing' | 'notice' | 'diet';

export interface TagProps {
  tone?: TagTone;
  size?: 'default' | 'large';
  icon?: ReactNode;
  children: ReactNode;
  className?: string;
  'data-cy'?: string;
}

/** Small non-interactive status label. */
export function Tag({ tone = 'neutral', size = 'default', icon, children, className, 'data-cy': dataCy }: TagProps) {
  return (
    <span className={cx(styles.tag, styles[tone], size === 'large' && styles.large, className)} data-cy={dataCy}>
      {icon}
      {children}
    </span>
  );
}
