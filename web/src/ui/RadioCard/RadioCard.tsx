import { createContext, use, useId, type ReactNode } from 'react';
import { cx } from '../cx';
import styles from './RadioCard.module.css';

interface RadioCardGroupContext {
  name: string;
  value: string | null;
  onChange: (value: string) => void;
  disabled: boolean;
  dataCy: string | undefined;
}

const GroupContext = createContext<RadioCardGroupContext | null>(null);

export interface RadioCardGroupProps {
  /** Group name for assistive technology (the fieldset legend). */
  legend: string;
  /** Visually hides the legend; it stays available to screen readers. */
  hideLegend?: boolean;
  /** Radio group name. */
  name: string;
  /** Selected value, or null for none. */
  value: string | null;
  onChange: (value: string) => void;
  disabled?: boolean;
  /** Error text shown under the cards and linked to the group with aria-describedby. */
  error?: string;
  children: ReactNode;
  className?: string;
  /** Group selector; the error text gets `${data-cy}-error`. */
  'data-cy'?: string;
}

/** A group of selectable cards: a fieldset of native radio inputs (arrow keys move, Space selects). */
export function RadioCardGroup({
  legend,
  hideLegend = false,
  name,
  value,
  onChange,
  disabled = false,
  error,
  children,
  className,
  'data-cy': dataCy,
}: RadioCardGroupProps) {
  const errorId = useId();
  return (
    <GroupContext value={{ name, value, onChange, disabled, dataCy }}>
      <fieldset
        className={cx(styles.group, className)}
        disabled={disabled}
        aria-describedby={error ? errorId : undefined}
        data-cy={dataCy}
      >
        <legend className={cx(styles.legend, hideLegend && styles.legendHidden)}>{legend}</legend>
        <div className={styles.cards}>{children}</div>
        {error ? (
          <span id={errorId} className={styles.error} role="alert" data-cy={dataCy ? `${dataCy}-error` : undefined}>
            {error}
          </span>
        ) : null}
      </fieldset>
    </GroupContext>
  );
}

export interface RadioCardProps {
  value: string;
  /** Card heading; it is the radio's accessible name. */
  title: ReactNode;
  /** Price line, e.g. "€4.99/month". */
  price?: ReactNode;
  /** Short description or feature list. It is announced as the radio's description. */
  description?: ReactNode;
  /** Highlight tag at the top edge, e.g. "Best value". */
  badge?: ReactNode;
  disabled?: boolean;
  className?: string;
  /** Selector for the native radio; the card face gets `${data-cy}-card`, the badge `${data-cy}-badge`. */
  'data-cy'?: string;
}

/** One selectable card in a RadioCardGroup. */
export function RadioCard({ value, title, price, description, badge, disabled = false, className, 'data-cy': dataCy }: RadioCardProps) {
  const group = use(GroupContext);
  if (!group) throw new Error('RadioCard must be rendered inside a RadioCardGroup.');
  const id = useId();
  const titleId = `${id}-title`;
  const priceId = price ? `${id}-price` : undefined;
  const descriptionId = description ? `${id}-description` : undefined;
  const describedBy = cx(priceId, descriptionId) || undefined;
  const sel = (suffix: string) => (dataCy ? `${dataCy}-${suffix}` : undefined);
  const isDisabled = disabled || group.disabled;

  return (
    <label className={cx(styles.option, isDisabled && styles.disabled, className)}>
      <input
        type="radio"
        name={group.name}
        value={value}
        checked={group.value === value}
        disabled={isDisabled}
        className={styles.input}
        aria-labelledby={titleId}
        aria-describedby={describedBy}
        onChange={() => {
          group.onChange(value);
        }}
        data-cy={dataCy}
      />
      <span className={styles.card} data-cy={sel('card')}>
        {badge ? (
          <span className={styles.badge} data-cy={sel('badge')}>
            {badge}
          </span>
        ) : null}
        <span className={styles.head}>
          <span className={styles.dot} aria-hidden="true" />
          <span id={titleId} className={styles.title}>{title}</span>
        </span>
        {price ? (
          <span id={priceId} className={styles.price} data-cy={sel('price')}>
            {price}
          </span>
        ) : null}
        {description ? (
          <span id={descriptionId} className={styles.description} data-cy={sel('description')}>
            {description}
          </span>
        ) : null}
      </span>
    </label>
  );
}
