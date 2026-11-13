import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import { RoleLevel } from '../../api/generated/model/roleLevel';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { usePlanPrices, useSnapFridgeAvailable } from '../../lib/usePlanPrices';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CheckCircleIcon } from '../../ui/Icon/icons';
import { formatDate } from '../../ui/format';
import { useCapabilities, useCurrentUser } from '../auth/session';
import styles from './Pro.module.css';

const BENEFITS = ['spinRecipes', 'saveRecipes', 'saveMenus', 'print', 'search', 'web', 'snap'] as const;
const PREMIUM_BENEFITS = ['everythingPro', 'snapUnlimited'] as const;

/** What FridgeFork Pro adds. Payments are not live yet: an admin upgrades accounts by hand. */
export function ProPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const user = useCurrentUser();
  const { canSearchCatalogue } = useCapabilities();
  const prices = usePlanPrices();
  const snapAvailable = useSnapFridgeAvailable();
  const isPremium = user?.roleLevel === RoleLevel.premium;
  const isStaff = user?.roleLevel === RoleLevel.admin || user?.roleLevel === RoleLevel.superAdmin;

  return (
    <article className={styles.page} aria-labelledby="pro-title" data-cy="pro-page">
      <header className={styles.hero}>
        <p className={styles.eyebrow}>{t('pro.eyebrow')}</p>
        <h1 id="pro-title" className={styles.title} data-cy="pro-title">
          {t('pro.title')}
        </h1>
        <p className={styles.lead}>{t('pro.lead')}</p>
        <p className={styles.price} data-cy="pro-price">
          <span className={styles.priceAmount}>{t('pro.price')}</span>
        </p>
        {prices ? (
          <ul className={styles.prices} data-cy="pro-prices">
            <li data-cy="pro-price-monthly">{t('pro.priceMonthly', { price: prices.monthly })}</li>
            <li data-cy="pro-price-yearly">
              {t('pro.priceYearly', { price: prices.yearlyPerMonth, percent: prices.savePercent })}
            </li>
          </ul>
        ) : null}
      </header>

      <section className={styles.card} aria-labelledby="pro-benefits-title" data-cy="pro-benefits">
        <h2 id="pro-benefits-title" className={styles.h2}>
          {t('pro.benefitsTitle')}
        </h2>
        <ul className={styles.benefits}>
          {BENEFITS.map((benefit) => (
            <li key={benefit} className={styles.benefit} data-cy={`pro-benefit-${benefit}`}>
              <CheckCircleIcon size={22} className={styles.check} />
              <span>{t(benefit === 'snap' && snapAvailable ? 'pro.benefit.snapLive' : `pro.benefit.${benefit}`)}</span>
            </li>
          ))}
        </ul>
        <p className={styles.free}>{t('pro.freeNote')}</p>
      </section>

      <section className={styles.card} aria-labelledby="pro-premium-title" data-cy="pro-premium">
        <h2 id="pro-premium-title" className={styles.h2}>
          {t('pro.premiumTitle')}
        </h2>
        <p className={styles.free}>{t('pro.premiumLead')}</p>
        {prices?.premium ? (
          <ul className={styles.prices} data-cy="pro-premium-prices">
            <li data-cy="pro-premium-price-monthly">{t('pro.priceMonthly', { price: prices.premium.monthly })}</li>
            <li data-cy="pro-premium-price-yearly">
              {t('pro.priceYearly', { price: prices.premium.yearlyPerMonth, percent: prices.premium.savePercent })}
            </li>
          </ul>
        ) : null}
        <ul className={styles.benefits}>
          {PREMIUM_BENEFITS.map((benefit) => (
            <li key={benefit} className={styles.benefit} data-cy={`pro-premium-benefit-${benefit}`}>
              <CheckCircleIcon size={22} className={styles.check} />
              <span>{t(`pro.premiumBenefit.${benefit}`)}</span>
            </li>
          ))}
        </ul>
        {snapAvailable ? null : (
          <p className={styles.free} data-cy="pro-premium-soon">
            {t('pro.snapSoon')}
          </p>
        )}
      </section>

      <section className={styles.status} aria-labelledby="pro-status-title" data-cy="pro-status">
        {canSearchCatalogue ? (
          <>
            <h2 id="pro-status-title" className={styles.h2} data-cy="pro-status-title">
              {isPremium ? t('pro.youArePremium') : t('pro.youArePro')}
            </h2>
            <p className={styles.statusBody}>
              {isStaff
                ? t('pro.staff')
                : user?.proExpiresAt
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
            {signedIn ? (
              <div className={styles.actions}>
                <ButtonLink to={`${paths.account(lang)}?tab=plan`} variant="primary" size="lg" data-cy="pro-request">
                  {t('pro.requestCta')}
                </ButtonLink>
              </div>
            ) : (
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
