import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConfirmScanResponse } from '../../api/generated/model/confirmScanResponse';
import type { FridgeScanDto } from '../../api/generated/model/fridgeScanDto';
import type { ScanImageQuality } from '../../api/generated/model/scanImageQuality';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Skeleton } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { acceptSnapPrivacy, hasAcceptedSnapPrivacy } from './privacyConsent';
import { QuotaLine } from './QuotaLine';
import { describeSnapFailure, isPoorPhoto, type SnapFailure } from './snapErrors';
import styles from './SnapCapture.module.css';
import { SnapDropZone } from './SnapDropZone';
import { SnapPrivacyNotice } from './SnapPrivacyNotice';
import { SnapReview } from './SnapReview';
import { SnapTips } from './SnapTips';
import { useScanQuota, useScanUploader } from './useSnapScan';

type Stage = 'capture' | 'scanning' | 'review' | 'done';

interface Photo {
  file: File;
  /** One Idempotency-Key per photo; a manual retry reuses it so the server returns the earlier result. */
  key: string;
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

  const quota = quotaQuery.data;
  const limited = quota?.dailyLimit !== null && quota?.dailyLimit !== undefined;
  const exhausted = quota?.remaining === 0 || failure?.kind === 'quota';
  const showTips = !hasScanned || poor !== 'none' || failure?.showTips === true || tipsOpen;

  const run = async (target: Photo) => {
    setStage('scanning');
    setFailure(null);
    setInfo(null);
    try {
      const scanned = await uploader.upload(target.file, target.key);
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
      const described = describeSnapFailure(t, i18n.language, error);
      setFailure(described);
      if (!described.retryable) setPhoto(null);
      setStage('capture');
    }
  };

  const onFile = (file: File) => {
    const next: Photo = { file, key: crypto.randomUUID() };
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
    <section className={styles.card} aria-labelledby="snap-title" data-cy="snap-card" aria-busy={stage === 'scanning'}>
      <header className={styles.header}>
        <div className={styles.headerText}>
          <h2 id="snap-title" className={styles.title} data-cy="snap-title">
            {t('snap.title')}
          </h2>
          <p className={styles.lead}>{t('snap.lead')}</p>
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
        <div className={styles.scanning} role="status" data-cy="snap-scanning">
          <Skeleton shape="block" width="md" />
          <p className={styles.noticeText}>{t('snap.scanning')}</p>
          <p className={styles.lead}>{t('snap.scanningHint')}</p>
        </div>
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
          <Button
            variant="dark"
            size="md"
            onClick={() => {
              setStage('capture');
            }}
            data-cy="snap-scan-another"
          >
            {t('snap.done.another')}
          </Button>
        </div>
      ) : null}

      {stage === 'capture' ? (
        <>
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
                  <ButtonLink to={paths.pro(lang)} variant="primary" size="sm" data-cy="snap-upgrade">
                    {t('snap.errors.goPremium')}
                  </ButtonLink>
                ) : null}
              </div>
            </div>
          ) : null}

          {accepted ? (
            <>
              <SnapDropZone onFile={onFile} disabled={exhausted} />
              {exhausted && limited && !failure?.offerUpgrade ? (
                <ButtonLink to={paths.pro(lang)} variant="primary" size="sm" data-cy="snap-upgrade">
                  {t('snap.errors.goPremium')}
                </ButtonLink>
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
        </>
      ) : null}
    </section>
  );
}
