import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { getListMyScansQueryKey, useDeleteMyScan, useGetMyScan, useListMyScans } from '../../api/generated/endpoints/me/me';
import type { FridgeScanSummaryDto } from '../../api/generated/model/fridgeScanSummaryDto';
import type { ScanDetectionDto } from '../../api/generated/model/scanDetectionDto';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { usePlanLimitsOrUndefined } from '../../lib/planLimits';
import { formatQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CameraIcon, LockIcon } from '../../ui/Icon/icons';
import { Card } from '../../ui/Card/Card';
import { ProgressBar } from '../../ui/ProgressBar/ProgressBar';
import { QuotaWait } from '../../ui/QuotaWait/QuotaWait';
import { LockedFeature } from '../../ui/LockedFeature/LockedFeature';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import { useToast } from '../../ui/Toast/toastContext';
import { useCapabilities, useCurrentUser } from '../auth/session';
import { SnapBeta } from './SnapBeta';
import { describeSnapFailure, isPoorPhoto } from './snapErrors';
import { formatResetTime, formatScanStamp } from './scanTime';
import { useScanQuota } from './useSnapScan';
import styles from './SnapHistory.module.css';
import { UpsellCta } from '../pro/UpsellPrompt';

const PAGE_SIZE = 20;

function statusTone(status: FridgeScanSummaryDto['status']): TagTone {
  if (status === 'confirmed') return 'success';
  if (status === 'discarded') return 'neutral';
  return 'notice';
}

/** What the user did with one proposal, as a tag. */
function OutcomeTag({ detection }: { detection: ScanDetectionDto }) {
  const { t } = useTranslation();
  if (detection.outcome === null) return null;
  const tone: TagTone = detection.outcome === 'rejected' ? 'neutral' : 'success';
  return (
    <Tag tone={tone} data-cy="snap-history-outcome">
      {t(`snap.history.outcome.${detection.outcome}`)}
    </Tag>
  );
}

function ScanDetail({ id }: { id: string }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const scan = useGetMyScan(id);

  if (scan.isError) {
    return (
      <QueryErrorView
        error={scan.error}
        onRetry={() => {
          void scan.refetch();
        }}
      />
    );
  }
  if (!scan.data) {
    return (
      <SkeletonGroup label={t('common.loading')} data-cy="snap-history-detail-loading">
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (scan.data.detections.length === 0) {
    return (
      <p className={styles.muted} data-cy="snap-history-detail-empty">
        {t('snap.history.noDetections')}
      </p>
    );
  }
  return (
    <ul className={styles.detections} data-cy="snap-history-detections">
      {scan.data.detections.map((detection) => {
        const product = detection.finalProduct ?? detection.match?.product ?? null;
        const quantity = formatQuantity(t, lang, detection.currentQuantity);
        return (
          <li key={detection.id} className={styles.detection} data-cy="snap-history-detection">
            <span className={styles.detectionName} data-cy="snap-history-detection-name">
              {product?.name ?? detection.label}
            </span>
            {product && product.name.toLocaleLowerCase(lang) !== detection.label.toLocaleLowerCase(lang) ? (
              <span className={styles.muted}>{t('snap.review.seenAs', { label: detection.label })}</span>
            ) : null}
            {quantity && detection.alreadyInFridge ? <span className={styles.muted}>{quantity}</span> : null}
            <OutcomeTag detection={detection} />
          </li>
        );
      })}
    </ul>
  );
}

/** One sentence for a scan: what was found and kept, or why nothing was added. */
function scanSentence(t: TFunction, scan: FridgeScanSummaryDto): string {
  if (scan.status === 'processing') return t('snap.history.sentence.processing');
  if (scan.status === 'failed') return t('snap.history.sentence.failed');
  if (scan.status === 'discarded') return t('snap.history.sentence.discarded');
  if (scan.detectionCount === 0) return t('snap.history.sentence.none');
  const found = t('snap.history.sentence.found', { count: scan.detectionCount });
  return scan.status === 'confirmed' ? `${found} · ${t('snap.history.sentence.added', { count: scan.addedCount })}` : found;
}

function ScanRow({ scan, onDeleted }: { scan: FridgeScanSummaryDto; onDeleted: () => void }) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const { mutateAsync, isPending } = useDeleteMyScan();
  const [open, setOpen] = useState(false);
  const [asking, setAsking] = useState(false);
  const detailId = `snap-history-detail-${scan.id}`;

  const remove = async () => {
    try {
      await mutateAsync({ id: scan.id });
      toast.show({
        message: t('snap.history.deleted'),
        tone: 'success',
        'data-cy': 'snap-history-deleted',
      });
      onDeleted();
    } catch (error) {
      setAsking(false);
      toast.show({
        message: describeSnapFailure(t, i18n.language, error).message,
        tone: 'error',
        'data-cy': 'snap-history-delete-error',
      });
    }
  };

  return (
    <li className={styles.row} data-cy="snap-history-row" data-status={scan.status}>
      <div className={styles.rowHead}>
        <div className={styles.rowTitle}>
          <span className={styles.date} data-cy="snap-history-date">
            {formatScanStamp(lang, scan.createdAt)}
          </span>
          <span className={styles.sentence} data-cy="snap-history-summary">
            {scanSentence(t, scan)}
          </span>
        </div>
        <span className={styles.tags}>
          <Tag tone={statusTone(scan.status)} data-cy="snap-history-status">
            {t(`snap.history.status.${scan.status}`)}
          </Tag>
          {isPoorPhoto(scan.imageQuality) ? (
            <Tag tone="missing" data-cy="snap-history-quality">
              {t(`snap.history.quality.${scan.imageQuality}`)}
            </Tag>
          ) : null}
        </span>
      </div>

      <div className={styles.rowActions}>
        <Button
          variant="outline"
          size="sm"
          aria-expanded={open}
          aria-controls={detailId}
          onClick={() => {
            setOpen((value) => !value);
          }}
          data-cy="snap-history-open"
        >
          {open ? t('snap.history.hide') : t('snap.history.show')}
        </Button>
        {asking ? null : (
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setAsking(true);
            }}
            data-cy="snap-history-delete"
          >
            {t('snap.history.delete')}
          </Button>
        )}
      </div>

      {asking ? (
        <div className={styles.confirm} role="group" aria-label={t('snap.history.deleteTitle')} data-cy="snap-history-delete-prompt">
          <p className={styles.confirmText}>{t('snap.history.deleteBody')}</p>
          <div className={styles.rowActions}>
            <Button variant="danger" size="sm" loading={isPending} onClick={() => void remove()} data-cy="snap-history-delete-confirm">
              {t('snap.history.deleteConfirm')}
            </Button>
            <Button
              variant="outline"
              size="sm"
              disabled={isPending}
              onClick={() => {
                setAsking(false);
              }}
              data-cy="snap-history-delete-cancel"
            >
              {t('common.cancel')}
            </Button>
          </div>
        </div>
      ) : null}

      {open ? (
        <div id={detailId} className={styles.detail} data-cy="snap-history-detail">
          <ScanDetail id={scan.id} />
        </div>
      ) : null}
    </li>
  );
}

function HistoryList() {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const params = { page, pageSize: PAGE_SIZE };
  const list = useListMyScans(params, {
    query: { placeholderData: keepPreviousData },
  });

  if (list.isError) {
    return (
      <QueryErrorView
        error={list.error}
        onRetry={() => {
          void list.refetch();
        }}
      />
    );
  }
  if (!list.data) {
    return (
      <SkeletonGroup label={t('common.loading')} data-cy="snap-history-list-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }

  const { items, total, pageSize } = list.data;
  const totalPages = Math.max(1, Math.ceil(total / pageSize));
  if (items.length === 0 && page === 1) {
    return (
      <p className={styles.empty} data-cy="snap-history-empty">
        {t('snap.history.empty')}
      </p>
    );
  }

  return (
    <>
      <ul className={styles.list} aria-busy={list.isPlaceholderData} data-cy="snap-history-list">
        {items.map((scan) => (
          <ScanRow
            key={scan.id}
            scan={scan}
            onDeleted={() => {
              void queryClient.invalidateQueries({
                queryKey: getListMyScansQueryKey(),
              });
              if (items.length === 1 && page > 1) setPage(page - 1);
            }}
          />
        ))}
      </ul>
      {totalPages > 1 ? (
        <nav className={styles.pager} aria-label={t('pager.label')} data-cy="snap-history-pager">
          <Button
            variant="outline"
            size="sm"
            disabled={page <= 1}
            onClick={() => {
              setPage(page - 1);
            }}
            data-cy="snap-history-prev"
          >
            {t('pager.prev')}
          </Button>
          <span data-cy="snap-history-page-number">{t('pager.pageOf', { page, total: totalPages })}</span>
          <Button
            variant="outline"
            size="sm"
            disabled={page >= totalPages}
            onClick={() => {
              setPage(page + 1);
            }}
            data-cy="snap-history-next"
          >
            {t('pager.next')}
          </Button>
        </nav>
      ) : null}
    </>
  );
}

/** The side column: the photo quota from the API, and what happens to photos (they are never kept). */
function HistoryAside() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const quotaQuery = useScanQuota(true);
  const quota = quotaQuery.data;
  const limit = quota?.dailyLimit ?? null;
  const left = quota === undefined || limit === null ? null : Math.max(0, quota.remaining ?? limit - quota.usedToday);
  const time = quota ? formatResetTime(lang, quota.resetsAt) : '';
  return (
    <aside className={styles.aside}>
      <Card tone="lavender" as="section" aria-labelledby="snap-history-quota-title" className={styles.asideCard} data-cy="snap-history-quota-card">
        <h2 id="snap-history-quota-title" className={styles.asideTitle}>
          <CameraIcon size={20} />
          {t('snap.history.quotaTitle')}
        </h2>
        {quota === undefined ? (
          <Skeleton shape="block" />
        ) : limit === null || left === null ? (
          <p className={styles.asideText} data-cy="snap-history-quota">
            {t('snap.quota.unlimited')}
          </p>
        ) : (
          <>
            <p className={styles.bigNumber} data-cy="snap-history-quota">
              <span className={styles.big}>{left}</span> {t('snap.history.quotaOf', { limit })}
            </p>
            <ProgressBar value={left} max={limit} label={t('snap.history.quotaTitle')} valueText="" tone="accent" data-cy="snap-history-quota-bar" />
            {left === 0 ? (
              <QuotaWait feature="photos" resetsAt={quota.resetsAt} showUpgrade onElapsed={() => void quotaQuery.refetch()} data-cy="snap-history-quota-wait" />
            ) : time ? (
              <p className={styles.asideText} data-cy="snap-history-quota-reset">
                {t('snap.quota.resets', { time })}
              </p>
            ) : null}
          </>
        )}
        <ButtonLink to={paths.snap(lang)} variant="primary" size="md" iconStart={<CameraIcon size={18} />} data-cy="snap-history-snap">
          {t('snap.history.snapAgain')}
        </ButtonLink>
      </Card>
      <Card as="section" aria-labelledby="snap-history-private-title" className={styles.asideCard} data-cy="snap-history-private">
        <h2 id="snap-history-private-title" className={styles.asideTitle}>
          <LockIcon size={20} />
          {t('snap.history.neverKeptTitle')}
        </h2>
        <p className={styles.asideText}>{t('snap.history.neverKeptBody')}</p>
      </Card>
    </aside>
  );
}

/** SnapMyFridge history: past scans with what was found and what was kept. Deleting removes history only. */
export function SnapHistoryPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  // undefined until GET /plans answers (or if it fails): the copy then leaves the number out.
  const photos = usePlanLimitsOrUndefined()?.pro.snapPhotos ?? undefined;
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();
  const user = useCurrentUser();
  const { canSnapFridge, snapFridgeInBeta } = useCapabilities();

  if (bootstrapping || (signedIn && user === null)) {
    return (
      <div className={styles.page}>
        <SkeletonGroup label={t('common.loading')} data-cy="snap-history-loading">
          <Skeleton shape="heading" width="md" />
          <Skeleton shape="block" />
        </SkeletonGroup>
      </div>
    );
  }

  if (!canSnapFridge && snapFridgeInBeta) {
    return (
      <div className={styles.page}>
        <SnapBeta size="page" />
      </div>
    );
  }

  if (!canSnapFridge) {
    return (
      <div className={styles.page}>
        <LockedFeature
          size="page"
          headingLevel="h1"
          icon={<LockIcon size={26} />}
          title={t('snap.locked.title')}
          body={photos === undefined ? t('snap.locked.bodyNoCount') : t('snap.locked.body', { count: photos })}
          actions={
            <>
              <UpsellCta plan="pro" showPrice data-cy="snap-history-locked-pro" />
              <UpsellCta plan="premium" variant="dark" showPrice data-cy="snap-history-locked-premium" />
              {signedIn ? null : (
                <ButtonLink to={paths.login(lang)} variant="outline" size="lg" data-cy="snap-history-locked-login">
                  {t('nav.login')}
                </ButtonLink>
              )}
            </>
          }
          data-cy="snap-history-locked"
        />
      </div>
    );
  }

  return (
    <div className={styles.page} data-cy="snap-history-page">
      <header className={styles.intro}>
        <h1 className={styles.title} data-cy="snap-history-title">
          {t('snap.history.title')}
        </h1>
        <p className={styles.lead}>{t('snap.history.lead')}</p>
        <div>
          <ButtonLink to={paths.fridge(lang)} variant="outline" size="sm" data-cy="snap-history-back">
            {t('snap.history.back')}
          </ButtonLink>
        </div>
      </header>
      <div className={styles.layout}>
        <div className={styles.main}>
          <HistoryList />
        </div>
        <HistoryAside />
      </div>
    </div>
  );
}
