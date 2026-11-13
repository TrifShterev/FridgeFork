import type { ReactNode } from 'react';
import { useId } from 'react';
import { cx } from '../cx';
import styles from './LockedFeature.module.css';

export interface LockedFeatureProps {
  /** Decorative icon in the tinted tile. */
  icon?: ReactNode;
  title: string;
  /** The pitch under the title. */
  body: string;
  /** Extra content between the pitch and the actions (e.g. a list of what each plan adds). */
  children?: ReactNode;
  /** Buttons or links; they sit in a wrapping row. */
  actions?: ReactNode;
  /** `h1` when the locked feature is the whole page, `h2` when it is a card on a page. */
  headingLevel?: 'h1' | 'h2';
  /** Large title and roomy padding (a whole page) or the compact card variant. */
  size?: 'page' | 'card';
  className?: string;
  /** Root selector; the title gets `${data-cy}-title`. Put your own selectors on the actions. */
  'data-cy'?: string;
}

/** A feature the signed-in plan does not include: what it is, what unlocks it, and where to go. */
export function LockedFeature({
  icon,
  title,
  body,
  children,
  actions,
  headingLevel = 'h2',
  size = 'card',
  className,
  'data-cy': dataCy,
}: LockedFeatureProps) {
  const titleId = useId();
  const Heading = headingLevel;
  return (
    <section className={cx(styles.root, size === 'card' && styles.card, className)} aria-labelledby={titleId} data-cy={dataCy}>
      {icon ? (
        <span className={styles.icon} aria-hidden="true">
          {icon}
        </span>
      ) : null}
      <Heading id={titleId} className={cx(styles.title, size === 'card' && styles.cardTitle)} data-cy={dataCy ? `${dataCy}-title` : undefined}>
        {title}
      </Heading>
      <p className={styles.body} data-cy={dataCy ? `${dataCy}-body` : undefined}>
        {body}
      </p>
      {children}
      {actions ? <div className={styles.actions}>{actions}</div> : null}
    </section>
  );
}
