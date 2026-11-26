import { trackEvent } from './ga';

/**
 * Typed analytics events. Parameters are low-cardinality and non-personal: a plan tier, a language, a feature, a mode.
 * Never an e-mail, a name, an account id, text a person typed, or a search query. A recipe slug is public and allowed.
 */
export type SignUpMethod = 'email' | 'social';
export type SpinEventKind = 'recipes' | 'menus';
export type SpinSkipReason = 'user' | 'reduced_motion';
export type SaveKind = 'recipe' | 'menu';
export type ListSource = 'recipes' | 'planner';

export const trackSignUpStart = (): void => {
  trackEvent('sign_up_start');
};
export const trackSignUpComplete = (method: SignUpMethod): void => {
  trackEvent('sign_up_complete', { method });
};

export const trackSnapStart = (): void => {
  trackEvent('snap_my_fridge_start');
};
export const trackSnapReviewed = (detected: number): void => {
  trackEvent('snap_my_fridge_reviewed', { detected_count: Math.min(detected, 50) });
};
export const trackSnapConfirmed = (confirmed: number): void => {
  trackEvent('snap_my_fridge_confirmed', { confirmed_count: Math.min(confirmed, 50) });
};

export const trackRecipeSaved = (kind: SaveKind): void => {
  trackEvent('recipe_saved', { kind });
};
export const trackMealPlanCreated = (): void => {
  trackEvent('meal_plan_created');
};
export const trackShoppingListCreated = (source: ListSource): void => {
  trackEvent('shopping_list_created', { source });
};
/** The plan request a signed-in person sent from the plan tab (there is no payment yet). */
export const trackSubscriptionStarted = (plan: string): void => {
  trackEvent('subscription_started', { plan });
};

export const trackBlogCtaClick = (placement: string, target: string): void => {
  trackEvent('blog_cta_click', { placement, target });
};

export const trackSpinStarted = (kind: SpinEventKind): void => {
  trackEvent('spin_started', { kind });
};
export const trackSpinSkipped = (kind: SpinEventKind, reason: SpinSkipReason): void => {
  trackEvent('spin_skipped', { kind, reason });
};
