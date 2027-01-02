import type { BusinessSubscriptionDto } from '../../../api/generated/model/businessSubscriptionDto';
import { SubscriptionStatus } from '../../../api/generated/model/subscriptionStatus';

/**
 * True while the company's Business subscription runs: then it must have an Owner who holds it. Used for what to say
 * before a click; the server decides (409 `last-owner-with-subscription`).
 */
export function hasRunningSubscription(business: BusinessSubscriptionDto | undefined): boolean {
  return (
    business?.subscriptionId != null &&
    business.status !== SubscriptionStatus.ended &&
    business.status !== SubscriptionStatus.withdrawn
  );
}
