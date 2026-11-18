import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { tierParams, usePlanLimits } from '../../../lib/planLimits';
import { Button } from '../../../ui/Button/Button';
import { ButtonLink } from '../../../ui/Button/ButtonLink';
import { PlusIcon } from '../../../ui/Icon/icons';
import { LockedFeature } from '../../../ui/LockedFeature/LockedFeature';
import { RecipeCardSkeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useCapabilities } from '../../auth/session';
import dashboardStyles from '../../dashboard/Dashboard.module.css';
import { useMyMenus } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { KitchenMenuCard } from './KitchenMenuCard';
import { MenuActions } from './MenuActions';
import { MenuEditorModal } from './MenuEditorModal';

/**
 * My Kitchen, Menus tab: the saved (generated) menus and the user's own menus in one grid. Pro and above build their
 * own menus up to the plan's limit; on Free the create button is replaced by what Pro adds, and saved menus stay listed.
 */
export function MenusTab() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canBuildMenus } = useCapabilities();
  const limits = usePlanLimits();
  const query = useMyMenus(true);
  const [creating, setCreating] = useState(false);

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
  if (!query.data) {
    return (
      <SkeletonGroup label={t('common.loading')} className={dashboardStyles.grid} data-cy="kitchen-menus-loading">
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
      </SkeletonGroup>
    );
  }

  const data = query.data;
  const savedLimit = data.savedMenuLimit;
  const savedAtLimit = savedLimit !== null && data.savedMenuCount >= savedLimit;
  const customLimit = data.customMenuLimit;
  const customAtLimit = customLimit !== null && data.customMenuCount >= customLimit;

  return (
    <section className={styles.stack} aria-labelledby="dashboard-menus-title" data-cy="dashboard-menus">
      <div className={styles.toolbar}>
        <div className={styles.toolbarText}>
          <h2 id="dashboard-menus-title" className={styles.h2}>
            {t('dashboard.menusTitle')}
          </h2>
          <p className={styles.muted} data-cy="dashboard-menus-count">
            {savedLimit === null
              ? t('dashboard.menusCount', { count: data.savedMenuCount })
              : t('dashboard.menusCountLimit', { count: data.savedMenuCount, limit: savedLimit })}
          </p>
          {canBuildMenus ? (
            <p className={styles.muted} data-cy="kitchen-menus-custom-count">
              {customLimit === null
                ? t('kitchen.menus.customCount', { count: data.customMenuCount })
                : t('kitchen.menus.customCountLimit', { count: data.customMenuCount, limit: customLimit })}
            </p>
          ) : null}
        </div>
        {canBuildMenus ? (
          <Button
            variant="primary"
            size="lg"
            iconStart={<PlusIcon />}
            disabled={customAtLimit}
            onClick={() => {
              setCreating(true);
            }}
            data-cy="kitchen-menu-create"
          >
            {t('kitchen.menus.create')}
          </Button>
        ) : null}
      </div>

      {canBuildMenus ? null : (
        <LockedFeature
          icon={<PlusIcon size={22} />}
          title={t('kitchen.menus.lockedTitle')}
          body={t('kitchen.menus.lockedBody', tierParams(limits.pro))}
          actions={
            <ButtonLink to={paths.pro(lang)} variant="primary" size="lg" data-cy="kitchen-menus-locked-pro">
              {t('upsell.cta')}
            </ButtonLink>
          }
          data-cy="kitchen-menus-locked"
        />
      )}

      {canBuildMenus && customAtLimit ? (
        <p className={styles.banner} data-cy="kitchen-menus-limit">
          {t('kitchen.menus.limitFull', { limit: customLimit })}{' '}
          <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="kitchen-menus-limit-pro">
            {t('dashboard.limitCta')}
          </Link>
        </p>
      ) : null}

      {savedAtLimit ? (
        <p className={styles.banner} data-cy="dashboard-menus-limit">
          {t('dashboard.limitFullMenus', { limit: savedLimit })}{' '}
          <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="dashboard-menus-limit-pro">
            {t('dashboard.limitCta')}
          </Link>
        </p>
      ) : null}

      {data.hiddenCustomMenuCount > 0 ? (
        <p className={styles.banner} role="status" data-cy="kitchen-menus-hidden-banner">
          {t('kitchen.menus.hiddenBanner', { count: data.hiddenCustomMenuCount })}{' '}
          <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="kitchen-menus-hidden-banner-upgrade">
            {t('dashboard.limitCta')}
          </Link>
        </p>
      ) : null}

      {data.menus.length === 0 ? (
        <p className={styles.lead} data-cy="dashboard-menus-empty">
          {t('dashboard.menusEmpty')}
        </p>
      ) : (
        <ul className={styles.grid} data-cy="kitchen-menus-list">
          {data.menus.map((menu) => (
            <li key={`${menu.kind}:${menu.id}`} className={styles.item}>
              <KitchenMenuCard menu={menu} actions={<MenuActions menu={menu} />} />
            </li>
          ))}
        </ul>
      )}

      {creating ? (
        <MenuEditorModal
          onClose={() => {
            setCreating(false);
          }}
        />
      ) : null}
    </section>
  );
}
