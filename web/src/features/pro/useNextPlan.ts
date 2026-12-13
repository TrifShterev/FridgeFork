import { RoleLevel } from '../../api/generated/model/roleLevel';
import { paths } from '../../app/paths';
import type { Language } from '../../i18n/languages';
import { useCurrentUser } from '../auth/session';

export type UpsellPlan = 'pro' | 'premium';

/**
 * The plan to suggest: Pro for a guest or a Free account, Premium for a Pro account, none above that (Premium and
 * staff have nothing to upgrade to). Display only; what a plan allows always comes from capabilities.
 */
export function useNextPlan(): UpsellPlan | null {
  const user = useCurrentUser();
  const level = user?.roleLevel;
  // A Business kitchen already has everything unlimited.
  if (user?.capabilities.hasBusinessPlan === true) return null;
  if (level === RoleLevel.premium || level === RoleLevel.admin || level === RoleLevel.superAdmin) return null;
  return level === RoleLevel.pro ? 'premium' : 'pro';
}

/** The plans page, opened on the plan to suggest (the plain page when there is none). */
export function proPath(lang: Language, plan: UpsellPlan | null): string {
  return plan === null ? paths.pro(lang) : paths.pro(lang, { plan });
}
