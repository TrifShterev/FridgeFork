import type { QueryClient } from '@tanstack/react-query';
import { useIsBootstrapping, useIsSignedIn } from '../api/authToken';
import { getGetPlansQueryKey, useGetPlans } from '../api/generated/endpoints/plans/plans';
import type { GetPlansParams } from '../api/generated/model/getPlansParams';
import type { PlanPriceDto } from '../api/generated/model/planPriceDto';
import type { PlansResponse } from '../api/generated/model/plansResponse';
import type { PriceRegion } from '../api/generated/model/priceRegion';
import type { PlanPrices } from '../features/auth/signup/signupModel';
import { useLanguage } from '../i18n/useLanguage';

/** Formats an amount in the UI language, e.g. 4.99 EUR -> "€4.99" (en), "4,99 €" (fi, bg). */
export function formatMoney(lang: string, amount: number, currency: string): string {
  return new Intl.NumberFormat(lang, { style: 'currency', currency }).format(amount);
}

const PLANS_STALE_MS = 30_000;

/** Drops every cached GET /plans (any country, language or auth state): call after an admin change that alters what /plans answers. */
export function invalidatePlans(queryClient: QueryClient): void {
  void queryClient.invalidateQueries({ queryKey: getGetPlansQueryKey() });
}

/**
 * GET /plans, the one source of prices (gross, VAT included) and limits. The server picks the price region: the account's
 * for a signed-in user, else the country given here (the sign-up wizard passes the one chosen there), else the UI language.
 * The language is part of the key (it is sent as Accept-Language), so switching to BG refetches the Bulgarian prices.
 */
export function usePlansQuery(country?: string) {
  const lang = useLanguage();
  // The server prices by the account when a token is sent, so the auth state is part of the key and nothing is fetched
  // while the start-up silent refresh runs (it would be answered, and cached, as a guest).
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const params: GetPlansParams | undefined = country ? { country: country.trim().toUpperCase() } : undefined;
  return useGetPlans(params, {
    query: {
      staleTime: PLANS_STALE_MS,
      enabled: !bootstrapping,
      queryKey: [...getGetPlansQueryKey(params), lang, signedIn ? 'account' : 'guest'],
    },
  });
}

export interface AllPlanPrices extends PlanPrices {
  /** The Premium tier, formatted the same way (absent if the API answers without it). */
  premium?: PlanPrices;
  /** Business, per kitchen: display only, sold to organizations. */
  business?: PlanPrices;
  /** The free trial of a paid plan, in days (0 = none). */
  trialDays: number;
  /** The price region the server used. */
  region: PriceRegion;
}

/** True when the Pro plan already includes SnapMyFridge (GET /plans). False while loading, so "coming soon" is the safe default. */
export function useSnapFridgeAvailable(): boolean {
  const query = usePlansQuery();
  return query.data?.snapFridgeAvailable === true;
}

/** Whether GET /plans has loaded, and whether checkout is live (also from GET /plans). */
export function usePlanVat(): { loaded: boolean; checkoutEnabled: boolean } {
  const query = usePlansQuery();
  return { loaded: query.data !== undefined, checkoutEnabled: query.data?.checkoutEnabled === true };
}

function tierPrices(lang: string, currency: string, monthly: PlanPriceDto, yearly: PlanPriceDto): PlanPrices {
  return {
    monthly: formatMoney(lang, monthly.price, currency),
    yearly: formatMoney(lang, yearly.price, currency),
    yearlyPerMonth: formatMoney(lang, yearly.monthlyEquivalent, currency),
    savePercent: yearly.savePercent,
    taxInclusive: monthly.taxInclusive !== false,
  };
}

export function formatPlanPrices(lang: string, plans: PlansResponse): AllPlanPrices {
  return {
    ...tierPrices(lang, plans.currency, plans.proMonthly, plans.proYearly),
    premium: tierPrices(lang, plans.currency, plans.premiumMonthly, plans.premiumYearly),
    business: tierPrices(lang, plans.currency, plans.businessMonthly, plans.businessYearly),
    trialDays: plans.trialDays,
    region: plans.region,
  };
}

/** Pro, Premium and Business prices (gross, VAT included) from GET /plans, formatted for the UI language. Undefined while loading or when the request fails. */
export function usePlanPrices(country?: string): AllPlanPrices | undefined {
  const lang = useLanguage();
  const query = usePlansQuery(country);
  const plans = query.data;
  return plans ? formatPlanPrices(lang, plans) : undefined;
}
