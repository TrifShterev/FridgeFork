import type { TFunction } from 'i18next';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { useIsSignedIn } from '../../api/authToken';
import { RoleLevel } from '../../api/generated/model/roleLevel';
import { paths } from '../../app/paths';
import { BLOG_ARTICLE, type BlogArticleId } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { useLanguage } from '../../i18n/useLanguage';
import { SeoHead } from '../../seo/SeoHead';
import { usePlanLimitsOrUndefined, type PlanLimits, type TierLimits } from '../../lib/planLimits';
import { usePlanPrices, usePlanVat, useSnapFridgeAvailable, type AllPlanPrices } from '../../lib/usePlanPrices';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { cx } from '../../ui/cx';
import { formatDate } from '../../ui/format';
import { CheckIcon } from '../../ui/Icon/icons';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tabs } from '../../ui/Tabs/Tabs';
import { useIsPhone } from '../../ui/useIsPhone';
import { useCurrentUser } from '../auth/session';
import { ProGateBanner } from './ProGateBanner';
import styles from './Pro.module.css';

type Plan = 'free' | 'pro' | 'premium';

const PLANS: readonly Plan[] = ['free', 'pro', 'premium'];

/** The comparison rows: the same list for every plan, so a missing feature reads "Not included" instead of vanishing. */
const ROWS = [
  'spins',
  'savedRecipes',
  'savedMenus',
  'extraFridges',
  'customMenus',
  'cookbooks',
  'planner',
  'snap',
  'print',
  'web',
] as const;
type RowKey = (typeof ROWS)[number];

/** The rows with an article to read: a small "Learn more" link in the row head. */
const ROW_ARTICLES: Partial<Record<RowKey, BlogArticleId>> = {
  planner: BLOG_ARTICLE.mealPlanning,
  cookbooks: BLOG_ARTICLE.organizeRecipes,
  customMenus: BLOG_ARTICLE.threeCourseMenus,
  snap: BLOG_ARTICLE.photoTest,
  extraFridges: BLOG_ARTICLE.organizeFridge,
};

/** The rows a plan card leads with, most useful first. A card shows at most four of them (the table has them all). */
const BULLET_ORDER: readonly RowKey[] = ['spins', 'savedRecipes', 'snap', 'planner', 'cookbooks', 'customMenus', 'savedMenus', 'extraFridges', 'print'];
const MAX_BULLETS = 4;

type Billing = 'monthly' | 'yearly';

/** Selectors that older tests know: Free `pro-free`, Pro `pro-benefits`, Premium `pro-premium`. */
const SECTION_CY: Record<Plan, string> = { free: 'pro-free', pro: 'pro-benefits', premium: 'pro-premium' };

function toPlan(value: string | null): Plan | null {
  return value === 'pro' || value === 'premium' ? value : null;
}

/** A plan number as text: null = no cap, 0 = not part of the plan. */
function countText(t: TFunction, n: number | null, kind: 'count' | 'perDay' | 'days'): string {
  if (n === null) return t('pro.compare.unlimited');
  if (n === 0) return t('pro.compare.notIncluded');
  if (kind === 'perDay') return t('pro.compare.perDay', { count: n });
  if (kind === 'days') return t('pro.compare.days', { count: n });
  return String(n);
}

function rowValue(t: TFunction, row: RowKey, plan: Plan, tier: TierLimits, snapAvailable: boolean): string {
  switch (row) {
    case 'spins':
      return countText(t, tier.spins, 'perDay');
    case 'savedRecipes':
      return countText(t, tier.savedRecipes, 'count');
    case 'savedMenus':
      return countText(t, tier.savedMenus, 'count');
    case 'extraFridges':
      return countText(t, tier.extraFridges, 'count');
    case 'customMenus':
      return countText(t, tier.customMenus, 'count');
    case 'cookbooks':
      return countText(t, tier.cookbooks, 'count');
    case 'planner':
      return countText(t, tier.plannerDaysAhead, 'days');
    case 'snap':
      if (tier.snapPhotos !== 0 && !snapAvailable) return t('pro.compare.soon');
      return countText(t, tier.snapPhotos, 'perDay');
    case 'print':
      return t(`pro.compare.print.${plan}`);
    case 'web':
      return plan === 'free' ? t('pro.compare.notIncluded') : t('pro.compare.soon');
  }
}

interface PlanCardProps {
  plan: Plan;
  tier: TierLimits;
  prices: AllPlanPrices | undefined;
  snapAvailable: boolean;
  billing: Billing;
  /** Phones show one card at a time, with its whole list. */
  full: boolean;
  current: boolean;
  highlighted: boolean;
  /** The signed-in user can ask for this plan (it is above their own and they are not staff). */
  requestable: boolean;
  /** Payments are live: the button is "Subscribe" and leads to checkout. */
  checkoutEnabled: boolean;
  /** The VAT rate the prices include (formatted), once GET /plans has answered. */
  vatRate: string | undefined;
}

function PlanCard({ plan, tier, prices, snapAvailable, billing, full, current, highlighted, requestable, checkoutEnabled, vatRate }: PlanCardProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const planPrices = plan === 'pro' ? prices : plan === 'premium' ? prices?.premium : undefined;
  const titleId = `pro-plan-title-${plan}`;
  const name = t(`pro.compare.planName.${plan}`);
  const included = (row: RowKey) => rowValue(t, row, plan, tier, snapAvailable) !== t('pro.compare.notIncluded');
  const bulletRows = full
    ? ROWS
    : BULLET_ORDER.filter(included).slice(0, MAX_BULLETS);

  return (
    <li className={styles.planItem} data-cy={`pro-plan-${plan}`}>
      <section
        className={cx(styles.plan, current && styles.planCurrent, highlighted && styles.planHighlighted)}
        aria-labelledby={titleId}
        data-current={current ? 'true' : undefined}
        data-highlighted={highlighted ? 'true' : undefined}
        data-cy={SECTION_CY[plan]}
      >
        <div className={styles.planHead}>
          <h2 id={titleId} className={styles.h2} data-cy={`pro-plan-name-${plan}`}>
            {name}
          </h2>
          {current ? (
            <span className={styles.badge} data-cy="pro-current">
              {t('pro.compare.yourPlan')}
            </span>
          ) : highlighted ? (
            <span className={styles.badgeAccent} data-cy="pro-suggested">
              {t('pro.compare.suggested')}
            </span>
          ) : null}
        </div>
        <p className={styles.tagline}>{t(`pro.compare.tagline.${plan}`)}</p>

        {plan === 'free' ? (
          <div className={styles.priceBlock} data-cy="pro-free-price">
            <p className={styles.priceMain}>{t('pro.compare.freePrice')}</p>
            <p className={styles.priceSub}>{t('pro.compare.freeNote')}</p>
          </div>
        ) : planPrices ? (
          <div className={styles.priceBlock} data-cy={plan === 'pro' ? 'pro-prices' : 'pro-premium-prices'}>
            {billing === 'monthly' ? (
              <>
                <p className={styles.priceMain} data-cy={plan === 'pro' ? 'pro-price-monthly' : 'pro-premium-price-monthly'}>
                  {t('pro.priceMonthly', { price: planPrices.monthly })}
                </p>
                <p className={styles.priceSub}>{t('pro.billedMonthly')}</p>
              </>
            ) : (
              <>
                <p className={styles.priceMain} data-cy={plan === 'pro' ? 'pro-price-yearly' : 'pro-premium-price-yearly'}>
                  {t('pro.priceMonthly', { price: planPrices.yearlyPerMonth })}
                </p>
                <p className={styles.priceSub}>{t('pro.billedYearly', { total: planPrices.yearly, percent: planPrices.savePercent })}</p>
              </>
            )}
            <p className={styles.vat} data-cy={`pro-${plan}-vat`}>
              {vatRate === undefined ? t('pro.compare.inclVatShort') : t('pro.compare.inclVat', { rate: vatRate })}
            </p>
          </div>
        ) : (
          <SkeletonGroup label={t('common.loading')} data-cy={`pro-${plan}-price-loading`}>
            <Skeleton shape="text" width="md" />
            <Skeleton shape="text" width="lg" />
          </SkeletonGroup>
        )}

        <ul className={styles.bullets} data-cy={`pro-${plan}-bullets`}>
          {bulletRows.map((row) => (
            <li key={row} className={styles.bullet} data-cy={`pro-${plan}-row-${row}`}>
              <span className={cx(styles.tick, !included(row) && styles.tickOff)} aria-hidden="true">
                <CheckIcon size={14} />
              </span>
              <span>
                <span className={styles.rowLabel}>{t(`pro.compare.rows.${row}`)}</span>
                <span className={styles.rowValue}>{rowValue(t, row, plan, tier, snapAvailable)}</span>
              </span>
            </li>
          ))}
        </ul>

        {requestable ? (
          <ButtonLink
            to={
              checkoutEnabled
                ? paths.checkout(lang, `${plan}${billing === 'monthly' ? 'Monthly' : 'Yearly'}`)
                : `${paths.account(lang)}?tab=plan&plan=${plan}`
            }
            variant={plan === 'premium' ? 'dark' : 'primary'}
            size="lg"
            block
            data-cy={`pro-request-${plan}`}
          >
            {checkoutEnabled ? t('pro.subscribePlan', { plan: name }) : t('pro.requestPlan', { plan: name })}
          </ButtonLink>
        ) : null}
      </section>
    </li>
  );
}

/** Monthly | Yearly. A group of two toggle buttons (aria-pressed), with the yearly saving read from the plans. */
function BillingToggle({ billing, onChange, savePercent }: { billing: Billing; onChange: (billing: Billing) => void; savePercent: number | undefined }) {
  const { t } = useTranslation();
  return (
    <div role="group" aria-label={t('pro.billing.label')} className={styles.toggle} data-cy="pro-billing">
      <button type="button" className={styles.toggleButton} aria-pressed={billing === 'monthly'} onClick={() => { onChange('monthly'); }} data-cy="pro-billing-monthly">
        {t('pro.billing.monthly')}
      </button>
      <button type="button" className={styles.toggleButton} aria-pressed={billing === 'yearly'} onClick={() => { onChange('yearly'); }} data-cy="pro-billing-yearly">
        {t('pro.billing.yearly')}
        {savePercent ? <span className={styles.save}>{t('pro.billing.save', { percent: savePercent })}</span> : null}
      </button>
    </div>
  );
}

/** Every row against every plan, numbers straight from GET /plans. */
function ComparisonTable({ limits, snapAvailable, currentPlan }: { limits: PlanLimits; snapAvailable: boolean; currentPlan: Plan | null }) {
  const { t } = useTranslation();
  return (
    <>
    <div className={styles.tableWrap} data-cy="pro-compare">
      <table className={styles.table}>
        <caption className={styles.caption}>{t('pro.compare.caption')}</caption>
        <thead>
          <tr>
            <th scope="col" className={styles.thFeature}>
              {t('pro.compare.feature')}
            </th>
            {PLANS.map((plan) => (
              <th key={plan} scope="col" className={cx(styles.thPlan, currentPlan === plan && styles.thCurrent)} data-cy={`pro-compare-head-${plan}`}>
                {t(`pro.compare.planName.${plan}`)}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {ROWS.map((row) => (
            <tr key={row} data-cy={`pro-compare-row-${row}`}>
              <th scope="row" className={styles.rowHead}>
                {t(`pro.compare.rows.${row}`)}
                {ROW_ARTICLES[row] ? (
                  <BlogLink
                    article={ROW_ARTICLES[row]}
                    textKey="blogLinks.learnMore"
                    context={t(`pro.compare.rows.${row}`)}
                    className={styles.learnMore}
                    data-cy={`pro-compare-${row}-blog-link`}
                  />
                ) : null}
              </th>
              {PLANS.map((plan) => (
                <td key={plan} className={cx(styles.cell, currentPlan === plan && styles.cellCurrent)} data-cy={`pro-compare-${row}-${plan}`}>
                  {rowValue(t, row, plan, limitsOf(limits, plan), snapAvailable)}
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
    <BlogLink article={BLOG_ARTICLE.restaurantKitchens} textKey="blogLinks.proCompany" data-cy="pro-company-blog-link" />
    </>
  );
}

function limitsOf(limits: PlanLimits, plan: Plan): TierLimits {
  return limits[plan];
}

/** What each plan includes, side by side. Payments are not live yet: an admin upgrades accounts by hand. */
export function ProPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const user = useCurrentUser();
  const [searchParams] = useSearchParams();
  const phone = useIsPhone();
  const [billing, setBilling] = useState<Billing>('monthly');
  const [pickedPlan, setPickedPlan] = useState<Plan | null>(null);
  const prices = usePlanPrices();
  const { rate: vatRate, checkoutEnabled } = usePlanVat();
  // The numbers come from GET /plans; until they arrive the three plan cards are skeletons, never "0 spins".
  const limits = usePlanLimitsOrUndefined();
  const snapAvailable = useSnapFridgeAvailable();
  // Display only: which message to show. What a plan allows always comes from capabilities.
  const isPremium = user?.roleLevel === RoleLevel.premium;
  const isStaff = user?.roleLevel === RoleLevel.admin || user?.roleLevel === RoleLevel.superAdmin;
  const isPro = user?.roleLevel === RoleLevel.pro || isPremium || isStaff;
  const currentPlan: Plan | null = user === null || isStaff ? null : isPremium ? 'premium' : isPro ? 'pro' : 'free';
  const wanted = toPlan(searchParams.get('plan'));
  // A plan the user already has (or is above) is not "suggested".
  const highlighted: Plan | null = wanted !== null && wanted !== currentPlan && !(wanted === 'pro' && currentPlan === 'premium') ? wanted : null;

  const activePlan: Plan = pickedPlan ?? highlighted ?? currentPlan ?? 'pro';
  const requestableFor = (plan: Plan) =>
    signedIn && !isStaff && plan !== 'free' && currentPlan !== plan && !(plan === 'pro' && currentPlan === 'premium');
  const card = (plan: Plan, tiers: PlanLimits, full: boolean) => (
    <PlanCard
      key={plan}
      plan={plan}
      tier={limitsOf(tiers, plan)}
      prices={prices}
      snapAvailable={snapAvailable}
      billing={billing}
      full={full}
      current={currentPlan === plan}
      highlighted={highlighted === plan}
      requestable={requestableFor(plan)}
      checkoutEnabled={checkoutEnabled}
      vatRate={vatRate}
    />
  );

  return (
    <article className={styles.page} aria-labelledby="pro-title" data-cy="pro-page">
      {/* The canonical is always the plain /pro: a gate visit (?gate=&next=&plan=) is the same page. */}
      <SeoHead title={t('seo.pro.title')} description={t('seo.pro.description')} path="/pro" language={lang} basicGraph />
      <header className={styles.hero}>
        <p className={styles.eyebrow}>{t('pro.eyebrow')}</p>
        <h1 id="pro-title" className={styles.title} data-cy="pro-title">
          {t('pro.title')}
        </h1>
        <p className={styles.lead}>{t('pro.lead')}</p>
      </header>

      {/* After the page title, so the heading order is h1 then h2. */}
      {signedIn ? null : <ProGateBanner />}

      <BillingToggle billing={billing} onChange={setBilling} savePercent={prices?.savePercent} />

      {limits ? (
        phone ? (
          <Tabs
            label={t('pro.tabs.label')}
            value={activePlan}
            onChange={setPickedPlan}
            items={PLANS.map((plan) => ({
              id: plan,
              label: t(`pro.compare.planName.${plan}`),
              content: <ul className={styles.plans} data-cy="pro-plans">{card(plan, limits, true)}</ul>,
            }))}
            data-cy="pro-tabs"
          />
        ) : (
          <>
            <ul className={styles.plans} data-cy="pro-plans">
              {PLANS.map((plan) => card(plan, limits, false))}
            </ul>
            <ComparisonTable limits={limits} snapAvailable={snapAvailable} currentPlan={currentPlan} />
          </>
        )
      ) : (
        <SkeletonGroup label={t('common.loading')} className={styles.plans} data-cy="pro-plans-loading">
          <Skeleton shape="block" width="full" />
          <Skeleton shape="block" width="full" />
          <Skeleton shape="block" width="full" />
        </SkeletonGroup>
      )}
      <p className={styles.vatNote} data-cy="pro-vat-note">
        {vatRate === undefined ? t('plans.vatNoteShort') : t('plans.vatNote', { rate: vatRate })}
      </p>
      <p className={styles.vatNote} data-cy="pro-snap-link-note">
        <Link to={paths.snapMyFridge(lang)} className={styles.snapLink} data-cy="pro-snap-link">
          {t('pro.snapLink')}
        </Link>
      </p>
      {snapAvailable ? null : (
        <p className={styles.vatNote} data-cy="pro-premium-soon">
          {t('pro.snapSoon')}
        </p>
      )}

      <section className={styles.status} aria-labelledby="pro-status-title" data-cy="pro-status">
        {isPro ? (
          <>
            <h2 id="pro-status-title" className={styles.h2} data-cy="pro-status-title">
              {isPremium ? t('pro.youArePremium') : t('pro.youArePro')}
            </h2>
            <p className={styles.statusBody}>
              {isStaff
                ? t('pro.staff')
                : user.proExpiresAt
                  ? t('pro.until', { date: formatDate(lang, user.proExpiresAt) })
                  : t('pro.noEnd')}
            </p>
            <ButtonLink to={paths.search(lang)} variant="primary" size="lg" data-cy="pro-search">
              {t('pro.trySearch')}
            </ButtonLink>
          </>
        ) : (
          <>
            <h2 id="pro-status-title" className={styles.h2} data-cy="pro-status-title">
              {t('pro.soonTitle')}
            </h2>
            <p className={styles.statusBody} data-cy="pro-coming-soon">
              {t('pro.comingSoon')}
            </p>
            {signedIn ? null : (
              <div className={styles.actions}>
                <ButtonLink to={paths.signup(lang)} variant="primary" size="lg" data-cy="pro-signup">
                  {t('gate.createAccount')}
                </ButtonLink>
                <ButtonLink to={paths.login(lang)} variant="outline" size="lg" data-cy="pro-login">
                  {t('nav.login')}
                </ButtonLink>
              </div>
            )}
          </>
        )}
      </section>
    </article>
  );
}
