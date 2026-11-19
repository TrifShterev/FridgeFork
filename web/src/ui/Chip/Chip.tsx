import { useTranslation } from 'react-i18next';
import type { ProductCategory } from '../catalogue';
import { CategoryDot } from '../CategoryDot/CategoryDot';
import { cx } from '../cx';
import { CloseIcon } from '../Icon/icons';
import { IconButton } from '../IconButton/IconButton';
import styles from './Chip.module.css';

interface ChipBase {
  label: string;
  /** Shows the category colour dot before the label. */
  category?: ProductCategory;
  className?: string;
  /** Root selector. A remove button gets `${data-cy}-remove`. */
  'data-cy'?: string;
}

export interface ProductChipProps extends ChipBase {
  variant: 'product';
  onRemove: () => void;
  /** Accessible name of the remove button. Defaults to "Remove {label}". */
  removeLabel?: string;
}

export interface QuickAddChipProps extends ChipBase {
  variant: 'quickAdd';
  onAdd: () => void;
  /** Smaller chip with a "+" prefix (landing hero). */
  compact?: boolean;
}

export interface MatchChipProps extends ChipBase {
  variant: 'match';
}

export type ChipProps = ProductChipProps | QuickAddChipProps | MatchChipProps;

/** Product chips: a fridge item with remove, a quick-add button, or a static matched product. */
export function Chip(props: ChipProps) {
  const { t } = useTranslation();
  const { label, category, className, 'data-cy': dataCy } = props;
  const dot = category ? <CategoryDot category={category} /> : null;

  switch (props.variant) {
    case 'product':
      return (
        <span className={cx(styles.chip, styles.product, className)} data-cy={dataCy}>
          {dot}
          {label}
          <IconButton
            icon={<CloseIcon size={12} />}
            size="sm"
            round
            className={styles.remove}
            onClick={props.onRemove}
            aria-label={props.removeLabel ?? t('common.remove', { name: label })}
            data-cy={dataCy ? `${dataCy}-remove` : undefined}
          />
        </span>
      );
    case 'quickAdd':
      return (
        <button
          type="button"
          className={cx(styles.chip, styles.quickAdd, props.compact && styles.compact, className)}
          onClick={props.onAdd}
          data-cy={dataCy}
        >
          {dot}
          {props.compact ? `+ ${label}` : label}
        </button>
      );
    case 'match':
      return (
        <span className={cx(styles.chip, styles.match, className)} data-cy={dataCy}>
          {dot}
          {label}
        </span>
      );
  }
}
