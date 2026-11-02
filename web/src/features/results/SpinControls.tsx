import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { HintButton } from '../../ui/HintButton/HintButton';
import { ChevronLeftIcon, SpinIcon } from '../../ui/Icon/icons';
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
}

/** "Spin the fork!" and "Rewind" for one section, each with a hint (tooltip, or the "!" icon on touch). */
export function SpinControls({ section, round, allowed, hasMore, busy, onSpin, onRewind }: SpinControlsProps) {
  const { t } = useTranslation();
  const exhausted = allowed && !hasMore;

  return (
    <div className={styles.spinControls} data-cy={`results-spin-controls-${section}`}>
      {round > 0 ? (
        <HintButton
          variant="outline"
          size="sm"
          iconStart={<ChevronLeftIcon />}
          hint={t('results.rewindHint')}
          hintDataCy="results-rewind-hint"
          disabled={busy}
          onClick={onRewind}
          data-cy={`results-rewind-${section}`}
        >
          {t('results.rewind')}
        </HintButton>
      ) : null}
      <HintButton
        variant="dark"
        size="sm"
        iconStart={<SpinIcon />}
        hint={exhausted ? t('results.spinExhausted') : t('results.spinHint')}
        hintDataCy="results-spin-hint"
        disabled={allowed && (exhausted || busy)}
        onClick={onSpin}
        data-cy={`results-spin-${section}`}
      >
        {t('results.spin')}
      </HintButton>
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
