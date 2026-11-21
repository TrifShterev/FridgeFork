import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useGetSpinQuota } from '../../api/generated/endpoints/me/me';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import { RoleLevel } from '../../api/generated/model/roleLevel';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ProgressBar } from '../../ui/ProgressBar/ProgressBar';
import { useFridges } from '../fridge/useFridges';
import { useDashboard } from '../dashboard/useDashboard';
import styles from './AccountSummary.module.css';

/** "November 2026" in the UI language; empty text for a missing or unparsable date. */
function monthYear(locale: string, iso: string | null): string {
  if (iso === null) return '';
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '' : new Intl.DateTimeFormat(locale, { month: 'long', year: 'numeric' }).format(date);
}

function planKey(level: CurrentUserDto['roleLevel']): 'free' | 'pro' | 'premium' | 'team' {
  switch (level) {
    case RoleLevel.pro:
      return 'pro';
    case RoleLevel.premium:
      return 'premium';
    case RoleLevel.admin:
    case RoleLevel.superAdmin:
      return 'team';
    default:
      return 'free';
  }
}

interface MeterProps {
  /** Spoken and printed text, e.g. "3 of 5 recipe spins left". */
  label: string;
  value: number;
  max: number;
  'data-cy': string;
}

function Meter({ label, value, max, 'data-cy': dataCy }: MeterProps) {
  // The label already says the numbers, so the bar prints no second value.
  return <ProgressBar value={value} max={max} label={label} valueText="" tone="accent" data-cy={dataCy} />;
}

/**
 * The two summary cards beside the account section: the plan with its usage, and the security state. Limits come from
 * the capabilities and the spin quota; a limit of 0 (not part of the plan) is never shown.
 */
export function AccountSummary({ user }: { user: CurrentUserDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const caps = user.capabilities;
  const plan = planKey(user.roleLevel);
  const quota = useGetSpinQuota({ query: { staleTime: 30_000 } }).data?.recipes;
  const fridges = useFridges().data;
  const saved = useDashboard(caps.canSaveRecipes).data;
  const since = monthYear(lang, user.createdAt);

  const spinMeter =
    caps.canSpinRecipes && quota !== undefined && quota.limit !== null && quota.limit > 0 && quota.remaining !== null
      ? { remaining: quota.remaining, limit: quota.limit }
      : null;
  const savedMeter =
    caps.canSaveRecipes && saved !== undefined && caps.savedRecipeLimit !== null && caps.savedRecipeLimit > 0
      ? { count: saved.recipes.length, limit: caps.savedRecipeLimit }
      : null;
  const fridgeMeter =
    caps.canSaveFridges && fridges !== undefined && fridges.extraFridgeLimit !== null && fridges.extraFridgeLimit > 0
      ? { count: fridges.extraFridgeCount, limit: fridges.extraFridgeLimit }
      : null;

  return (
    <aside className={styles.summary} aria-label={t('account.overview.label')} data-cy="account-summary">
      <section className={styles.card} aria-labelledby="account-plan-card" data-cy="account-plan-card">
        <h2 id="account-plan-card" className={styles.h2}>
          {t('account.overview.planTitle')}
        </h2>
        <p className={styles.planName} data-cy="account-plan-name">
          <span className={styles.pill}>{t(`account.overview.plan.${plan}`)}</span>
        </p>
        <div className={styles.meters} data-cy="account-meters">
          {spinMeter ? (
            <Meter
              label={t('account.overview.spinsLeft', { remaining: spinMeter.remaining, limit: spinMeter.limit })}
              value={spinMeter.remaining}
              max={spinMeter.limit}
              data-cy="account-meter-spins"
            />
          ) : null}
          {savedMeter ? (
            <Meter
              label={t('account.overview.savedUsed', { count: savedMeter.count, limit: savedMeter.limit })}
              value={savedMeter.count}
              max={savedMeter.limit}
              data-cy="account-meter-saved"
            />
          ) : null}
          {fridgeMeter ? (
            <Meter
              label={t('account.overview.fridgesUsed', { count: fridgeMeter.count, limit: fridgeMeter.limit })}
              value={fridgeMeter.count}
              max={fridgeMeter.limit}
              data-cy="account-meter-fridges"
            />
          ) : null}
        </div>
        {since ? (
          <p className={styles.muted} data-cy="account-member-since">
            {t('account.overview.memberSince', { date: since })}
          </p>
        ) : null}
        {plan === 'team' ? null : (
          <Link to={paths.pro(lang)} className={styles.link} data-cy="account-compare-plans">
            {t('account.overview.compare')}
          </Link>
        )}
      </section>

      <section className={styles.card} aria-labelledby="account-security-card" data-cy="account-security-card">
        <h2 id="account-security-card" className={styles.h2}>
          {t('account.overview.securityTitle')}
        </h2>
        <p className={styles.state} data-cy="account-security-two-factor">
          {user.twoFactorEnabled ? t('account.overview.twoFactorOn') : t('account.overview.twoFactorOff')}
        </p>
        <Link to={`${paths.account(lang)}?tab=security`} className={styles.link} data-cy="account-security-link">
          {t('account.overview.manageSecurity')}
        </Link>
      </section>
    </aside>
  );
}
