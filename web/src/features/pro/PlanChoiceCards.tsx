import { useTranslation } from 'react-i18next';
import { tierParams, usePlanLimitsOrUndefined } from '../../lib/planLimits';
import { usePlanPrices, usePlansQuery } from '../../lib/usePlanPrices';
import { RadioCard } from '../../ui/RadioCard/RadioCard';
import { Skeleton } from '../../ui/Skeleton/Skeleton';
import styles from './PlanChoiceCards.module.css';

export interface PlanChoiceCardsProps {
  /** Selector prefix: the cards are `${cyPrefix}-free`, `-pro-monthly`, `-pro-yearly`, `-premium-monthly`, `-premium-yearly`. */
  cyPrefix: string;
  /** The Free card (sign-up only: an account can always stay Free). */
  includeFree?: boolean;
  /** The two Pro cards (hidden for an account that is already Pro). */
  includePro?: boolean;
  /** Guests only: the country chosen in the sign-up wizard; the server then answers with that country's price region. */
  country?: string;
  /** Hide the free-trial notes (a signed-in account that already used its trial). */
  hideTrial?: boolean;
}

/**
 * The plan cards of the sign-up step and of the account's Plan tab, in one place so both look and read the same.
 * Render inside a `RadioCardGroup`. Prices are gross (VAT included; the page adds the note) and stay visible as skeletons
 * while GET /plans loads; the limits text waits for the same call rather than showing a wrong number.
 */
export function PlanChoiceCards({ cyPrefix, includeFree = false, includePro = true, country, hideTrial = false }: PlanChoiceCardsProps) {
  const { t } = useTranslation();
  const prices = usePlanPrices(country);
  const limits = usePlanLimitsOrUndefined(country);
  const trialDays = prices?.trialDays ?? 0;
  // The trailing space keeps the trial sentence apart from the description span that follows it (both are inline).
  const trial =
    trialDays > 0 && !hideTrial ? (
      <>
        <span data-cy={`${cyPrefix}-trial`}>{t('plans.trialNote', { count: trialDays })}</span>{' '}
      </>
    ) : null;
  // Same query (and cache entry) as usePlanPrices: the skeleton shows only while it loads, never after it failed.
  const plansQuery = usePlansQuery(country);
  // Shop the Fork is Pro and above, and shown only while GET /plans says the caller's switch is on.
  const shopLine = (card: string) =>
    plansQuery.data?.shopTheForkEnabled === true ? (
      <span className={styles.shopLine} data-cy={`${cyPrefix}-${card}-shop`}>
        {t('plans.shopLine')}
      </span>
    ) : null;
  const pending = plansQuery.isPending ? (
    <span className={styles.priceSkeleton} aria-hidden="true">
      <Skeleton shape="text" width="sm" />
    </span>
  ) : undefined;

  return (
    <>
      {includeFree ? (
        <RadioCard
          value="free"
          title={t('plans.free.title')}
          price={t('plans.free.price')}
          description={limits ? t('plans.free.description', tierParams(limits.free)) : undefined}
          data-cy={`${cyPrefix}-free`}
        />
      ) : null}
      {includePro ? (
        <>
          <RadioCard
            value="proMonthly"
            title={t('plans.proMonthly.title')}
            price={prices ? t('plans.proMonthly.price', { price: prices.monthly }) : pending}
            description={
              <>
                <strong className={styles.tagline}>{t('plans.proMonthly.tagline')}</strong>
                {trial}
                {shopLine('pro-monthly')}
                {limits ? <span>{t('plans.proMonthly.description', tierParams(limits.pro))}</span> : null}
              </>
            }
            data-cy={`${cyPrefix}-pro-monthly`}
          />
          <RadioCard
            value="proYearly"
            title={t('plans.proYearly.title')}
            price={prices ? t('plans.proYearly.price', { price: prices.yearlyPerMonth }) : pending}
            badge={prices ? t('plans.bestValue') : undefined}
            description={
              <>
                {prices ? (
                  <strong className={styles.tagline}>
                    {t('plans.yearlyTotal', { total: prices.yearly, percent: prices.savePercent })}
                  </strong>
                ) : null}
                {trial}
                {shopLine('pro-yearly')}
                <span>{t('plans.proYearly.description')}</span>
              </>
            }
            data-cy={`${cyPrefix}-pro-yearly`}
          />
        </>
      ) : null}
      <RadioCard
        value="premiumMonthly"
        title={t('plans.premiumMonthly.title')}
        price={prices ? (prices.premium ? t('plans.premiumMonthly.price', { price: prices.premium.monthly }) : undefined) : pending}
        description={
          <>
            <strong className={styles.tagline}>{t('plans.premiumMonthly.tagline')}</strong>
            {trial}
            {shopLine('premium-monthly')}
            {limits ? <span>{t('plans.premiumMonthly.description', tierParams(limits.premium))}</span> : null}
          </>
        }
        data-cy={`${cyPrefix}-premium-monthly`}
      />
      <RadioCard
        value="premiumYearly"
        title={t('plans.premiumYearly.title')}
        price={prices ? (prices.premium ? t('plans.premiumYearly.price', { price: prices.premium.yearlyPerMonth }) : undefined) : pending}
        badge={prices?.premium ? t('plans.bestValue') : undefined}
        description={
          <>
            {prices?.premium ? (
              <strong className={styles.tagline}>
                {t('plans.yearlyTotal', { total: prices.premium.yearly, percent: prices.premium.savePercent })}
              </strong>
            ) : null}
            {trial}
            {shopLine('premium-yearly')}
            <span>{t('plans.premiumYearly.description')}</span>
          </>
        }
        data-cy={`${cyPrefix}-premium-yearly`}
      />
    </>
  );
}
