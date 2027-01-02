import type { SubscriptionDto } from '../../api/generated/model/subscriptionDto';
import { SubscriptionStatus } from '../../api/generated/model/subscriptionStatus';
import { RenewalMode } from '../../api/generated/model/renewalMode';
import { PlanChoice } from '../../api/generated/model/planChoice';

export type PaidPlan =
  | typeof PlanChoice.proMonthly
  | typeof PlanChoice.proYearly
  | typeof PlanChoice.premiumMonthly
  | typeof PlanChoice.premiumYearly;

export const PAID_PLANS: readonly PaidPlan[] = [
  PlanChoice.proMonthly,
  PlanChoice.proYearly,
  PlanChoice.premiumMonthly,
  PlanChoice.premiumYearly,
];

export function toPaidPlan(value: string | null): PaidPlan | null {
  return PAID_PLANS.find((plan) => plan === value) ?? null;
}

export function isYearly(plan: string): boolean {
  return plan === PlanChoice.proYearly || plan === PlanChoice.premiumYearly;
}

/** True while the subscription gives (or will give) the plan: the plan is then managed here, not requested by hand. */
export function isLiveSubscription(subscription: SubscriptionDto | null): subscription is SubscriptionDto {
  return (
    subscription !== null &&
    (subscription.status === SubscriptionStatus.active ||
      subscription.status === SubscriptionStatus.trialing ||
      subscription.status === SubscriptionStatus.pendingStart ||
      subscription.status === SubscriptionStatus.cancelAtPeriodEnd)
  );
}

/** A prepaid year paid during its free trial: `active` already, while the paid year only starts when the trial ends. */
export function isPaidTrial(subscription: SubscriptionDto, now: number): boolean {
  return (
    subscription.status === SubscriptionStatus.active &&
    subscription.renewalMode === RenewalMode.prepaid &&
    subscription.trialEndsAt != null &&
    Date.parse(subscription.trialEndsAt) > now
  );
}
