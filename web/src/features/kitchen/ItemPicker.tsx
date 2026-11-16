import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { KitchenTargetKind } from '../../api/generated/model/kitchenTargetKind';
import { Input } from '../../ui/Input/Input';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import styles from './Kitchen.module.css';
import { foldText } from './kitchenText';
import type { PickItem } from './usePickables';

/** The longest list drawn at once; the filter narrows the rest. */
const MAX_ROWS = 200;

export interface ItemPickerProps {
  items: readonly PickItem[];
  /** `single` is a radio group, `multi` a list of checkboxes. */
  mode: 'single' | 'multi';
  /** Keys (`pickKey`) of the chosen items. */
  selected: ReadonlySet<string>;
  /** Keys that cannot be chosen (already in the menu, say). */
  disabled?: ReadonlySet<string>;
  onToggle: (item: PickItem) => void;
  loading?: boolean;
  /** Visible text of the filter field. */
  filterLabel: string;
  emptyText: string;
  /** Selector prefix: `-filter`, `-list`, `-item`, `-empty`, `-loading`. */
  'data-cy': string;
}

/** A filterable list of recipes (and menus) to choose from. Titles are plain text. */
export function ItemPicker({ items, mode, selected, disabled, onToggle, loading = false, filterLabel, emptyText, 'data-cy': dataCy }: ItemPickerProps) {
  const { t } = useTranslation();
  const groupName = useId();
  const [filter, setFilter] = useState('');
  const needle = foldText(filter.trim());
  const shown = (needle === '' ? items : items.filter((item) => foldText(item.title).includes(needle))).slice(0, MAX_ROWS);

  return (
    <div className={styles.picker}>
      <Input
        type="search"
        label={filterLabel}
        value={filter}
        onChange={(event) => {
          setFilter(event.target.value);
        }}
        autoComplete="off"
        data-cy={`${dataCy}-filter`}
      />
      {loading ? (
        <SkeletonGroup label={t('common.loading')} data-cy={`${dataCy}-loading`}>
          <Skeleton />
          <Skeleton />
        </SkeletonGroup>
      ) : shown.length === 0 ? (
        <p className={styles.pickEmpty} data-cy={`${dataCy}-empty`}>
          {emptyText}
        </p>
      ) : (
        <ul className={styles.pickList} data-cy={`${dataCy}-list`}>
          {shown.map((item) => {
            const isDisabled = disabled?.has(item.key) === true;
            return (
              <li key={item.key}>
                <label className={styles.pickLabel}>
                  <input
                    type={mode === 'single' ? 'radio' : 'checkbox'}
                    name={mode === 'single' ? groupName : undefined}
                    className={styles.pickInput}
                    checked={selected.has(item.key)}
                    disabled={isDisabled}
                    onChange={() => {
                      onToggle(item);
                    }}
                    data-cy={`${dataCy}-item`}
                  />
                  <span className={styles.pickText}>{item.title}</span>
                  <span className={styles.pickKind}>
                    {item.kind === KitchenTargetKind.recipe ? t(`course.${item.course ?? 'other'}`) : t('kitchen.picker.menu')}
                  </span>
                </label>
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
