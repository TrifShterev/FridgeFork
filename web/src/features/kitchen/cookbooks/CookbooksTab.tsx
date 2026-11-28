import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../../blog/articles';
import { BlogLink } from '../../blog/BlogLink';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { firstPlanWith, usePlanLimitsOrUndefined } from '../../../lib/planLimits';
import { Button } from '../../../ui/Button/Button';
import { BookIcon, PlusIcon } from '../../../ui/Icon/icons';
import { LockedFeature } from '../../../ui/LockedFeature/LockedFeature';
import { RecipeCardSkeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useCapabilities } from '../../auth/session';
import { useMyCookbooks } from '../kitchenData';
import { UpsellCta, UpsellPrompt } from '../../pro/UpsellPrompt';
import styles from '../Kitchen.module.css';
import cookbookStyles from './Cookbooks.module.css';
import { CookbookCard } from './CookbookCard';
import { CookbookCreateModal } from './CookbookCreateModal';

/** My Kitchen, Cookbooks tab: the user's cookbooks (Pro and above, up to the plan's limit). Free sees what Pro adds. */
export function CookbooksTab() {
  const { t } = useTranslation();
  const { canUseCookbooks } = useCapabilities();
  const offer = firstPlanWith(usePlanLimitsOrUndefined(), 'cookbooks');
  const query = useMyCookbooks(canUseCookbooks);
  const [creating, setCreating] = useState(false);

  if (!canUseCookbooks) {
    return (
      <div className={styles.stack}>
        <LockedFeature
          icon={<BookIcon size={22} />}
          title={t('kitchen.cookbooks.lockedTitle')}
          body={offer ? t('kitchen.cookbooks.lockedBody', { plan: t(`upsell.planName.${offer.plan}`), cookbooks: offer.value }) : ''}
          actions={
            <>
              <UpsellCta showPrice plan={offer?.plan ?? 'pro'} data-cy="kitchen-cookbooks-locked-pro" />
              <BlogLink article={BLOG_ARTICLE.organizeRecipes} textKey="blogLinks.cookbookIdeas" data-cy="kitchen-cookbooks-locked-blog-link" />
            </>
          }
          data-cy="kitchen-cookbooks-locked"
        />
      </div>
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
  if (!query.data) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.grid} data-cy="kitchen-cookbooks-loading">
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
        <RecipeCardSkeleton />
      </SkeletonGroup>
    );
  }

  const data = query.data;
  const atLimit = data.limit !== null && data.count >= data.limit;

  return (
    <section className={styles.stack} aria-labelledby="kitchen-cookbooks-title" data-cy="kitchen-cookbooks">
      <div className={styles.toolbar}>
        <div className={styles.toolbarText}>
          <h2 id="kitchen-cookbooks-title" className={styles.h2}>
            {t('kitchen.cookbooks.title')}
          </h2>
          <p className={styles.muted} data-cy="kitchen-cookbooks-count">
            {data.limit === null
              ? t('kitchen.cookbooks.count', { count: data.count })
              : t('kitchen.cookbooks.countLimit', { count: data.count, limit: data.limit })}
          </p>
        </div>
        <Button
          variant="primary"
          size="lg"
          iconStart={<PlusIcon />}
          disabled={atLimit}
          onClick={() => {
            setCreating(true);
          }}
          data-cy="kitchen-cookbook-create"
        >
          {t('kitchen.cookbooks.create')}
        </Button>
      </div>

      {data.hiddenCount > 0 ? (
        <UpsellPrompt
          message={t('kitchen.cookbooks.hiddenBanner', { count: data.hiddenCount })}
          role="status"
          data-cy="kitchen-cookbooks-hidden-banner"
          ctaDataCy="kitchen-cookbooks-hidden-banner-upgrade"
        />
      ) : null}

      {data.cookbooks.length === 0 ? (
        <>
          <p className={styles.lead} data-cy="kitchen-cookbooks-empty">
            {t('kitchen.cookbooks.empty')}
          </p>
          <BlogLink article={BLOG_ARTICLE.organizeRecipes} textKey="blogLinks.cookbookIdeas" data-cy="kitchen-cookbooks-empty-blog-link" />
        </>
      ) : (
        <ul className={cookbookStyles.grid} data-cy="kitchen-cookbooks-list">
          {data.cookbooks.map((book, index) => (
            <li key={book.id} className={cookbookStyles.item}>
              <CookbookCard book={book} tone={index % 2 === 0 ? 'rose' : 'peach'} />
            </li>
          ))}
          {atLimit ? (
            <li className={cookbookStyles.item}>
              <div className={cookbookStyles.upsell} data-cy="kitchen-cookbooks-limit">
                <BookIcon size={26} />
                <p className={cookbookStyles.upsellTitle}>{t('kitchen.cookbooks.upsellTitle')}</p>
                <p className={cookbookStyles.upsellBody}>{t('kitchen.cookbooks.limitFull', { limit: data.limit })}</p>
                <UpsellCta size="md" data-cy="kitchen-cookbooks-limit-pro" />
              </div>
            </li>
          ) : null}
        </ul>
      )}

      {creating ? (
        <CookbookCreateModal
          onClose={() => {
            setCreating(false);
          }}
        />
      ) : null}
    </section>
  );
}
