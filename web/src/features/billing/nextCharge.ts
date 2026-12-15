import type { BusinessSubscriptionDto } from '../../api/generated/model/businessSubscriptionDto';

export interface NextCharge {
  amount: number;
  /** incl: total with VAT; reverse: total with no VAT (reverse charge); excl: net, VAT not known yet. */
  kind: 'incl' | 'reverse' | 'excl';
}

/** What the next Business invoice shows and how its VAT is worded; null when there is no next charge to show. */
export function nextCharge(b: Pick<BusinessSubscriptionDto, 'nextAmount' | 'nextAmountNet' | 'nextVatAmount' | 'reverseCharge'>): NextCharge | null {
  const { nextAmount, nextAmountNet, nextVatAmount } = b;
  if (nextAmount != null && (b.reverseCharge || nextVatAmount === 0)) return { amount: nextAmount, kind: 'reverse' };
  if (nextAmount != null && nextVatAmount != null && nextVatAmount > 0) return { amount: nextAmount, kind: 'incl' };
  if (nextVatAmount == null && nextAmountNet != null) return { amount: nextAmountNet, kind: 'excl' };
  return null;
}
