import { useTranslation } from 'react-i18next';
import { Button } from '../Button/Button';
import { cx } from '../cx';
import { CheckIcon } from '../Icon/icons';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './SnapLoader.module.css';

export interface SnapLoaderProps {
  /**
   * While a scan is running the loops go on. Set it to false for a still, decorative use: the loops then stop after 3
   * cycles. Under reduced motion nothing moves either way.
   */
  active?: boolean;
  /** Shows the Cancel button. */
  onCancel?: () => void;
  className?: string;
  /** Root selector (default "snap-loader", on the status region). Cancel gets `<data-cy>-cancel`. */
  'data-cy'?: string;
}

/**
 * The SnapMyFridge scanning visual: a polaroid that flashes, generic stickers that pop out (no product names, they are
 * unknown until the results arrive), rotating lines and an indeterminate bar. The status text is announced once.
 */
export function SnapLoader({ active = true, onCancel, className, 'data-cy': dataCy = 'snap-loader' }: SnapLoaderProps) {
  const { t } = useTranslation();
  return (
    <div role="status" aria-live="polite" className={cx(styles.panel, active ? styles.loop : styles.threeTimes, className)} data-cy={dataCy}>
      <VisuallyHidden>{t('snapLoader.title')}</VisuallyHidden>
      <div className={styles.stage} aria-hidden="true">
        <div className={styles.polaroid}>
          <div className={styles.shelf}>
            <span className={styles.flash} />
          </div>
          <span className={styles.caption}>{t('snapLoader.caption')}</span>
        </div>
        <span className={cx(styles.sticker, styles.stickerA)}>
          <CheckIcon size={14} />
        </span>
        <span className={cx(styles.sticker, styles.stickerB)}>
          <CheckIcon size={14} />
        </span>
        <span className={cx(styles.sticker, styles.stickerC)}>
          <CheckIcon size={14} />
        </span>
      </div>
      <div className={styles.lines} aria-hidden="true">
        <span className={styles.lineA}>{t('snapLoader.line1')}</span>
        <span className={styles.lineB}>{t('snapLoader.line2')}</span>
        <span className={styles.lineC}>{t('snapLoader.line3')}</span>
      </div>
      <span className={styles.bar} aria-hidden="true" />
      {onCancel ? (
        <Button variant="ghost" size="md" onClick={onCancel} data-cy={`${dataCy}-cancel`}>
          {t('snapLoader.cancel')}
        </Button>
      ) : null}
    </div>
  );
}
