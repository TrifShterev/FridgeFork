import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { useLanguage } from '../../i18n/useLanguage';
import { daysFromToday, parseIsoDate } from '../../lib/dates';
import { Card } from '../../ui/Card/Card';
import { CategoryTile } from '../../ui/CategoryTile/CategoryTile';
import { cx } from '../../ui/cx';
import styles from './UseFirstPanel.module.css';
import type { FridgeItem } from './fridgeStore';
import { useFridge } from './useFridge';

/** How many products the panel lists. */
const SHOWN = 3;
/** Within this many days the date is a weekday name ("Sun"); after that a day and month ("24 Nov"). */
const WEEKDAY_DAYS = 6;
/** A product that expires within this many days gets the "food that needs using" link. */
const SOON_DAYS = 2;

function byExpiry(a: FridgeItem, b: FridgeItem): number {
  return (a.expiresOn ?? '').localeCompare(b.expiresOn ?? '');
}

/** "Use these first": the three soonest best-before dates, with relative dates. Accounts only, because guests have no expiry dates. */
export function UseFirstPanel() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { items, isAccount } = useFridge();
  const soonest = items
    .filter((item) => item.expiresOn !== undefined)
    .toSorted(byExpiry)
    .slice(0, SHOWN);

  const dayCounts = soonest.flatMap((item) => (item.expiresOn ? [daysFromToday(item.expiresOn)] : []));
  const anyExpired = dayCounts.some((days) => days !== null && days < 0);
  const anySoon = dayCounts.some((days) => days !== null && days >= 0 && days <= SOON_DAYS);

  const when = (iso: string): string => {
    const days = daysFromToday(iso);
    const date = parseIsoDate(iso);
    if (days === null || date === null) return '';
    if (days < 0) return t('fridge.useFirst.expired');
    if (days === 0) return t('fridge.useFirst.today');
    if (days === 1) return t('fridge.useFirst.tomorrow');
    return new Intl.DateTimeFormat(lang, days <= WEEKDAY_DAYS ? { weekday: 'short' } : { day: 'numeric', month: 'short' }).format(date);
  };

  return (
    <Card as="section" className={styles.panel} aria-labelledby="fridge-use-first-title" data-cy="fridge-use-first">
      <h2 id="fridge-use-first-title" className={styles.title}>
        {t('fridge.useFirst.title')}
      </h2>
      {soonest.length === 0 ? (
        <p className={styles.empty} data-cy="fridge-use-first-empty">
          {isAccount ? t('fridge.useFirst.empty') : t('fridge.useFirst.guest')}
        </p>
      ) : (
        <ul className={styles.rows}>
          {soonest.map((item) => {
            const days = item.expiresOn ? daysFromToday(item.expiresOn) : null;
            return (
              <li key={item.productId} className={styles.row} data-cy="fridge-use-first-item">
                <CategoryTile category={item.category} size="sm" />
                <span className={styles.name}>{item.name}</span>
                <span className={cx(styles.when, days !== null && days <= 1 && styles.urgent)}>
                  {item.expiresOn ? when(item.expiresOn) : ''}
                </span>
              </li>
            );
          })}
        </ul>
      )}
      {anyExpired ? (
        <BlogLink article={BLOG_ARTICLE.stopWasting} textKey="blogLinks.wasteLess" data-cy="fridge-use-first-blog-waste" />
      ) : anySoon ? (
        <BlogLink article={BLOG_ARTICLE.useItUp} textKey="blogLinks.useUpIdeas" data-cy="fridge-use-first-blog-use-up" />
      ) : isAccount ? (
        <BlogLink article={BLOG_ARTICLE.organizeFridge} textKey="blogLinks.keepFresh" data-cy="fridge-use-first-blog-fresh" />
      ) : null}
    </Card>
  );
}
