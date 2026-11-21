import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Card } from '../../ui/Card/Card';
import { cx } from '../../ui/cx';
import { ForkLoader } from './ForkLoader';
import { HandBell } from './HandBell';
import styles from './SpinHero.module.css';
import type { SpinShowSkipProps } from './useSpinShow';

export interface SpinHeroProps {
  /** A spin show is running: the bell gives way to the fork loader in the same spot. */
  active: boolean;
  /** 0 to 1, from `useSpinShow`. */
  progress: number;
  /** Skips the running show (the "Skip" button next to the loader). */
  onSkip: () => void;
  /** Click, Escape, Enter or Space anywhere in the hero skips a running show. */
  skipProps?: SpinShowSkipProps | undefined;
  /** The bell was rung (it has swung once). */
  onRing: () => void;
  /** The bell is off (a spin is on its way, or the account is still loading). */
  bellDisabled?: boolean;
  /** A visible reason the bell is off, e.g. "Next spin in 2 h 10 min". */
  bellReason?: ReactNode;
  /** The spin buttons and the filter chips. */
  children: ReactNode;
  className?: string;
  /** Root selector (default "spin-hero"). */
  'data-cy'?: string;
}

/**
 * The blush "service is open" hero: eyebrow, heading, the spin controls and filters (children), and the hand bell on
 * the right. While a show runs the bell is replaced by the fork loader. Shared by Suggestions and Kitchen Home.
 */
export function SpinHero({
  active,
  progress,
  onSkip,
  skipProps,
  onRing,
  bellDisabled = false,
  bellReason,
  children,
  className,
  'data-cy': dataCy = 'spin-hero',
}: SpinHeroProps) {
  const { t } = useTranslation();
  return (
    <Card
      tone="blush"
      as="section"
      className={cx(styles.hero, className)}
      aria-labelledby="spin-hero-title"
      aria-busy={active}
      data-cy={dataCy}
      {...(active ? skipProps : {})}
    >
      <div className={styles.copy}>
        <p className={styles.eyebrow}>{t('spin.hero.eyebrow')}</p>
        <h2 id="spin-hero-title" className={styles.title}>
          {t('spin.hero.heading')}
        </h2>
        <div className={styles.controls}>{children}</div>
      </div>
      <div className={styles.stage}>
        {active ? (
          <ForkLoader progress={progress} onSkip={onSkip} />
        ) : (
          <HandBell onRing={onRing} disabled={bellDisabled} reason={bellReason} />
        )}
      </div>
    </Card>
  );
}
