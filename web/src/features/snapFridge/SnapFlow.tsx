import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConfirmScanResponse } from '../../api/generated/model/confirmScanResponse';
import type { FridgeScanDto } from '../../api/generated/model/fridgeScanDto';
import type { ScanImageQuality } from '../../api/generated/model/scanImageQuality';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { useToast } from '../../ui/Toast/toastContext';
import { acceptSnapPrivacy, hasAcceptedSnapPrivacy } from './privacyConsent';
import { QuotaLine } from './QuotaLine';
import { describeSnapFailure, isPoorPhoto, type SnapFailure } from './snapErrors';
import styles from './SnapCapture.module.css';
import { SnapDropZone } from './SnapDropZone';
import { SnapPrivacyNotice } from './SnapPrivacyNotice';
import { SnapReview } from './SnapReview';
import { SnapScanning } from './SnapScanning';
import { SnapTips } from './SnapTips';
import { useScanQuota, useScanUploader } from './useSnapScan';
import { UpsellCta } from '../pro/UpsellPrompt';

type Stage = 'capture' | 'scanning' | 'review' | 'done';

interface Photo {
  file: File;
  /** One Idempotency-Key per photo; a manual retry reuses it so the server returns the earlier result. */
  key: string;
  /** Object URL for the thumbnail; made when the photo is picked and revoked when it is dropped. */
  previewUrl: string;
}

/** The photo flow: tips, privacy notice, capture, scan, review and the result. */
export function SnapFlow({ userId }: { userId: string }) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const quotaQuery = useScanQuota(true);
  const uploader = useScanUploader();

  const [accepted, setAccepted] = useState(() => hasAcceptedSnapPrivacy(userId));
  const [stage, setStage] = useState<Stage>('capture');
  const [photo, setPhoto] = useState<Photo | null>(null);
  const [scan, setScan] = useState<FridgeScanDto | null>(null);
  const [failure, setFailure] = useState<SnapFailure | null>(null);
  const [info, setInfo] = useState<string | null>(null);
  const [poor, setPoor] = useState<ScanImageQuality>('none');
  const [hasScanned, setHasScanned] = useState(false);
  const [tipsOpen, setTipsOpen] = useState(false);
  const [result, setResult] = useState<ConfirmScanResponse | null>(null);

  // Which scan the screen is waiting for: a cancel moves it on, so a late answer to the cancelled one is dropped.
  const attemptRef = useRef(0);
  const photoUrl = photo?.previewUrl ?? null;
  useEffect(() => {
    if (photoUrl === null) return;
    return () => {
      URL.revokeObjectURL(photoUrl);
    };
  }, [photoUrl]);
  const quota = quotaQuery.data;
  const limited = quota?.dailyLimit !== null && quota?.dailyLimit !== undefined;
  const exhausted = quota?.remaining === 0 || failure?.kind === 'quota';
  const showTips = !hasScanned || poor !== 'none' || failure?.showTips === true || tipsOpen;

  const run = async (target: Photo) => {
    attemptRef.current += 1;
    const attempt = attemptRef.current;
    setStage('scanning');
    setFailure(null);
    setInfo(null);
    try {
      const scanned = await uploader.upload(target.file, target.key);
      if (attempt !== attemptRef.current) return;
      setHasScanned(true);
      if (scanned.status === 'processing') {
        // Another request is still analysing this same photo: try again shortly with the same key.
        setFailure({
          kind: 'unavailable',
          message: t('snap.errors.processing'),
          offerUpgrade: false,
          showTips: false,
          retryable: true,
          refreshFridge: false,
        });
        setStage('capture');
      } else if (scanned.confirmedAt !== null) {
        setPhoto(null);
        setPoor('none');
        setInfo(t('snap.alreadyConfirmed'));
        setStage('capture');
      } else if (scanned.detections.length === 0) {
        setPhoto(null);
        setPoor(isPoorPhoto(scanned.imageQuality) ? scanned.imageQuality : 'noFoodVisible');
        setInfo(t('snap.nothingFound'));
        setStage('capture');
      } else {
        setPoor(scanned.imageQuality);
        setScan(scanned);
        setStage('review');
      }
    } catch (error) {
      if (attempt !== attemptRef.current) return;
      const described = describeSnapFailure(t, i18n.language, error);
      setFailure(described);
      if (!described.retryable) setPhoto(null);
      setStage('capture');
    }
  };

  /** Stops waiting: aborts the request in flight and goes back to choosing a photo. Nothing was added. */
  const cancelScan = () => {
    attemptRef.current += 1;
    uploader.cancel();
    setPhoto(null);
    setInfo(t('snap.scanCancelled'));
    setStage('capture');
  };

  const onFile = (file: File) => {
    const next: Photo = { file, key: crypto.randomUUID(), previewUrl: URL.createObjectURL(file) };
    setPhoto(next);
    setPoor('none');
    void run(next);
  };

  const finish = (confirmed: ConfirmScanResponse | null) => {
    setScan(null);
    setPhoto(null);
    setPoor('none');
    setResult(confirmed);
    setStage('done');
    toast.show({
      message: confirmed ? t('snap.done.toast', { added: confirmed.added, updated: confirmed.updated }) : t('snap.alreadyConfirmed'),
      tone: 'success',
      'data-cy': 'snap-done-toast',
    });
  };

  return (
    <section className={styles.flow} aria-label={t('snap.title')} data-cy="snap-card" aria-busy={stage === 'scanning'}>
      <header className={styles.header}>
        <div className={styles.headerText}>
          <p className={styles.lead} data-cy="snap-lead">
            {t('snap.lead')}
          </p>
          <QuotaLine
            quota={quota}
            onElapsed={() => {
              void quotaQuery.refetch();
            }}
          />
        </div>
        <div className={styles.headerActions}>
          <ButtonLink to={paths.snapHistory(lang)} variant="ghost" size="sm" data-cy="snap-history-link">
            {t('snap.history.link')}
          </ButtonLink>
        </div>
      </header>

      {stage === 'scanning' ? (
        <SnapScanning onCancel={cancelScan} />
      ) : null}

      {stage === 'review' && scan ? (
        <>
          {scan.repeated ? (
            <p className={styles.lead} data-cy="snap-repeated">
              {t('snap.repeated')}
            </p>
          ) : null}
          {isPoorPhoto(scan.imageQuality) ? <SnapTips quality={scan.imageQuality} /> : null}
          <SnapReview
            scan={scan}
            photoUrl={photoUrl}
            onFinished={finish}
            onCancel={() => {
              setScan(null);
              setPhoto(null);
              setStage('capture');
            }}
          />
        </>
      ) : null}

      {stage === 'done' ? (
        <div className={styles.done} role="status" data-cy="snap-done">
          <p className={styles.doneText} data-cy="snap-done-text">
            {result ? t('snap.done.summary', { added: result.added, updated: result.updated, total: result.fridgeCount }) : t('snap.alreadyConfirmed')}
          </p>
          <div className={styles.noticeActions}>
            <ButtonLink to={paths.fridge(lang)} variant="primary" size="md" data-cy="snap-done-fridge">
              {t('snap.done.toFridge')}
            </ButtonLink>
            <Button
              variant="outline"
              size="md"
              onClick={() => {
                setStage('capture');
              }}
              data-cy="snap-scan-another"
            >
              {t('snap.done.another')}
            </Button>
          </div>
        </div>
      ) : null}

      {stage === 'capture' ? (
        <div className={styles.card} data-cy="snap-capture">
          <h2 id="snap-title" className={styles.title} data-cy="snap-title">
            {t('snap.captureTitle')}
          </h2>
          {showTips ? (
            <SnapTips quality={poor} />
          ) : (
            <div>
              <Button
                variant="ghost"
                size="sm"
                onClick={() => {
                  setTipsOpen(true);
                }}
                data-cy="snap-tips-toggle"
              >
                {t('snap.tips.show')}
              </Button>
            </div>
          )}

          {info ? (
            <p className={styles.noticeText} role="status" data-cy="snap-info">
              {info}
            </p>
          ) : null}

          {failure ? (
            <div className={styles.notice} role="alert" data-cy="snap-error" data-kind={failure.kind}>
              <p className={styles.noticeText} data-cy="snap-error-message">
                {failure.message}
              </p>
              <div className={styles.noticeActions}>
                {failure.retryable && photo ? (
                  <Button
                    variant="dark"
                    size="sm"
                    onClick={() => {
                      void run(photo);
                    }}
                    data-cy="snap-retry"
                  >
                    {t('snap.errors.retry')}
                  </Button>
                ) : null}
                {failure.offerUpgrade ? (
                  <UpsellCta plan="premium" size="sm" data-cy="snap-upgrade" />
                ) : null}
              </div>
            </div>
          ) : null}

          {accepted ? (
            <>
              <SnapDropZone onFile={onFile} disabled={exhausted} />
              {exhausted && limited && !failure?.offerUpgrade ? (
                <UpsellCta plan="premium" size="sm" data-cy="snap-upgrade" />
              ) : null}
            </>
          ) : (
            <SnapPrivacyNotice
              onAccept={() => {
                acceptSnapPrivacy(userId);
                setAccepted(true);
              }}
            />
          )}
        </div>
      ) : null}
    </section>
  );
}
