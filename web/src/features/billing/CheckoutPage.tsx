import { useEffect, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { useGetMyProfile } from '../../api/generated/endpoints/me/me';
import { useIsSignedIn } from '../../api/authToken';
import { useGetCheckoutQuote, useStartCheckout } from '../../api/generated/endpoints/billing/billing';
import type { CheckoutQuoteResponse } from '../../api/generated/model/checkoutQuoteResponse';
import { PaymentMethodGroup } from '../../api/generated/model/paymentMethodGroup';
import { isApiError } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { useTrialUsed } from '../../lib/useTrialUsed';
import { formatMoney, usePlanVat } from '../../lib/usePlanPrices';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { formatDate, safeCheckoutRedirect } from '../../ui/format';
import { RadioCard, RadioCardGroup } from '../../ui/RadioCard/RadioCard';
import { Select } from '../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { countryOptions } from '../auth/signup/countries';
import { PlanChoiceCards } from '../pro/PlanChoiceCards';
import { describeBillingError } from './billingErrors';
import { isYearly, toPaidPlan, type PaidPlan } from './billingPlans';
import styles from './Billing.module.css';

function isCountryUnsupported(failure: unknown): boolean {
  return isApiError(failure) && failure.problem.code === 'billing-country-unsupported';
}

/** The country to start with: from the UI language, or the browser's region for English; Finland otherwise. */
function defaultCountry(lang: string): string {
  if (lang === 'bg') return 'BG';
  if (lang === 'fi') return 'FI';
  const region = typeof navigator === 'undefined' ? '' : (navigator.language.split('-')[1] ?? '').toUpperCase();
  return /^[A-Z]{2}$/.test(region) ? region : 'FI';
}

/** Finland first (the home market), then the other countries by name. */
function orderedCountries(lang: string, placeholder: string) {
  const options = countryOptions(lang, placeholder).filter((option) => option.value !== '');
  return [...options.filter((option) => option.value === 'FI'), ...options.filter((option) => option.value !== 'FI')];
}

/**
 * Checkout: plan, billing country (a VAT preview only: the provider collects the real address), payment-method group, the
 * quote (the account's region price incl. VAT, the free trial) and Pay, which sends the browser to the hosted payment page.
 * Every number and the information text come from the server; there is no "start now" box any more.
 */
export function CheckoutPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const [searchParams] = useSearchParams();
  const { loaded: plansLoaded, checkoutEnabled } = usePlanVat();
  const [plan, setPlan] = useState<PaidPlan>(toPaidPlan(searchParams.get('plan')) ?? 'proYearly');
  // The billing country starts as the account's own (profile); a hand-picked one wins, also if the profile arrives later.
  const profile = useGetMyProfile({ query: { enabled: signedIn, staleTime: 5 * 60_000 } });
  const [pickedCountry, setCountry] = useState<string | null>(null);
  const profileCode = profile.data?.countryCode?.trim().toUpperCase() ?? '';
  const profileCountry = profileCode === '' ? null : profileCode;
  const country = pickedCountry ?? profileCountry ?? defaultCountry(lang);
  const profileSettled = !signedIn || !profile.isPending;
  const trialUsed = useTrialUsed();
  const [group, setGroup] = useState<PaymentMethodGroup>(PaymentMethodGroup.autoRenew);
  // The newest answer and the request it belongs to: an answer for an older choice is ignored (never shown).
  const [answer, setAnswer] = useState<{ key: string; quote: CheckoutQuoteResponse | null; error: string | null; unsupported?: boolean } | null>(null);
  const [payError, setPayError] = useState<string | null>(null);
  // The country the checkout call rejected as unbillable; a different country clears it.
  const [payCountryRejected, setPayCountryRejected] = useState<string | null>(null);
  const quoteMutation = useGetCheckoutQuote();
  const checkout = useStartCheckout();
  const { mutate: fetchQuote } = quoteMutation;
  const [reload, setReload] = useState(0);

  const yearly = isYearly(plan);
  // Prepaid is for yearly plans only: a monthly plan always renews automatically.
  const activeGroup = yearly ? group : PaymentMethodGroup.autoRenew;
  const requestKey = `${plan}|${activeGroup}|${country}|${String(reload)}`;
  const current = answer?.key === requestKey ? answer : null;
  const quote = current?.quote ?? null;
  const quoteError = current?.error ?? null;
  const countryUnsupported = (current?.unsupported ?? false) || payCountryRejected === country;
  const countries = useMemo(() => orderedCountries(lang, t('billing.checkout.countryPlaceholder')), [lang, t]);

  useEffect(() => {
    if (!signedIn || !checkoutEnabled || !profileSettled) return;
    const key = requestKey;
    fetchQuote(
      { data: { plan, methodGroup: activeGroup, country } },
      {
        onSuccess: (response) => {
          setAnswer({ key, quote: response, error: null });
        },
        onError: (failure) => {
          setAnswer({ key, quote: null, error: describeBillingError(t, failure), unsupported: isCountryUnsupported(failure) });
        },
      },
    );
  }, [signedIn, checkoutEnabled, profileSettled, plan, activeGroup, country, reload, requestKey, fetchQuote, t]);

  if (!signedIn) {
    const next = encodeURIComponent(paths.checkout(lang, plan));
    return (
      <article className={styles.page} aria-labelledby="billing-checkout-title" data-cy="billing-checkout">
        <h1 id="billing-checkout-title" className={styles.title} data-cy="billing-checkout-title">
          {t('billing.checkout.title')}
        </h1>
        <section className={styles.card} data-cy="billing-checkout-guest">
          <p className={styles.lead}>{t('billing.checkout.guestLead')}</p>
          <div className={styles.actions}>
            <ButtonLink to={`${paths.signup(lang)}?next=${next}`} variant="primary" size="lg" data-cy="billing-checkout-signup">
              {t('gate.createAccount')}
            </ButtonLink>
            <ButtonLink to={`${paths.login(lang)}?next=${next}`} variant="outline" size="lg" data-cy="billing-checkout-login">
              {t('nav.login')}
            </ButtonLink>
          </div>
        </section>
      </article>
    );
  }

  const pay = () => {
    if (!quote) return;
    setPayError(null);
    checkout.mutate(
      { data: { plan, methodGroup: activeGroup, country, wordingVersion: quote.wordingVersion } },
      {
        onSuccess: (response) => {
          const url = safeCheckoutRedirect(response.redirectUrl);
          if (url === null) setPayError(t('billing.errors.payment-provider-error'));
          else window.location.assign(url);
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.problem.code === 'consent-wording-outdated') {
            // The information text changed: fetch the new quote and show its text again.
            setReload((value) => value + 1);
          }
          if (isCountryUnsupported(failure)) {
            setPayCountryRejected(country);
            return;
          }
          setPayError(describeBillingError(t, failure));
        },
      },
    );
  };

  return (
    <article className={styles.page} aria-labelledby="billing-checkout-title" data-cy="billing-checkout">
      <h1 id="billing-checkout-title" className={styles.title} data-cy="billing-checkout-title">
        {t('billing.checkout.title')}
      </h1>
      <p className={styles.lead}>{t('billing.checkout.lead')}</p>

      {searchParams.get('canceled') === '1' ? (
        <p className={styles.notice} role="status" data-cy="billing-checkout-canceled">
          {t('billing.checkout.canceled')}
        </p>
      ) : null}

      {plansLoaded && !checkoutEnabled ? (
        <section className={styles.card} data-cy="billing-checkout-disabled">
          <p className={styles.lead}>{t('billing.checkout.disabled')}</p>
          <div className={styles.actions}>
            <ButtonLink to={`${paths.account(lang)}?tab=plan`} variant="outline" size="md" data-cy="billing-checkout-disabled-account">
              {t('billing.checkout.toAccount')}
            </ButtonLink>
          </div>
        </section>
      ) : (
        <>
          <section className={styles.card} aria-labelledby="billing-checkout-plan-title" data-cy="billing-checkout-plan">
            <h2 id="billing-checkout-plan-title" className={styles.h2}>
              {t('billing.checkout.planTitle')}
            </h2>
            <RadioCardGroup
              legend={t('plans.legend')}
              hideLegend
              name="billing-plan"
              value={plan}
              onChange={(value) => {
                const next = toPaidPlan(value);
                if (next !== null) setPlan(next);
              }}
              data-cy="billing-plan-options"
            >
              <PlanChoiceCards cyPrefix="billing-plan" hideTrial={trialUsed || (quote !== null && quote.trialDays === 0)} />
            </RadioCardGroup>
          </section>

          <section className={styles.card} aria-labelledby="billing-checkout-pay-title" data-cy="billing-checkout-method">
            <h2 id="billing-checkout-pay-title" className={styles.h2}>
              {t('billing.checkout.methodTitle')}
            </h2>
            <Select
              label={t('billing.checkout.country')}
              value={country}
              options={countries}
              onChange={(event) => {
                setCountry(event.target.value);
              }}
              hint={t('billing.checkout.countryHint')}
              error={countryUnsupported ? t('billing.errors.billing-country-unsupported') : undefined}
              data-cy="billing-checkout-country"
            />
            <RadioCardGroup
              legend={t('billing.checkout.methodLegend')}
              name="billing-method-group"
              value={activeGroup}
              onChange={(value) => {
                setGroup(value === PaymentMethodGroup.prepaid ? PaymentMethodGroup.prepaid : PaymentMethodGroup.autoRenew);
              }}
              data-cy="billing-checkout-group"
            >
              <RadioCard
                value={PaymentMethodGroup.autoRenew}
                title={t('billing.checkout.autoRenew.title')}
                description={
                  <>
                    {t('billing.checkout.autoRenew.description')}
                    {yearly ? (
                      <span className={styles.cardHint} data-cy="billing-checkout-prepaid-hint">
                        {t('billing.checkout.autoRenew.prepaidHint')}
                      </span>
                    ) : null}
                  </>
                }
                data-cy="billing-checkout-group-auto-renew"
              />
              {yearly ? (
                <RadioCard
                  value={PaymentMethodGroup.prepaid}
                  title={t('billing.checkout.prepaid.title')}
                  description={t('billing.checkout.prepaid.description')}
                  data-cy="billing-checkout-group-prepaid"
                />
              ) : null}
            </RadioCardGroup>
            {!yearly ? (
              <div className={styles.note} data-cy="billing-checkout-monthly-prepaid-note">
                <p className={styles.noteText}>{t('billing.checkout.monthlyPrepaidNote')}</p>
                <Button
                  variant="outline"
                  size="sm"
                  onClick={() => {
                    setPlan(plan === 'premiumMonthly' ? 'premiumYearly' : 'proYearly');
                    setGroup(PaymentMethodGroup.prepaid);
                  }}
                  data-cy="billing-checkout-switch-yearly-prepaid"
                >
                  {t('billing.checkout.switchYearlyPrepaid')}
                </Button>
              </div>
            ) : null}
            {activeGroup === PaymentMethodGroup.prepaid ? (
              <p className={styles.note} data-cy="billing-checkout-prepaid-note">
                {t('billing.checkout.prepaid.note')}
              </p>
            ) : null}
          </section>

          <section className={styles.card} aria-labelledby="billing-checkout-quote-title" data-cy="billing-checkout-quote">
            <h2 id="billing-checkout-quote-title" className={styles.h2}>
              {t('billing.checkout.quoteTitle')}
            </h2>
            {countryUnsupported ? null : quoteError ? (
              <p className={styles.error} role="alert" data-cy="billing-checkout-quote-error">
                {quoteError}
              </p>
            ) : quote === null ? (
              <SkeletonGroup label={t('common.loading')} data-cy="billing-checkout-quote-loading">
                <Skeleton shape="text" width="lg" />
                <Skeleton shape="text" width="md" />
              </SkeletonGroup>
            ) : (
              <>
                <dl className={styles.summary}>
                  <dt>{t('billing.checkout.net')}</dt>
                  <dd data-cy="billing-checkout-net">{formatMoney(lang, quote.amountNet, quote.currency)}</dd>
                  <dt>
                    {t('billing.checkout.vat', {
                      rate: new Intl.NumberFormat(lang, { maximumFractionDigits: 2 }).format(quote.vatRatePercent),
                    })}
                  </dt>
                  <dd data-cy="billing-checkout-vat">{formatMoney(lang, quote.vat, quote.currency)}</dd>
                  <dt className={styles.total}>{t('billing.checkout.total')}</dt>
                  <dd className={styles.total} data-cy="billing-checkout-total">
                    {formatMoney(lang, quote.amountGross, quote.currency)}
                  </dd>
                </dl>
                <p className={styles.small} data-cy="billing-checkout-terms">
                  {t(quote.renewsAutomatically ? 'billing.checkout.renewsAuto' : 'billing.checkout.noRenewal', {
                    period: t(`billing.period.${yearly ? 'yearly' : 'monthly'}`),
                  })}
                </p>
                <ul className={styles.links} aria-label={t('billing.checkout.methodsLabel')} data-cy="billing-checkout-methods">
                  {quote.methods.map((method) => (
                    <li key={method} className={styles.small}>
                      {t(`billing.method.${method}`)}
                    </li>
                  ))}
                </ul>

                {quote.trialDays > 0 && quote.trialEndsAt ? (
                  <p className={styles.success} data-cy="billing-checkout-trial">
                    {quote.renewsAutomatically
                      ? t('billing.checkout.trialThen', {
                          trialEndsAt: formatDate(lang, quote.trialEndsAt),
                          amountGross: formatMoney(lang, quote.amountGross, quote.currency),
                          period: t(`billing.period.${yearly ? 'yearly' : 'monthly'}`),
                        })
                      : t('billing.checkout.trialPrepaid', { trialEndsAt: formatDate(lang, quote.trialEndsAt) })}
                  </p>
                ) : null}

                <div className={styles.consent} data-cy="billing-checkout-consent">
                  {/* The text is the server's, verbatim: it is hashed for the consent record. Plain text only. */}
                  <p className={styles.small} data-cy="billing-checkout-start-now-text">
                    {quote.startNowText}
                  </p>
                </div>

                <p className={styles.small} data-cy="billing-checkout-withdrawal-info">
                  {t('billing.checkout.withdrawalInfo', { date: formatDate(lang, quote.withdrawalDeadline) })}
                </p>
                <ul className={styles.links} data-cy="billing-checkout-legal">
                  <li>
                    <Link to={paths.terms(lang)} className={styles.link} target="_blank" data-cy="billing-checkout-terms-link">
                      {t('billing.checkout.termsLink')}
                    </Link>
                  </li>
                  <li>
                    <Link to={paths.withdraw(lang)} className={styles.link} target="_blank" data-cy="billing-checkout-withdraw-link">
                      {t('billing.checkout.withdrawLink')}
                    </Link>
                  </li>
                </ul>
              </>
            )}

            {payError ? (
              <p className={styles.error} role="alert" data-cy="billing-checkout-error">
                {payError}
              </p>
            ) : null}
            <div className={styles.actions}>
              <Button variant="primary" size="lg" loading={checkout.isPending} disabled={quote === null || countryUnsupported} onClick={pay} data-cy="billing-checkout-pay">
                {quote ? (quote.trialDays > 0 ? t('billing.checkout.startTrial') : t('billing.checkout.pay', { amount: formatMoney(lang, quote.amountGross, quote.currency) })) : t('billing.checkout.payShort')}
              </Button>
              <ButtonLink to={paths.pro(lang)} variant="ghost" size="lg" data-cy="billing-checkout-back">
                {t('billing.checkout.back')}
              </ButtonLink>
            </div>
          </section>
        </>
      )}
    </article>
  );
}
