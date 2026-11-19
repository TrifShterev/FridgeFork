import { useTranslation } from 'react-i18next';
import type { SpinSectionQuotaDto } from '../../api/generated/model/spinSectionQuotaDto';
import { Button } from '../../ui/Button/Button';
import { HintButton } from '../../ui/HintButton/HintButton';
import { ChevronLeftIcon, SpinIcon } from '../../ui/Icon/icons';
import { QuotaWait } from '../../ui/QuotaWait/QuotaWait';
import styles from './ResultsPage.module.css';

export type SpinSection = 'menus' | 'recipes';

export interface SpinControlsProps {
  section: SpinSection;
  /** The round on screen (0 = the first set). Rewind shows from round 1. */
  round: number;
  /** The user's role may spin this section; when false the Spin button still shows and leads to the login gate or the Pro upsell. */
  allowed: boolean;
  /** The server has more dishes for the next round. */
  hasMore: boolean;
  /** The next or previous round is loading. */
  busy: boolean;
  onSpin: () => void;
  onRewind: () => void;
  /** The signed-in user's 24 h spin quota for this section (undefined for guests and while it loads). */
  quota?: SpinSectionQuotaDto | undefined;
  /** Called when the quota timer reaches 0, so the quota is fetched again. */
  onQuotaElapsed?: () => void;
  /** The next round was already reached in this scope (e.g. after Rewind): it is charged or cached, so the quota never blocks it. */
  nextReached?: boolean;
}

/** "Spin the Fork!" (big CTA, labelled per section) and a small "Rewind" for one section, each with a hint (tooltip, or the "!" icon on touch). */
export function SpinControls({ section, round, allowed, hasMore, busy, onSpin, onRewind, quota, onQuotaElapsed, nextReached = false }: SpinControlsProps) {
  const { t } = useTranslation();
  const limited = quota !== undefined && quota.limit !== null;
  const resetsAt = limited && quota.remaining === 0 && !nextReached ? quota.resetsAt : null;
  const spent = resetsAt !== null;
  const exhausted = allowed && !hasMore;

  return (
    <div className={styles.spinControls} data-cy={`results-spin-controls-${section}`}>
      {round > 0 ? (
        <HintButton
          variant="outline"
          size="sm"
          iconStart={<ChevronLeftIcon />}
          hint={t('results.rewindHint')}
          wrapperClassName={styles.rewindWrap}
          hintDataCy="results-rewind-hint"
          disabled={busy}
          onClick={onRewind}
          data-cy={`results-rewind-${section}`}
        >
          {t('results.rewind')}
        </HintButton>
      ) : null}
      <HintButton
        variant="primary"
        size="xl"
        className={styles.spinButton}
        wrapperClassName={styles.spinWrap}
        iconStart={
          <span className={styles.spinIcon} aria-hidden="true">
            <SpinIcon size={24} />
          </span>
        }
        data-busy={busy ? "true" : undefined}
        hint={exhausted ? t('results.spinExhausted') : t('results.spinHint')}
        hintDataCy="results-spin-hint"
        disabled={allowed && (exhausted || busy || spent)}
        onClick={onSpin}
        data-cy={`results-spin-${section}`}
      >
        {t(section === 'menus' ? 'results.spinMenus' : 'results.spinRecipes')}
      </HintButton>
      {resetsAt !== null ? (
        <div className={styles.spinQuota}>
          <QuotaWait
            feature="spins"
            resetsAt={resetsAt}
            showUpgrade
            {...(onQuotaElapsed ? { onElapsed: onQuotaElapsed } : {})}
            data-cy={`results-${section}-quota`}
          />
        </div>
      ) : limited ? (
        <p className={`${styles.spinQuota} ${styles.spinLeft}`} data-cy={`results-${section}-quota-left`}>
          {t('quota.left', { left: quota.remaining ?? 0, limit: quota.limit ?? 0 })}
        </p>
      ) : null}
    </div>
  );
}

/** Inline note under a section when its next round could not be loaded. */
export function SpinFailed({ section, onRewind }: { section: SpinSection; onRewind: () => void }) {
  const { t } = useTranslation();
  return (
    <p className={styles.spinFailed} role="alert" data-cy={`results-spin-failed-${section}`}>
      {t('results.spinFailed')}{' '}
      <Button variant="link" size="sm" onClick={onRewind} data-cy={`results-spin-failed-rewind-${section}`}>
        {t('results.rewind')}
      </Button>
    </p>
  );
}

/** Shown when the account (GET /me) could not be loaded for a spin: the click is kept, a retry runs it. */
export function SpinAccountFailed({ section, onRetry }: { section: SpinSection; onRetry: () => void }) {
  const { t } = useTranslation();
  return (
    <p className={styles.spinFailed} role="alert" data-cy={`results-spin-account-failed-${section}`}>
      {t('results.accountFailed')}{' '}
      <Button variant="link" size="sm" onClick={onRetry} data-cy={`results-spin-account-retry-${section}`}>
        {t('errors.retry')}
      </Button>
    </p>
  );
}
