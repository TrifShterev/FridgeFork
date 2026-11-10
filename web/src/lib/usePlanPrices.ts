import { useGetPlans } from '../api/generated/endpoints/plans/plans';
import type { PlanPrices } from '../features/auth/signup/signupModel';
import { useLanguage } from '../i18n/useLanguage';

/** Formats an amount in the UI language, e.g. 4.99 EUR -> "€4.99" (en), "4,99 €" (fi, bg). */
export function formatMoney(lang: string, amount: number, currency: string): string {
  return new Intl.NumberFormat(lang, { style: 'currency', currency }).format(amount);
}

/** Pro prices from GET /plans, formatted for the UI language. Undefined while loading or when the request fails. */
export function usePlanPrices(): PlanPrices | undefined {
  const lang = useLanguage();
  const query = useGetPlans({ query: { staleTime: 10 * 60_000 } });
  const plans = query.data;
  if (!plans) return undefined;
  return {
    monthly: formatMoney(lang, plans.proMonthly.price, plans.currency),
    yearly: formatMoney(lang, plans.proYearly.price, plans.currency),
    yearlyPerMonth: formatMoney(lang, plans.proYearly.monthlyEquivalent, plans.currency),
    savePercent: plans.proYearly.discountPercent,
  };
}
