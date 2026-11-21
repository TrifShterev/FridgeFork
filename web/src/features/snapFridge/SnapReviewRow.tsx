import { memo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ProductDto } from '../../api/generated/model/productDto';
import { formatQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { CategoryTile } from '../../ui/CategoryTile/CategoryTile';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { cx } from '../../ui/cx';
import { DateInput } from '../../ui/DateInput/DateInput';
import { Input } from '../../ui/Input/Input';
import { Tag } from '../../ui/Tag/Tag';
import { canTick, countSuggestion, isAlreadyInFridge, type ReviewRow, type RowIssue } from './reviewModel';
import styles from './SnapReview.module.css';
import { SnapProductSearch } from './SnapProductSearch';

/** The API accepts best-before dates from this day on. */
const MIN_DATE = '2000-01-01';

export interface SnapReviewRowProps {
  row: ReviewRow;
  issue: RowIssue | undefined;
  lang: string;
  /** Latest accepted best-before date (`yyyy-MM-dd`). */
  maxDate: string;
  onTick: (key: string, ticked: boolean) => void;
  onChoose: (key: string, product: ProductDto) => void;
  onQuantity: (key: string, text: string) => void;
  onExpiry: (key: string, iso: string) => void;
  onApplyCount: (key: string) => void;
  onSkip: (key: string, skipped: boolean) => void;
  onRemove: (key: string) => void;
}

/** One proposed product: tick box, what it was seen as, other products it may be, and the optional amount and date. */
export const SnapReviewRow = memo(function SnapReviewRow({
  row,
  issue,
  lang,
  maxDate,
  onTick,
  onChoose,
  onQuantity,
  onExpiry,
  onApplyCount,
  onSkip,
  onRemove,
}: SnapReviewRowProps) {
  const { t } = useTranslation();
  const [searching, setSearching] = useState(false);
  const chosen = row.chosen;
  const name = chosen?.name ?? row.label;
  const inFridge = isAlreadyInFridge(row);
  const suggestion = countSuggestion(row);
  const choices: readonly ProductDto[] = row.proposed ? [row.proposed, ...row.alternatives] : row.alternatives;
  const seenAs = row.label !== '' && row.label.toLocaleLowerCase(lang) !== name.toLocaleLowerCase(lang);
  const currentQuantity = inFridge ? formatQuantity(t, lang, row.currentQuantity) : '';
  const needsProduct = chosen === null && row.group !== 'added';
  // Why the row is not a plain "ready" one: how sure the AI was and what it could see (text, not colour alone).
  const why =
    row.group !== 'ready' && row.group !== 'added' && row.confidence !== null && row.evidence !== null
      ? t('snap.review.why', {
          confidence: t(`snap.review.confidence.${row.confidence}`),
          evidence: t(`snap.review.evidence.${row.evidence}`),
        })
      : null;

  const tags = (
    <span className={styles.tags}>
      {row.group === 'check' ? (
        <Tag tone="missing" data-cy="snap-row-check-tag">
          {t('snap.review.checkThis')}
        </Tag>
      ) : null}
      {inFridge ? (
        <Tag tone="success" data-cy="snap-row-in-fridge">
          {currentQuantity ? t('snap.review.inFridgeWith', { quantity: currentQuantity }) : t('snap.review.inFridge')}
        </Tag>
      ) : null}
      {row.group === 'added' ? (
        <Tag tone="neutral" data-cy="snap-row-added-tag">
          {t('snap.review.addedByYou')}
        </Tag>
      ) : null}
    </span>
  );

  const description = seenAs ? (
    <span className={styles.seenAs} data-cy="snap-row-seen-as">
      {t('snap.review.seenAs', { label: row.label })}
    </span>
  ) : undefined;

  return (
    <li className={cx(styles.row, row.skipped && styles.rowSkipped, row.ticked && styles.rowTicked)} data-cy="snap-row" data-group={row.group}>
      <div className={styles.rowHead}>
        <Checkbox
          className={styles.rowCheck}
          checked={row.ticked}
          disabled={!canTick(row)}
          onChange={(checked) => {
            onTick(row.key, checked);
          }}
          label={
            <span className={styles.rowLabel}>
              <CategoryTile category={chosen?.category ?? 'unclassified'} size="sm" />
              <span className={styles.rowName} data-cy="snap-row-name">
                {name}
              </span>
            </span>
          }
          description={description}
          data-cy="snap-row-tick"
        />
        {tags}
      </div>

      {row.skipped ? (
        <div className={styles.rowBody}>
          <p className={styles.muted} data-cy="snap-row-skipped">
            {t('snap.review.skipped')}
          </p>
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              onSkip(row.key, false);
            }}
            data-cy="snap-row-unskip"
          >
            {t('snap.review.undoSkip')}
          </Button>
        </div>
      ) : (
        <div className={styles.rowBody}>
          {needsProduct ? <p className={styles.muted}>{t('snap.review.pickProduct')}</p> : null}

          {why ? (
            <p className={styles.why} data-cy="snap-row-why">
              {why}
            </p>
          ) : null}

          {choices.length > 1 ? (
            // One choice of several: a radio group (arrow keys move, the selected one is announced), not toggle buttons.
            <fieldset className={styles.choices} data-cy="snap-row-alternatives">
              <legend className={styles.choicesLegend}>{t('snap.review.alternatives')}</legend>
              {choices.map((product) => (
                <label key={product.id} className={cx(styles.choice, chosen?.id === product.id && styles.choiceOn)} data-cy="snap-row-alternative">
                  <input
                    type="radio"
                    className={styles.choiceInput}
                    name={`snap-alternative-${row.key}`}
                    value={product.id}
                    checked={chosen?.id === product.id}
                    onChange={() => {
                      onChoose(row.key, product);
                    }}
                    data-cy="snap-row-alternative-input"
                  />
                  {product.name}
                </label>
              ))}
            </fieldset>
          ) : null}

          {row.group === 'unmatched' || searching ? (
            <div className={styles.search}>
              <SnapProductSearch
                label={t('snap.review.searchLabel', { name })}
                placeholder={t('snap.review.searchPlaceholder')}
                onPick={(product) => {
                  onChoose(row.key, product);
                  setSearching(false);
                }}
                data-cy="snap-row-product-picker"
              />
              {row.group === 'unmatched' ? (
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={() => {
                    onSkip(row.key, true);
                  }}
                  data-cy="snap-row-skip"
                >
                  {t('snap.review.skip')}
                </Button>
              ) : null}
            </div>
          ) : row.group === 'check' ? (
            <Button
              variant="ghost"
              size="sm"
              className={styles.inlineButton}
              onClick={() => {
                setSearching(true);
              }}
              data-cy="snap-row-search-toggle"
            >
              {t('snap.review.searchOther')}
            </Button>
          ) : null}

          {chosen ? (
            <div className={styles.fields}>
              <div className={styles.amount}>
                <Input
                  label={t('snap.review.amount')}
                  placeholder={t('fridge.amountPlaceholder')}
                  value={row.quantityText}
                  inputMode="text"
                  autoComplete="off"
                  onChange={(event) => {
                    onQuantity(row.key, event.target.value);
                  }}
                  {...(issue === 'quantity' ? { error: t('fridge.amountInvalid') } : {})}
                  data-cy="snap-row-quantity"
                />
                {suggestion !== null ? (
                  <Button
                    variant="outline"
                    size="sm"
                    onClick={() => {
                      onApplyCount(row.key);
                    }}
                    data-cy="snap-row-count"
                  >
                    {t('snap.review.countSuggestion', { count: suggestion })}
                  </Button>
                ) : null}
              </div>
              <DateInput
                className={styles.expiry}
                label={t('snap.review.expiry')}
                value={row.expiresOn}
                {...(issue === 'expiry' ? { error: t('snap.review.issueExpiry') } : {})}
                min={MIN_DATE}
                max={maxDate}
                onValueChange={(value) => {
                  onExpiry(row.key, value);
                }}
                data-cy="snap-row-expiry"
              />
            </div>
          ) : null}

          {issue === 'duplicate' ? (
            <p className={styles.issue} role="alert" data-cy="snap-row-issue">
              {t('snap.review.duplicate', { name })}
            </p>
          ) : null}

          {row.group === 'added' ? (
            <Button
              variant="ghost"
              size="sm"
              onClick={() => {
                onRemove(row.key);
              }}
              data-cy="snap-row-remove"
            >
              {t('snap.review.removeAdded')}
            </Button>
          ) : null}
        </div>
      )}
    </li>
  );
});
