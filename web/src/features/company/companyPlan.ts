import type { CompanyUserDto } from '../../api/generated/model/companyUserDto';
import { CompanyPlan } from '../../api/generated/model/companyPlan';

/** The plans a company admin can give: User, Pro and Premium. */
export const COMPANY_PLANS = [CompanyPlan.user, CompanyPlan.pro, CompanyPlan.premium] as const;

/** The plan a member has now (a CompanyUserDto carries the ladder level). */
export function planOf(user: CompanyUserDto): CompanyPlan {
  return COMPANY_PLANS.find((plan) => plan === user.roleLevel) ?? CompanyPlan.user;
}
