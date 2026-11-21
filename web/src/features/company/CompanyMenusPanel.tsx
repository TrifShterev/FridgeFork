import { useTranslation } from 'react-i18next';
import { useListCompanyUserMenus } from '../../api/generated/endpoints/company/company';
import { KitchenMenuKind } from '../../api/generated/model/kitchenMenuKind';
import { QueryErrorView } from '../../app/QueryErrorView';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { KitchenMenuCard } from '../kitchen/menus/KitchenMenuCard';
import styles from './Company.module.css';

export interface CompanyMenusPanelProps {
  userId: string;
}

/** The member's saved and custom menus, read-only. */
export function CompanyMenusPanel({ userId }: CompanyMenusPanelProps) {
  const { t } = useTranslation();
  const query = useListCompanyUserMenus(userId, { query: { staleTime: 15_000 } });

  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} data-cy="company-menus-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (query.isError) {
    return (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }

  const { menus } = query.data;
  if (menus.length === 0) {
    return (
      <p className={styles.hint} data-cy="company-menus-empty">
        {t('company.menus.empty')}
      </p>
    );
  }
  const custom = menus.filter((menu) => menu.kind === KitchenMenuKind.custom);
  const saved = menus.filter((menu) => menu.kind !== KitchenMenuKind.custom);

  return (
    <div className={styles.cardColumn} data-cy="company-menus">
      {custom.length > 0 ? (
        <section aria-labelledby="company-menus-custom-title" data-cy="company-menus-custom">
          <h2 id="company-menus-custom-title" className={styles.cardTitle}>
            {t('company.menus.custom')}
          </h2>
          <ul className={styles.menuGrid}>
            {custom.map((menu) => (
              <li key={menu.id}>
                <KitchenMenuCard menu={menu} hideAddToList />
              </li>
            ))}
          </ul>
        </section>
      ) : null}
      {saved.length > 0 ? (
        <section aria-labelledby="company-menus-saved-title" data-cy="company-menus-saved">
          <h2 id="company-menus-saved-title" className={styles.cardTitle}>
            {t('company.menus.saved')}
          </h2>
          <ul className={styles.menuGrid}>
            {saved.map((menu) => (
              <li key={menu.id}>
                <KitchenMenuCard menu={menu} hideAddToList />
              </li>
            ))}
          </ul>
        </section>
      ) : null}
    </div>
  );
}
