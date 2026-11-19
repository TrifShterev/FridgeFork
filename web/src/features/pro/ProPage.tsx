import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { useIsSignedIn } from '../../api/authToken';
import { RoleLevel } from '../../api/generated/model/roleLevel';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { usePlanLimitsOrUndefined, type PlanLimits, type TierLimits } from '../../lib/planLimits';
import { usePlanPrices, useSnapFridgeAvailable, type AllPlanPrices } from '../../lib/usePlanPrices';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { cx } from '../../ui/cx';
import { formatDate } from '../../ui/format';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useCurrentUser } from '../auth/session';
import { ProGateBanner } from './ProGateBanner';
import styles from './Pro.module.css';

type Plan = 'free' | 'pro' | 'premium';

const PLANS: readonly Plan[] = ['free', 'pro', 'premium'];

/** The comparison rows: the same list for every plan, so a missing feature reads "Not included" instead of vanishing. */
const ROWS = [
  'spins',
  'savedRecipes',
  'savedMenus',
  'extraFridges',
  'customMenus',
  'cookbooks',
  'planner',
  'snap',
  'print',
  'web',
] as const;
type RowKey = (typeof ROWS)[number];

/** Selectors that older tests know: Free `pro-free`, Pro `pro-benefits`, Premium `pro-premium`. */
const SECTION_CY: Record<Plan, string> = { free: 'pro-free', pro: 'pro-benefits', premium: 'pro-premium' };

function toPlan(value: string | null): Plan | null {
  return value === 'pro' || value === 'premium' ? value : null;
}

/** A plan number as text: null = no cap, 0 = not part of the plan. */
function countText(t: TFunction, n: number | null, kind: 'count' | 'perDay' | 'days'): string {
  if (n === null) return t('pro.compare.unlimited');
  if (n === 0) return t('pro.compare.notIncluded');
  if (kind === 'perDay') return t('pro.compare.perDay', { count: n });
  if (kind === 'days') return t('pro.compare.days', { count: n });
  return String(n);
}

function rowValue(t: TFunction, row: RowKey, plan: Plan, tier: TierLimits, snapAvailable: boolean): string {
  switch (row) {
    case 'spins':
      return countText(t, tier.spins, 'perDay');
    case 'savedRecipes':
      return countText(t, tier.savedRecipes, 'count');
    case 'savedMenus':
      return countText(t, tier.savedMenus, 'count');
    case 'extraFridges':
      return countText(t, tier.extraFridges, 'count');
    case 'customMenus':
      return countText(t, tier.customMenus, 'count');
    case 'cookbooks':
      return countText(t, tier.cookbooks, 'count');
    case 'planner':
      return countText(t, tier.plannerDaysAhead, 'days');
    case 'snap':
      if (tier.snapPhotos !== 0 && !snapAvailable) return t('pro.compare.soon');
      return countText(t, tier.snapPhotos, 'perDay');
    case 'print':
      return t(`pro.compare.print.${plan}`);
    case 'web':
      return plan === 'free' ? t('pro.compare.notIncluded') : t('pro.compare.soon');
  }
}

interface PlanCardProps {
  plan: Plan;
  tier: TierLimits;
  prices: AllPlanPrices | undefined;
  snapAvailable: boolean;
  current: boolean;
  highlighted: boolean;
  /** The signed-in user can ask for this plan (it is above their own and they are not staff). */
  requestable: boolean;
}

function PlanCard({ plan, tier, prices, snapAvailable, current, highlighted, requestable }: PlanCardProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const planPrices = plan === 'pro' ? prices : plan === 'premium' ? prices?.premium : undefined;
  const titleId = `pro-plan-title-${plan}`;
  const name = t(`pro.compare.planName.${plan}`);

  return (
    <li className={styles.planItem} data-cy={`pro-plan-${plan}`}>
      <section
        className={cx(styles.plan, current && styles.planCurrent, highlighted && styles.planHighlighted)}
        aria-labelledby={titleId}
        data-current={current ? 'true' : undefined}
        data-highlighted={highlighted ? 'true' : undefined}
        data-cy={SECTION_CY[plan]}
      >
        <div className={styles.planHead}>
          <h2 id={titleId} className={styles.h2} data-cy={`pro-plan-name-${plan}`}>
            {name}
          </h2>
          {current ? (
            <span className={styles.badge} data-cy="pro-current">
              {t('pro.compare.yourPlan')}
            </span>
          ) : highlighted ? (
            <span className={styles.badgeAccent} data-cy="pro-suggested">
              {t('pro.compare.suggested')}
            </span>
          ) : null}
        </div>
        <p className={styles.tagline}>{t(`pro.compare.tagline.${plan}`)}</p>

        {plan === 'free' ? (
          <div className={styles.priceBlock} data-cy="pro-free-price">
            <p className={styles.priceMain}>{t('pro.compare.freePrice')}</p>
            <p className={styles.priceSub}>{t('pro.compare.freeNote')}</p>
          </div>
        ) : planPrices ? (
          <div className={styles.priceBlock} data-cy={plan === 'pro' ? 'pro-prices' : 'pro-premium-prices'}>
            <p className={styles.priceMain} data-cy={plan === 'pro' ? 'pro-price-monthly' : 'pro-premium-price-monthly'}>
              {t('pro.priceMonthly', { price: planPrices.monthly })}
            </p>
            <p className={styles.priceSub} data-cy={plan === 'pro' ? 'pro-price-yearly' : 'pro-premium-price-yearly'}>
              {t('pro.priceYearlyTotal', {
                price: planPrices.yearlyPerMonth,
                total: planPrices.yearly,
                percent: planPrices.savePercent,
              })}
            </p>
            <p className={styles.vat} data-cy={`pro-${plan}-vat`}>
              {t('pro.compare.exclVat')}
            </p>
          </div>
        ) : (
          <SkeletonGroup label={t('common.loading')} data-cy={`pro-${plan}-price-loading`}>
            <Skeleton shape="text" width="md" />
            <Skeleton shape="text" width="lg" />
          </SkeletonGroup>
        )}

        <dl className={styles.rows}>
          {ROWS.map((row) => (
            <div key={row} className={styles.row} data-cy={`pro-${plan}-row-${row}`}>
              <dt className={styles.rowLabel}>{t(`pro.compare.rows.${row}`)}</dt>
              <dd className={styles.rowValue}>{rowValue(t, row, plan, tier, snapAvailable)}</dd>
            </div>
          ))}
        </dl>

        {requestable ? (
          <ButtonLink
            to={`${paths.account(lang)}?tab=plan&plan=${plan}`}
            variant={plan === 'premium' ? 'dark' : 'primary'}
            size="lg"
            block
            data-cy={`pro-request-${plan}`}
          >
            {t('pro.requestPlan', { plan: name })}
          </ButtonLink>
        ) : null}
      </section>
    </li>
  );
}

function limitsOf(limits: PlanLimits, plan: Plan): TierLimits {
  return limits[plan];
}

/** What each plan includes, side by side. Payments are not live yet: an admin upgrades accounts by hand. */
export function ProPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const user = useCurrentUser();
  const [searchParams] = useSearchParams();
  const prices = usePlanPrices();
  // The numbers come from GET /plans; until they arrive the three plan cards are skeletons, never "0 spins".
  const limits = usePlanLimitsOrUndefined();
  const snapAvailable = useSnapFridgeAvailable();
  // Display only: which message to show. What a plan allows always comes from capabilities.
  const isPremium = user?.roleLevel === RoleLevel.premium;
  const isStaff = user?.roleLevel === RoleLevel.admin || user?.roleLevel === RoleLevel.superAdmin;
  const isPro = user?.roleLevel === RoleLevel.pro || isPremium || isStaff;
  const currentPlan: Plan | null = user === null || isStaff ? null : isPremium ? 'premium' : isPro ? 'pro' : 'free';
  const wanted = toPlan(searchParams.get('plan'));
  // A plan the user already has (or is above) is not "suggested".
  const highlighted: Plan | null = wanted !== null && wanted !== currentPlan && !(wanted === 'pro' && currentPlan === 'premium') ? wanted : null;

  return (
    <article className={styles.page} aria-labelledby="pro-title" data-cy="pro-page">
      <header className={styles.hero}>
        <p className={styles.eyebrow}>{t('pro.eyebrow')}</p>
        <h1 id="pro-title" className={styles.title} data-cy="pro-title">
          {t('pro.title')}
        </h1>
        <p className={styles.lead}>{t('pro.lead')}</p>
      </header>

      {/* After the page title, so the heading order is h1 then h2. */}
      {signedIn ? null : <ProGateBanner />}

      {limits ? (
        <ul className={styles.plans} data-cy="pro-plans">
          {PLANS.map((plan) => (
            <PlanCard
              key={plan}
              plan={plan}
              tier={limitsOf(limits, plan)}
              prices={prices}
              snapAvailable={snapAvailable}
              current={currentPlan === plan}
              highlighted={highlighted === plan}
              requestable={
                signedIn &&
                !isStaff &&
                plan !== 'free' &&
                currentPlan !== plan &&
                !(plan === 'pro' && currentPlan === 'premium')
              }
            />
          ))}
        </ul>
      ) : (
        <SkeletonGroup label={t('common.loading')} className={styles.plans} data-cy="pro-plans-loading">
          <Skeleton shape="block" width="full" />
          <Skeleton shape="block" width="full" />
          <Skeleton shape="block" width="full" />
        </SkeletonGroup>
      )}
      <p className={styles.vatNote} data-cy="pro-vat-note">
        {t('plans.vatNote')}
      </p>
      {snapAvailable ? null : (
        <p className={styles.vatNote} data-cy="pro-premium-soon">
          {t('pro.snapSoon')}
        </p>
      )}

      <section className={styles.status} aria-labelledby="pro-status-title" data-cy="pro-status">
        {isPro ? (
          <>
            <h2 id="pro-status-title" className={styles.h2} data-cy="pro-status-title">
              {isPremium ? t('pro.youArePremium') : t('pro.youArePro')}
            </h2>
            <p className={styles.statusBody}>
              {isStaff
                ? t('pro.staff')
                : user.proExpiresAt
                  ? t('pro.until', { date: formatDate(lang, user.proExpiresAt) })
                  : t('pro.noEnd')}
            </p>
            <ButtonLink to={paths.search(lang)} variant="primary" size="lg" data-cy="pro-search">
              {t('pro.trySearch')}
            </ButtonLink>
          </>
        ) : (
          <>
            <h2 id="pro-status-title" className={styles.h2} data-cy="pro-status-title">
              {t('pro.soonTitle')}
            </h2>
            <p className={styles.statusBody} data-cy="pro-coming-soon">
              {t('pro.comingSoon')}
            </p>
            {signedIn ? null : (
              <div className={styles.actions}>
                <ButtonLink to={paths.signup(lang)} variant="primary" size="lg" data-cy="pro-signup">
                  {t('gate.createAccount')}
                </ButtonLink>
                <ButtonLink to={paths.login(lang)} variant="outline" size="lg" data-cy="pro-login">
                  {t('nav.login')}
                </ButtonLink>
              </div>
            )}
          </>
        )}
      </section>
    </article>
  );
}
