import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../../blog/articles';
import { BlogLink } from '../../blog/BlogLink';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { firstPlanWith, usePlanLimitsOrUndefined } from '../../../lib/planLimits';
import { Button } from '../../../ui/Button/Button';
import { PlusIcon } from '../../../ui/Icon/icons';
import { LockedFeature } from '../../../ui/LockedFeature/LockedFeature';
import { RecipeCardSkeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useCapabilities } from '../../auth/session';
import dashboardStyles from '../../dashboard/Dashboard.module.css';
import { useMyMenus } from '../kitchenData';
import { UpsellCta, UpsellPrompt } from '../../pro/UpsellPrompt';
import { TicketRail } from '../../spin/TicketRail';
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
  const { canBuildMenus } = useCapabilities();
  const offer = firstPlanWith(usePlanLimitsOrUndefined(), 'customMenus');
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
  const savedAtLimit = savedLimit !== null && savedLimit > 0 && data.savedMenuCount >= savedLimit;
  const customLimit = data.customMenuLimit;
  const customAtLimit = customLimit !== null && customLimit > 0 && data.customMenuCount >= customLimit;

  return (
    <section className={styles.stack} aria-labelledby={data.menus.length === 0 ? 'dashboard-menus-title' : 'kitchen-menus-rail-title'} data-cy="dashboard-menus">
      <div className={styles.toolbar}>
        <div className={styles.toolbarText}>
          {data.menus.length === 0 ? (
            <h2 id="dashboard-menus-title" className={styles.h2}>
              {t('dashboard.menusTitle')}
            </h2>
          ) : null}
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
          body={offer ? t('kitchen.menus.lockedBody', { plan: t(`upsell.planName.${offer.plan}`), customMenus: offer.value }) : ''}
          actions={
            <>
              <UpsellCta showPrice plan={offer?.plan ?? 'pro'} data-cy="kitchen-menus-locked-pro" />
              <BlogLink article={BLOG_ARTICLE.threeCourseMenus} textKey="blogLinks.menusWork" data-cy="kitchen-menus-locked-blog-link" />
            </>
          }
          data-cy="kitchen-menus-locked"
        />
      )}

      {canBuildMenus && customAtLimit ? (
        <UpsellPrompt message={t('kitchen.menus.limitFull', { limit: customLimit })} data-cy="kitchen-menus-limit" ctaDataCy="kitchen-menus-limit-pro" />
      ) : null}

      {savedAtLimit ? (
        <UpsellPrompt message={t('dashboard.limitFullMenus', { limit: savedLimit })} data-cy="dashboard-menus-limit" ctaDataCy="dashboard-menus-limit-pro" />
      ) : null}

      {data.hiddenCustomMenuCount > 0 ? (
        <UpsellPrompt
          message={t('kitchen.menus.hiddenBanner', { count: data.hiddenCustomMenuCount })}
          role="status"
          data-cy="kitchen-menus-hidden-banner"
          ctaDataCy="kitchen-menus-hidden-banner-upgrade"
        />
      ) : null}

      {data.menus.length === 0 ? (
        <p className={styles.lead} data-cy="dashboard-menus-empty">
          {t('dashboard.menusEmpty')}
        </p>
      ) : (
        <TicketRail
          phase="idle"
          headingId="kitchen-menus-rail-title"
          title={t('dashboard.menusTitle')}
          printingTitle=""
          count={data.menus.length}
          headingDataCy="kitchen-menus-rail-heading"
          gridDataCy="kitchen-menus-list"
          data-cy="kitchen-menus-rail"
        >
          {data.menus.map((menu, index) => (
            <KitchenMenuCard key={`${menu.kind}:${menu.id}`} menu={menu} index={index + 1} inList actions={<MenuActions menu={menu} />} />
          ))}
        </TicketRail>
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
