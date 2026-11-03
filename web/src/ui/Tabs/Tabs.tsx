import { useId, useRef, type KeyboardEvent, type ReactNode } from 'react';
import { cx } from '../cx';
import styles from './Tabs.module.css';

export interface TabItem<TId extends string> {
  id: TId;
  label: string;
  content: ReactNode;
  /** Marks the tab as still loading its data: sets `aria-busy` and `data-loading="true"`. */
  loading?: boolean;
}

export interface TabsProps<TId extends string> {
  items: readonly TabItem<TId>[];
  value: TId;
  onChange: (id: TId) => void;
  /** Accessible name of the tab list. */
  label: string;
  className?: string;
  /** Base selector. Tab: `${data-cy}-tab-${id}` (or `${tabDataCy}-${id}`), panel: `${data-cy}-panel`. */
  'data-cy'?: string;
  /** Overrides the tab selector prefix: each tab gets `${tabDataCy}-${id}`. */
  tabDataCy?: string;
}

/** Segmented tabs (WAI-ARIA tabs, automatic activation, roving tabindex, arrow/Home/End keys). */
export function Tabs<TId extends string>({ items, value, onChange, label, className, tabDataCy, 'data-cy': dataCy }: TabsProps<TId>) {
  const baseId = useId();
  const tabRefs = useRef(new Map<TId, HTMLButtonElement>());
  const tabId = (id: TId) => `${baseId}-tab-${id}`;
  const panelId = `${baseId}-panel`;
  const active = items.find((item) => item.id === value) ?? items[0];

  const focusTab = (index: number) => {
    const item = items[(index + items.length) % items.length];
    if (!item) return;
    onChange(item.id);
    tabRefs.current.get(item.id)?.focus();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLButtonElement>, index: number) => {
    const keys: Record<string, number> = { ArrowRight: index + 1, ArrowLeft: index - 1, Home: 0, End: items.length - 1 };
    const target = keys[event.key];
    if (target === undefined) return;
    event.preventDefault();
    focusTab(target);
  };

  return (
    <div className={className} data-cy={dataCy}>
      <div role="tablist" aria-label={label} className={styles.tablist}>
        {items.map((item, index) => {
          const selected = item.id === active?.id;
          return (
            <button
              key={item.id}
              ref={(node) => {
                if (node) tabRefs.current.set(item.id, node);
                else tabRefs.current.delete(item.id);
              }}
              type="button"
              role="tab"
              id={tabId(item.id)}
              aria-selected={selected}
              aria-controls={panelId}
              tabIndex={selected ? 0 : -1}
              aria-busy={item.loading ? true : undefined}
              data-loading={item.loading ? 'true' : undefined}
              className={styles.tab}
              onClick={() => {
                onChange(item.id);
              }}
              onKeyDown={(event) => {
                onKeyDown(event, index);
              }}
              data-cy={tabDataCy ? `${tabDataCy}-${item.id}` : dataCy ? `${dataCy}-tab-${item.id}` : undefined}
            >
              {item.label}
            </button>
          );
        })}
      </div>
      {active ? (
        <div
          role="tabpanel"
          id={panelId}
          aria-labelledby={tabId(active.id)}
          tabIndex={0}
          className={cx(styles.panel)}
          data-cy={dataCy ? `${dataCy}-panel` : undefined}
        >
          {active.content}
        </div>
      ) : null}
    </div>
  );
}
