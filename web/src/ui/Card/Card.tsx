import type { ElementType, HTMLAttributes } from 'react';
import { cx } from '../cx';
import styles from './Card.module.css';

export type CardTone = 'plain' | 'blush' | 'lavender' | 'mint' | 'peach' | 'rose';

export interface CardProps extends HTMLAttributes<HTMLElement> {
  /** Ground colour. plain = white. The others are the pastel job grounds. */
  tone?: CardTone;
  /** Smaller padding and radius, for dense lists. */
  compact?: boolean;
  /** No padding and clipped corners, for cards that hold a full-bleed tile or photo. */
  flush?: boolean;
  /** Element to render. Defaults to a div; use "section" or "article" when the card is a landmark or an item. */
  as?: ElementType;
  'data-cy'?: string;
}

/** A Kitchen surface: radius-xl, hairline border, berry-tinted shadow. */
export function Card({ tone = 'plain', compact = false, flush = false, as: Tag = 'div', className, children, ...rest }: CardProps) {
  return (
    <Tag {...rest} className={cx(styles.card, tone !== 'plain' && styles[tone], compact && styles.compact, flush && styles.flush, className)}>
      {children}
    </Tag>
  );
}
