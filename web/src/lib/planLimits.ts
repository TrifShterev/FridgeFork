import type { PlanLimitsDto } from '../api/generated/model/planLimitsDto';
import { usePlansQuery } from './usePlanPrices';

/** What one plan allows. null means unlimited, 0 not included. */
export interface TierLimits {
  /** Recipe spins and menu spins every 24 hours (each). */
  spins: number | null;
  savedRecipes: number | null;
  savedMenus: number | null;
  /** SnapMyFridge photos every 24 hours; 0 when the plan does not include it. */
  snapPhotos: number | null;
  /** Menus the user builds themselves; 0 when the plan does not include it. */
  customMenus: number | null;
  /** Cookbooks; 0 when the plan does not include it. */
  cookbooks: number | null;
  /** How many days ahead the meal planner reaches; 0 when the plan does not include it. */
  plannerDaysAhead: number | null;
  /** Extra fridges beside the main one; 0 when the plan does not include them. */
  extraFridges: number | null;
}

export interface PlanLimits {
  free: TierLimits;
  pro: TierLimits;
  premium: TierLimits;
  /** Per kitchen; null = unlimited. */
  business: TierLimits;
}

function tier(dto: PlanLimitsDto): TierLimits {
  return {
    spins: dto.recipeSpins,
    savedRecipes: dto.savedRecipes,
    savedMenus: dto.savedMenus,
    snapPhotos: dto.snapPhotos,
    customMenus: dto.customMenus,
    cookbooks: dto.cookbooks,
    plannerDaysAhead: dto.plannerDaysAhead,
    extraFridges: dto.extraFridges, // required now; null = unlimited, kept as is
  };
}

const NO_LIMITS: TierLimits = {
  spins: 0,
  savedRecipes: 0,
  savedMenus: 0,
  snapPhotos: 0,
  customMenus: 0,
  cookbooks: 0,
  plannerDaysAhead: 0,
  extraFridges: 0,
};

/**
 * Shown only until GET /plans answers. Not the real rules: it holds no numbers (0 everywhere), so no wrong figure is ever
 * rendered as a plan benefit. Callers that print numbers should wait for {@link usePlanLimits} to return a value.
 */
const LOADING_LIMITS: PlanLimits = {
  free: NO_LIMITS,
  pro: NO_LIMITS,
  premium: NO_LIMITS,
  business: NO_LIMITS,
};

/** The plan limits to show in benefit copy, from GET /plans. `undefined` while loading or when the request fails. */
export function usePlanLimitsOrUndefined(country?: string): PlanLimits | undefined {
  const query = usePlansQuery(country);
  const limits = query.data?.limits;
  if (!limits) return undefined;
  return { free: tier(limits.free), pro: tier(limits.pro), premium: tier(limits.premium), business: tier(limits.business) };
}

/** The plan limits for benefit copy: the server's numbers, or an all-zero placeholder while they load. */
export function usePlanLimits(): PlanLimits {
  return usePlanLimitsOrUndefined() ?? LOADING_LIMITS;
}

/** Interpolation values for the `{{spins}}`, `{{recipes}}`, `{{menus}}` and `{{photos}}` placeholders of one tier. */
export function tierParams(t: TierLimits): {
  spins: number;
  recipes: number;
  menus: number;
  photos: number;
  customMenus: number;
  cookbooks: number;
  plannerDays: number;
  extraFridges: number;
} {
  return {
    spins: t.spins ?? 0,
    recipes: t.savedRecipes ?? 0,
    menus: t.savedMenus ?? 0,
    photos: t.snapPhotos ?? 0,
    customMenus: t.customMenus ?? 0,
    cookbooks: t.cookbooks ?? 0,
    plannerDays: t.plannerDaysAhead ?? 0,
    extraFridges: t.extraFridges ?? 0,
  };
}

/** Interpolation values for the upsell strings that compare tiers: `{{free}}`, `{{pro}}` and `{{premium}}`. */
export function compareParams(limits: PlanLimits, pick: 'spins' | 'savedRecipes' | 'savedMenus' | 'extraFridges' | 'cookbooks' | 'plannerDaysAhead') {
  return { free: limits.free[pick] ?? 0, pro: limits.pro[pick] ?? 0, premium: limits.premium[pick] ?? 0 };
}

/** A plan that offers a feature, with the real number it gives. */
export interface PlanOffer {
  plan: 'pro' | 'premium';
  value: number;
}

/**
 * The cheapest plan whose limit for `pick` is above 0, with that limit. A 0 is "not included" and is never an offer.
 * `null` when GET /plans has not answered, or when no paid plan has a finite number above 0 (hide the sentence then).
 */
export function firstPlanWith(limits: PlanLimits | undefined, pick: 'customMenus' | 'cookbooks' | 'plannerDaysAhead'): PlanOffer | null {
  if (!limits) return null;
  for (const plan of ['pro', 'premium'] as const) {
    const value = limits[plan][pick];
    if (value !== null && value > 0) return { plan, value };
  }
  return null;
}
