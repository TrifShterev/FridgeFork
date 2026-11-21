import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { usePlanPrices } from '../../lib/usePlanPrices';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import styles from './UpsellPrompt.module.css';
import { useNextPlan, type UpsellPlan } from './useNextPlan';

function ctaLabelKey(plan: UpsellPlan) {
  return plan === 'premium' ? 'upsell.goPremium' : 'upsell.getPro';
}

/** "From €4.99/month, excl. VAT": the entry price of a plan, so an upgrade prompt never hides what it costs. */
export function UpsellPrice({ plan, 'data-cy': dataCy = 'upsell-price' }: { plan: UpsellPlan; 'data-cy'?: string }) {
  const { t } = useTranslation();
  const prices = usePlanPrices();
  const price = plan === 'premium' ? prices?.premium?.monthly : prices?.monthly;
  if (price === undefined) return null;
  return (
    <span className={styles.price} data-cy={dataCy}>
      {t('upsell.fromPrice', { plan: t(`upsell.planName.${plan}`), price })}
    </span>
  );
}

export interface UpsellCtaProps {
  /** The plan to open; omitted = the next plan up from the user's own. */
  plan?: UpsellPlan;
  variant?: 'primary' | 'dark' | 'outline';
  size?: 'sm' | 'md' | 'lg';
  block?: boolean;
  /** Prints the plan's price (excl. VAT) under the button. */
  showPrice?: boolean;
  /** Selector of the button; the price gets `${data-cy}-price`. */
  'data-cy': string;
  onClick?: () => void;
}

/** The one upgrade button: it names the plan ("Get Pro", "Go Premium") and opens the plans page on that plan. */
export function UpsellCta({ plan: planProp, variant = 'primary', size = 'lg', block, showPrice = false, onClick, 'data-cy': dataCy }: UpsellCtaProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const next = useNextPlan();
  const plan = planProp ?? next ?? 'pro';
  return (
    <span className={block ? styles.ctaBlock : styles.cta}>
      <ButtonLink
        to={paths.pro(lang, { plan })}
        variant={variant}
        size={size}
        {...(block ? { block } : {})}
        {...(onClick ? { onClick } : {})}
        data-cy={dataCy}
      >
        {t(ctaLabelKey(plan))}
      </ButtonLink>
      {showPrice ? <UpsellPrice plan={plan} data-cy={`${dataCy}-price`} /> : null}
    </span>
  );
}

export interface UpsellPromptProps {
  /** Already-translated text: what ran out or is locked. */
  message: ReactNode;
  /** The plan to suggest; omitted = the next plan up from the user's own; null shows the message without a link (nothing gives more). */
  plan?: UpsellPlan | null;
  /** `status` for a notice that appears after the page loaded. */
  role?: 'status';
  /** Selector of the prompt; the link gets `ctaDataCy`. */
  'data-cy': string;
  ctaDataCy: string;
}

/** A limit or lock message with the way to get more: the same copy pattern on every screen. */
export function UpsellPrompt({ message, plan: planProp, role, 'data-cy': dataCy, ctaDataCy }: UpsellPromptProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const next = useNextPlan();
  const plan = planProp === undefined ? next : planProp;
  return (
    <p className={styles.prompt} {...(role ? { role } : {})} data-cy={dataCy}>
      {message}
      {plan === null ? null : (
        <>
          {' '}
          <Link to={paths.pro(lang, { plan })} className={styles.link} data-cy={ctaDataCy}>
            {t(ctaLabelKey(plan))}
          </Link>
        </>
      )}
    </p>
  );
}
