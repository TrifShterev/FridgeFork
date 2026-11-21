import { useTranslation } from 'react-i18next';
import { cx } from '../../ui/cx';
import { ForkIcon } from '../../ui/Icon/icons';
import { useReducedMotion } from '../../ui/useReducedMotion';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import styles from './ForkLoader.module.css';

const LINES = ['opening', 'eggs', 'cheese', 'kale'] as const;

export interface ForkLoaderProps {
  /** 0 to 1, from `useSpinShow`. Picks the kitchen line and fills the bar. */
  progress: number;
  /** Shows the "Skip" button next to the loader. */
  onSkip?: () => void;
  className?: string;
  /** Root selector (default "spin-loader", on the status region). The skip button gets "spin-skip". */
  'data-cy'?: string;
}

/**
 * "Spin the Fork" loading state: a fork spins three times on a plate and settles, while kitchen lines roll by.
 * The live region announces only the first line; the rolling lines and the bar are decorative.
 * Under reduced motion it is a still plate with the text "Finding recipes…".
 */
export function ForkLoader({ progress, onSkip, className, 'data-cy': dataCy = 'spin-loader' }: ForkLoaderProps) {
  const { t } = useTranslation();
  const reducedMotion = useReducedMotion();
  const lineIndex = Math.min(LINES.length - 1, Math.floor(Math.max(0, progress) * LINES.length));
  const line = LINES[lineIndex] ?? 'opening';

  return (
    <div className={cx(styles.root, className)}>
      <div role="status" aria-live="polite" className={styles.status} data-cy={dataCy}>
        <VisuallyHidden>{reducedMotion ? t('spin.finding') : t('spin.loader.opening')}</VisuallyHidden>
        <div className={cx(styles.plate, reducedMotion && styles.still)} aria-hidden="true">
          <ForkIcon size={44} className={styles.fork} />
        </div>
        <p className={styles.line} aria-hidden="true" data-cy={`${dataCy}-line`}>
          {reducedMotion ? t('spin.finding') : t(`spin.loader.${line}`)}
        </p>
        <progress className={styles.bar} max={1} value={reducedMotion ? undefined : progress} aria-hidden="true" />
      </div>
      {onSkip ? (
        <button type="button" className={styles.skip} onClick={onSkip} aria-label={t('spin.skipLabel')} data-cy="spin-skip">
          {t('spin.skip')}
        </button>
      ) : null}
    </div>
  );
}
