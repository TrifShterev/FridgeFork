import { lazy, Suspense } from 'react';
import { useTranslation } from 'react-i18next';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { usePlanLimitsOrUndefined } from '../../lib/planLimits';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { LockIcon } from '../../ui/Icon/icons';
import { LockedFeature } from '../../ui/LockedFeature/LockedFeature';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useCapabilities, useCurrentUser } from '../auth/session';
import styles from './SnapCapture.module.css';
import { SnapBeta } from './SnapBeta';
import { SnapLoadBoundary } from './SnapLoadBoundary';

// The photo flow (capture, review, image resizing) loads only for people whose plan includes it.
const SnapFlow = lazy(() => import('./SnapFlow').then((module) => ({ default: module.SnapFlow })));

function SnapCardSkeleton() {
  const { t } = useTranslation();
  return (
    <SkeletonGroup label={t('common.loading')} className={styles.card} data-cy="snap-loading">
      <Skeleton shape="heading" width="md" />
      <Skeleton shape="block" />
    </SkeletonGroup>
  );
}

/**
 * SnapMyFridge on the fridge page. Everyone sees it: a locked invitation below the plan that includes it, the
 * photo flow (tips, privacy notice, capture, review) above. Gated by `canSnapFridge` only, never by role.
 */
export function SnapFridgeCard() {
  const { t } = useTranslation();
  const lang = useLanguage();
  // undefined until GET /plans answers (or if it fails): the copy then leaves the number out.
  const photos = usePlanLimitsOrUndefined()?.pro.snapPhotos ?? undefined;
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const user = useCurrentUser();
  const { canSnapFridge, snapFridgeInBeta } = useCapabilities();

  if (bootstrapping || (signedIn && user === null)) return <SnapCardSkeleton />;

  if (!canSnapFridge && snapFridgeInBeta) return <SnapBeta />;

  if (!canSnapFridge || user === null) {
    return (
      <LockedFeature
        icon={<LockIcon size={26} />}
        title={t('snap.locked.title')}
        body={photos === undefined ? t('snap.locked.bodyNoCount') : t('snap.locked.body', { count: photos })}
        actions={
          <>
            <ButtonLink to={paths.pro(lang)} variant="primary" size="lg" data-cy="snap-locked-pro">
              {photos === undefined ? t('snap.locked.getProNoCount') : t('snap.locked.getPro', { count: photos })}
            </ButtonLink>
            <ButtonLink to={paths.pro(lang)} variant="dark" size="lg" data-cy="snap-locked-premium">
              {t('snap.locked.goPremium')}
            </ButtonLink>
            {signedIn ? null : (
              <ButtonLink to={paths.login(lang)} variant="outline" size="lg" data-cy="snap-locked-login">
                {t('nav.login')}
              </ButtonLink>
            )}
          </>
        }
        data-cy="snap-locked"
      />
    );
  }

  return (
    <SnapLoadBoundary>
      <Suspense fallback={<SnapCardSkeleton />}>
        <SnapFlow userId={user.id} />
      </Suspense>
    </SnapLoadBoundary>
  );
}
