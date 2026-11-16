import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { tierParams, usePlanLimits } from '../../../lib/planLimits';
import { Button } from '../../../ui/Button/Button';
import { ButtonLink } from '../../../ui/Button/ButtonLink';
import { BookIcon, PlusIcon } from '../../../ui/Icon/icons';
import { LockedFeature } from '../../../ui/LockedFeature/LockedFeature';
import { RecipeCardSkeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useCapabilities } from '../../auth/session';
import { useMyCookbooks } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { CookbookCard } from './CookbookCard';
import { CookbookCreateModal } from './CookbookCreateModal';

/** My Kitchen, Cookbooks tab: the user's cookbooks (Pro and above, up to the plan's limit). Free sees what Pro adds. */
export function CookbooksTab() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { canUseCookbooks } = useCapabilities();
  const limits = usePlanLimits();
  const query = useMyCookbooks(canUseCookbooks);
  const [creating, setCreating] = useState(false);

  if (!canUseCookbooks) {
    return (
      <div className={styles.stack}>
        <LockedFeature
          icon={<BookIcon size={22} />}
          title={t('kitchen.cookbooks.lockedTitle')}
          body={t('kitchen.cookbooks.lockedBody', tierParams(limits.pro))}
          actions={
            <ButtonLink to={paths.pro(lang)} variant="primary" size="lg" data-cy="kitchen-cookbooks-locked-pro">
              {t('upsell.cta')}
            </ButtonLink>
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

      {atLimit ? (
        <p className={styles.banner} data-cy="kitchen-cookbooks-limit">
          {t('kitchen.cookbooks.limitFull', { limit: data.limit })}{' '}
          <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="kitchen-cookbooks-limit-pro">
            {t('dashboard.limitCta')}
          </Link>
        </p>
      ) : null}

      {data.hiddenCount > 0 ? (
        <p className={styles.banner} role="status" data-cy="kitchen-cookbooks-hidden-banner">
          {t('kitchen.cookbooks.hiddenBanner', { count: data.hiddenCount })}{' '}
          <Link to={paths.pro(lang)} className={styles.bannerLink} data-cy="kitchen-cookbooks-hidden-banner-upgrade">
            {t('dashboard.limitCta')}
          </Link>
        </p>
      ) : null}

      {data.cookbooks.length === 0 ? (
        <p className={styles.lead} data-cy="kitchen-cookbooks-empty">
          {t('kitchen.cookbooks.empty')}
        </p>
      ) : (
        <ul className={styles.grid} data-cy="kitchen-cookbooks-list">
          {data.cookbooks.map((book) => (
            <li key={book.id} className={styles.item}>
              <CookbookCard book={book} />
            </li>
          ))}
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
