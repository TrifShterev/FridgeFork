import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import type { SpinSectionQuotaDto } from '../../api/generated/model/spinSectionQuotaDto';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { HintButton } from '../../ui/HintButton/HintButton';
import { ChevronLeftIcon } from '../../ui/Icon/icons';
import { QuotaWait } from '../../ui/QuotaWait/QuotaWait';
import styles from './SpinControls.module.css';

export type SpinSection = 'menus' | 'recipes';

export interface SpinControlsProps {
  section: SpinSection;
  /** The round on screen (0 = the first set). Rewind shows from round 1. */
  round: number;
  /** The user's role may spin this section; when false the Spin button still shows and leads to the login gate or the Pro upsell. */
  allowed: boolean;
  /** The server has more dishes for the next round. */
  hasMore: boolean;
  /** The next or previous round is loading, or the spin is queued behind the account. */
  busy: boolean;
  onSpin: () => void;
  onRewind: () => void;
  /** The signed-in user's 24 h spin quota for this section (undefined for guests and while it loads). */
  quota?: SpinSectionQuotaDto | undefined;
  /** Called when the quota timer reaches 0, so the quota is fetched again. */
  onQuotaElapsed?: () => void;
  /** The next round was already reached in this scope (e.g. after Rewind): it is charged or cached, so the quota never blocks it. */
  nextReached?: boolean;
  /** Not enough products for this section yet: the button is off and the hint says how many are missing. */
  lockedHint?: string | undefined;
  /** The bell shows the "next spin in" wait line for this section, so it is not repeated here. */
  waitOnBell?: boolean;
}

/** Local clock time of the reset ("18:40"). The quota is a rolling window, so the copy says "resets 18:40", never "today". */
function useResetTime(resetsAt: string | null): string | null {
  const lang = useLanguage();
  if (resetsAt === null) return null;
  const date = new Date(resetsAt);
  if (Number.isNaN(date.getTime())) return null;
  return new Intl.DateTimeFormat(lang, { hour: '2-digit', minute: '2-digit' }).format(date);
}

/**
 * One row of the spin hero: "Spin 3 recipes" or "Spin 3 menus" with a hint (tooltip, or the "!" icon on touch), a small
 * "Rewind", and the "4 of 5 recipe spins left" count. The numbers come from the API.
 */
export function SpinControls({
  section,
  round,
  allowed,
  hasMore,
  busy,
  onSpin,
  onRewind,
  quota,
  onQuotaElapsed,
  nextReached = false,
  lockedHint,
  waitOnBell = false,
}: SpinControlsProps) {
  const { t } = useTranslation();
  const limited = quota !== undefined && quota.limit !== null;
  const resetsAt = limited && quota.remaining === 0 && !nextReached ? quota.resetsAt : null;
  const spent = resetsAt !== null;
  const exhausted = allowed && !hasMore;
  const locked = lockedHint !== undefined;
  const resetTime = useResetTime(limited && quota.used > 0 ? quota.resetsAt : null);

  return (
    <div className={styles.controls} data-cy={`results-spin-controls-${section}`}>
      <div className={styles.buttons}>
        <HintButton
          variant={section === 'recipes' ? 'primary' : 'ghost'}
          size="lg"
          wrapperClassName={styles.spinWrap}
          data-busy={busy ? 'true' : undefined}
          hint={locked ? lockedHint : exhausted ? t('results.spinExhausted') : t('results.spinHint')}
          hintDataCy="results-spin-hint"
          disabled={locked || (allowed && (exhausted || busy || spent))}
          onClick={onSpin}
          data-cy={`results-spin-${section}`}
        >
          {busy ? t('spin.spinning') : t(section === 'menus' ? 'spin.menus' : 'spin.recipes')}
        </HintButton>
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
      </div>
      {section === 'recipes' ? (
        <BlogLink
          article={BLOG_ARTICLE.whatToEatTonight}
          textKey={exhausted ? 'blogLinks.spinOut' : 'blogLinks.spinHow'}
          data-cy="results-spin-blog-link"
        />
      ) : null}
      {resetsAt !== null && !waitOnBell ? (
        <QuotaWait
          feature="spins"
          resetsAt={resetsAt}
          showUpgrade
          {...(onQuotaElapsed ? { onElapsed: onQuotaElapsed } : {})}
          data-cy={`results-${section}-quota`}
        />
      ) : null}
      {limited ? (
        <p className={styles.left} data-cy={`results-${section}-quota-left`}>
          {t(`spin.left.${section}`, { left: quota.remaining ?? 0, limit: quota.limit ?? 0 })}
          {resetTime !== null ? ` · ${t('spin.resets', { time: resetTime })}` : ''}
        </p>
      ) : null}
    </div>
  );
}

/** Inline note under a section when its next round could not be loaded. */
export function SpinFailed({ section, onRewind }: { section: SpinSection; onRewind: () => void }) {
  const { t } = useTranslation();
  return (
    <p className={styles.failed} role="alert" data-cy={`results-spin-failed-${section}`}>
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
    <p className={styles.failed} role="alert" data-cy={`results-spin-account-failed-${section}`}>
      {t('results.accountFailed')}{' '}
      <Button variant="link" size="sm" onClick={onRetry} data-cy={`results-spin-account-retry-${section}`}>
        {t('errors.retry')}
      </Button>
    </p>
  );
}
