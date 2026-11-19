import { useCallback, useId, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ConfirmScanResponse } from '../../api/generated/model/confirmScanResponse';
import type { FridgeScanDto } from '../../api/generated/model/fridgeScanDto';
import type { ProductDto } from '../../api/generated/model/productDto';
import { useLanguage } from '../../i18n/useLanguage';
import { inYearsIso } from '../../lib/dates';
import { parseQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { UnsavedChangesDialog } from '../../ui/UnsavedChanges/UnsavedChangesDialog';
import { useIsDirty } from '../../ui/UnsavedChanges/useIsDirty';
import { useUnsavedChangesGuard } from '../../ui/UnsavedChanges/useUnsavedChangesGuard';
import { useFridges } from '../fridge/useFridges';
import {
  addMissedProduct,
  applyCount,
  buildConfirmItems,
  canConfirm,
  chooseProduct,
  initialReview,
  removeAddedRow,
  REVIEW_GROUPS,
  rowIssues,
  rowsInGroup,
  setExpiresOn,
  setQuantityText,
  setSkipped,
  setTicked,
  tickedRows,
} from './reviewModel';
import { describeSnapFailure, type SnapFailure } from './snapErrors';
import { SnapProductSearch } from './SnapProductSearch';
import { SnapReviewRow } from './SnapReviewRow';
import styles from './SnapReview.module.css';
import { useScanConfirmer } from './useSnapScan';

const MAX_YEARS_AHEAD = 10;

export interface SnapReviewProps {
  scan: FridgeScanDto;
  /** Object URL of the photo that was scanned, shown as a thumbnail; none when it is not at hand. */
  photoUrl?: string | null;
  /** The scan was confirmed (`result`), or was already confirmed elsewhere (`null`). */
  onFinished: (result: ConfirmScanResponse | null) => void;
  /** The user leaves without adding anything. Nothing was saved. */
  onCancel: () => void;
}

/** The review screen: Ready (ticked), Check these (unticked) and Not in catalogue; only ticked rows are sent. */
export function SnapReview({ scan, photoUrl = null, onFinished, onCancel }: SnapReviewProps) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const confirmer = useScanConfirmer();
  const [state, setState] = useState(() => initialReview(scan));
  const [failure, setFailure] = useState<SnapFailure | null>(null);
  const [confirmingCancel, setConfirmingCancel] = useState(false);
  const countId = useId();
  const issueId = useId();
  const fridges = useFridges();
  // Edits (ticks, chosen products, amounts, dates, added rows) are lost on Cancel, so ask first.
  const { dirty } = useIsDirty(state);
  const guard = useUnsavedChangesGuard(dirty);
  const targetFridge = fridges.data && fridges.data.fridges.length > 1 ? fridges.data.fridges.find((f) => f.id === fridges.data?.activeFridgeId) : undefined;
  const maxDate = useMemo(() => inYearsIso(MAX_YEARS_AHEAD), []);

  const issues = useMemo(() => rowIssues(state, parseQuantity), [state]);
  const ticked = tickedRows(state).length;
  const ready = canConfirm(state, parseQuantity);

  const onTick = useCallback((key: string, checked: boolean) => {
    setState((s) => setTicked(s, key, checked));
  }, []);
  const onChoose = useCallback((key: string, product: ProductDto) => {
    setState((s) => chooseProduct(s, key, product));
  }, []);
  const onQuantity = useCallback((key: string, text: string) => {
    setState((s) => setQuantityText(s, key, text));
  }, []);
  const onExpiry = useCallback((key: string, iso: string) => {
    setState((s) => setExpiresOn(s, key, iso));
  }, []);
  const onApplyCount = useCallback((key: string) => {
    setState((s) => applyCount(s, key));
  }, []);
  const onSkip = useCallback((key: string, skipped: boolean) => {
    setState((s) => setSkipped(s, key, skipped));
  }, []);
  const onRemove = useCallback((key: string) => {
    setState((s) => removeAddedRow(s, key));
  }, []);

  const submit = async () => {
    if (!ready || confirmer.isPending) return;
    setFailure(null);
    try {
      onFinished(await confirmer.confirm(state.scanId, buildConfirmItems(state, parseQuantity)));
    } catch (error) {
      const described = describeSnapFailure(t, i18n.language, error);
      if (described.kind === 'alreadyConfirmed') onFinished(null);
      else setFailure(described);
    }
  };

  return (
    <div className={styles.review} data-cy="snap-review">
      <header className={styles.reviewHead}>
        <h3 className={styles.reviewTitle} data-cy="snap-review-title">
          {t('snap.review.title')}
        </h3>
        <p className={styles.muted}>{t('snap.review.lead')}</p>
        {targetFridge ? (
          <p className={styles.target} data-cy="snap-review-target">
            {t('snap.review.target', { name: targetFridge.name ?? t('fridge.mainName') })}
          </p>
        ) : null}
        {photoUrl ? <img src={photoUrl} alt={t('snap.photoAlt')} className={styles.reviewPhoto} data-cy="snap-review-photo" /> : null}
      </header>

      {REVIEW_GROUPS.map((group) => {
        const rows = rowsInGroup(state, group);
        if (rows.length === 0) return null;
        return (
          <section key={group} className={styles.group} aria-labelledby={`snap-group-${group}`} data-cy={`snap-group-${group}`}>
            <div className={styles.groupHead}>
              <h4 id={`snap-group-${group}`} className={styles.groupTitle} data-cy={`snap-group-${group}-title`}>
                {t(`snap.review.groups.${group}.title`)}
                <span className={styles.groupCount} data-cy={`snap-group-${group}-count`}>
                  {rows.length}
                </span>
              </h4>
              <p className={styles.muted}>{t(`snap.review.groups.${group}.hint`)}</p>
            </div>
            <ul className={styles.rows}>
              {rows.map((row) => (
                <SnapReviewRow
                  key={row.key}
                  row={row}
                  issue={issues.get(row.key)}
                  lang={lang}
                  maxDate={maxDate}
                  onTick={onTick}
                  onChoose={onChoose}
                  onQuantity={onQuantity}
                  onExpiry={onExpiry}
                  onApplyCount={onApplyCount}
                  onSkip={onSkip}
                  onRemove={onRemove}
                />
              ))}
            </ul>
          </section>
        );
      })}

      <section className={styles.addMissed} aria-labelledby="snap-add-missed-title" data-cy="snap-add-missed">
        <h4 id="snap-add-missed-title" className={styles.groupTitle}>
          {t('snap.review.addMissed.title')}
        </h4>
        <SnapProductSearch
          label={t('snap.review.addMissed.label')}
          placeholder={t('snap.review.addMissed.placeholder')}
          onPick={(product) => {
            setState((s) => addMissedProduct(s, product));
          }}
          data-cy="snap-add-missed-picker"
        />
      </section>

      {failure ? (
        <div className={styles.failure} role="alert" data-cy="snap-confirm-error" data-kind={failure.kind}>
          <p>{failure.message}</p>
        </div>
      ) : null}

      <div className={styles.bar} data-cy="snap-review-bar">
        <p id={countId} className={styles.barCount} aria-live="polite" data-cy="snap-selected-count">
          {t('snap.review.selected', { count: ticked })}
        </p>
        <div className={styles.barActions}>
          <Button
            variant="outline"
            size="lg"
            onClick={() => {
              if (dirty) setConfirmingCancel(true);
              else onCancel();
            }}
            disabled={confirmer.isPending}
            data-cy="snap-cancel"
          >
            {t('snap.review.cancel')}
          </Button>
          <Button
            variant="primary"
            size="lg"
            // aria-disabled (not disabled) keeps the button focusable, so its reason is reachable by keyboard.
            aria-disabled={!ready}
            aria-describedby={issues.size > 0 ? `${countId} ${issueId}` : countId}
            loading={confirmer.isPending}
            onClick={() => {
              void submit();
            }}
            data-cy="snap-confirm"
          >
            {t('snap.review.confirm', { count: ticked })}
          </Button>
        </div>
        {issues.size > 0 ? (
          <p id={issueId} className={styles.barIssue} data-cy="snap-confirm-blocked">
            {t('snap.review.fixIssues')}
          </p>
        ) : null}
      </div>
      {guard.dialog}
      <UnsavedChangesDialog
        open={confirmingCancel}
        onStay={() => {
          setConfirmingCancel(false);
        }}
        onLeave={() => {
          setConfirmingCancel(false);
          onCancel();
        }}
      />
    </div>
  );
}
