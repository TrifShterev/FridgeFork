import type { ReactNode } from 'react';
import { cx } from '../cx';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './Skeleton.module.css';

export interface SkeletonProps {
  shape?: 'text' | 'heading' | 'block' | 'circle';
  width?: 'sm' | 'md' | 'lg' | 'full';
  className?: string;
}

const widthClass = { sm: styles.wSm, md: styles.wMd, lg: styles.wLg, full: styles.wFull };

/** A single decorative placeholder shape (aria-hidden). Wrap groups in SkeletonGroup. */
export function Skeleton({ shape = 'text', width = 'full', className }: SkeletonProps) {
  return (
    <span aria-hidden="true" className={cx(styles.skeleton, styles[shape], shape !== 'circle' && widthClass[width], className)} />
  );
}

export interface SkeletonGroupProps {
  /** Screen-reader text, e.g. t('common.loading'). Omit only before i18n is ready. */
  label?: string;
  children: ReactNode;
  className?: string;
  'data-cy'?: string;
}

/** Busy region around skeleton shapes: announced once as a status. */
export function SkeletonGroup({ label, children, className, 'data-cy': dataCy }: SkeletonGroupProps) {
  return (
    <div role="status" aria-busy="true" className={cx(styles.group, className)} data-cy={dataCy}>
      {label ? <VisuallyHidden>{label}</VisuallyHidden> : null}
      {children}
    </div>
  );
}

/** Placeholder with the shape of a RecipeCard. */
export function RecipeCardSkeleton() {
  return (
    <div className={styles.card} aria-hidden="true">
      <Skeleton shape="block" />
      <Skeleton width="sm" />
      <Skeleton shape="heading" width="lg" />
      <Skeleton width="full" />
      <Skeleton width="md" />
    </div>
  );
}
