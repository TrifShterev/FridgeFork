import { useGetPlans } from '../api/generated/endpoints/plans/plans';
import type { PlanPrices } from '../features/auth/signup/signupModel';
import { useLanguage } from '../i18n/useLanguage';

/** Formats an amount in the UI language, e.g. 4.99 EUR -> "€4.99" (en), "4,99 €" (fi, bg). */
export function formatMoney(lang: string, amount: number, currency: string): string {
  return new Intl.NumberFormat(lang, { style: 'currency', currency }).format(amount);
}

export interface AllPlanPrices extends PlanPrices {
  /** The Premium tier, formatted the same way (absent if the API answers without it). */
  premium?: PlanPrices;
}

/** True when the Pro plan already includes SnapMyFridge (GET /plans). False while loading, so "coming soon" is the safe default. */
export function useSnapFridgeAvailable(): boolean {
  const query = useGetPlans({ query: { staleTime: 10 * 60_000 } });
  return query.data?.snapFridgeAvailable === true;
}

/** The VAT rate (percent, formatted for the UI language) the plan prices include, and whether checkout is live: both from GET /plans. */
export function usePlanVat(): { rate: string | undefined; checkoutEnabled: boolean } {
  const lang = useLanguage();
  const query = useGetPlans({ query: { staleTime: 10 * 60_000 } });
  const data = query.data;
  return {
    rate: data ? new Intl.NumberFormat(lang, { maximumFractionDigits: 2 }).format(data.displayVatRatePercent) : undefined,
    checkoutEnabled: data?.checkoutEnabled === true,
  };
}

/** Pro and Premium prices (incl. VAT) from GET /plans, formatted for the UI language. Undefined while loading or when the request fails. */
export function usePlanPrices(): AllPlanPrices | undefined {
  const lang = useLanguage();
  const query = useGetPlans({ query: { staleTime: 10 * 60_000 } });
  const plans = query.data;
  if (!plans) return undefined;
  // Typed as present, but an older API build may answer without the Premium tier: show Pro only then.
  const tier = plans as Partial<Pick<typeof plans, 'premiumMonthly' | 'premiumYearly'>>;
  const premium: PlanPrices | undefined =
    tier.premiumMonthly && tier.premiumYearly
      ? {
          monthly: formatMoney(lang, tier.premiumMonthly.priceInclVat, plans.currency),
          yearly: formatMoney(lang, tier.premiumYearly.priceInclVat, plans.currency),
          yearlyPerMonth: formatMoney(lang, tier.premiumYearly.monthlyEquivalentInclVat, plans.currency),
          savePercent: tier.premiumYearly.discountPercent,
        }
      : undefined;
  return {
    monthly: formatMoney(lang, plans.proMonthly.priceInclVat, plans.currency),
    yearly: formatMoney(lang, plans.proYearly.priceInclVat, plans.currency),
    yearlyPerMonth: formatMoney(lang, plans.proYearly.monthlyEquivalentInclVat, plans.currency),
    savePercent: plans.proYearly.discountPercent,
    ...(premium ? { premium } : {}),
  };
}
