import type { ReactNode } from 'react';
import { Card, type CardTone } from '../Card/Card';
import styles from './SummaryCard.module.css';

export interface SummaryCardProps {
  /** Short label shown above the value (already translated). */
  label: string;
  /** The headline figure or text. */
  value: ReactNode;
  /** Optional supporting line under the value. */
  hint?: ReactNode;
  /** Optional decorative icon beside the label. */
  icon?: ReactNode;
  /** Extra content below the hint (lists, a strip, links). */
  children?: ReactNode;
  tone?: CardTone;
  className?: string;
  'data-cy'?: string;
}

/** A stat card: small caps label, big display value, optional hint. Used by the dashboard and admin overviews. */
export function SummaryCard({ label, value, hint, icon, children, tone = 'plain', className, 'data-cy': dataCy }: SummaryCardProps) {
  return (
    <Card tone={tone} className={className} data-cy={dataCy}>
      <div className={styles.summary}>
        <p className={styles.header}>
          {icon ? <span className={styles.icon}>{icon}</span> : null}
          <span>{label}</span>
        </p>
        <p className={styles.value}>{value}</p>
        {hint ? <p className={styles.hint}>{hint}</p> : null}
        {children}
      </div>
    </Card>
  );
}
