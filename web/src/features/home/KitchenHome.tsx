import { useTranslation } from 'react-i18next';
import { NoIndexHead } from '../../seo/SeoHead';
import { useIsPhone } from '../../ui/useIsPhone';
import { useCurrentUserState } from '../auth/session';
import { HomeCards } from './HomeCards';
import { HomeMobile } from './HomeMobile';
import { HomeSpin } from './HomeSpin';
import { useDayPart } from './useDayPart';
import { KitchenSkeleton } from './KitchenSkeleton';
import styles from './KitchenHome.module.css';

/**
 * Kitchen Home: what signed-in users see at `/:lang`; it is never indexed. Desktop: the spin hero with its rail, then four
 * cards (fridge, planner, shopping list, My Kitchen) that load one by one. Phone: a greeting, the bell card, two stat
 * tiles, tonight's dinner and the My Kitchen links.
 */
export function KitchenHome() {
  const { t } = useTranslation();
  const { user, failed } = useCurrentUserState();
  const phone = useIsPhone();
  const part = useDayPart();

  if (user === null && !failed) return <KitchenSkeleton />;

  const display = user?.displayName?.trim() ?? '';
  const first = (display !== '' ? display : (user?.email.split('@')[0] ?? '')).split(/\s+/)[0] ?? '';

  return (
    <div className={styles.page} data-cy="home-page">
      <NoIndexHead />
      <header className={styles.head}>
        <h1 className={styles.title} data-cy="home-title">
          {phone
            ? first === ''
              ? t(`kitchenHome.greeting.${part}NoName`)
              : t(`kitchenHome.greeting.${part}`, { name: first })
            : first === ''
              ? t('kitchenHome.titleNoName')
              : t('kitchenHome.title', { name: first })}
        </h1>
        <p className={styles.lead}>{t('kitchenHome.lead')}</p>
      </header>
      {phone ? (
        <HomeMobile />
      ) : (
        <>
          <HomeSpin />
          <HomeCards />
        </>
      )}
    </div>
  );
}
