import { useId, type Ref } from 'react';
import styles from './ErrorSummary.module.css';

export interface ErrorSummaryItem {
  key: string;
  /** The id of the field the item links to; null for a message that belongs to no field. */
  fieldId: string | null;
  text: string;
}

export interface ErrorSummaryProps {
  title: string;
  items: readonly ErrorSummaryItem[];
  /** Called when a link is chosen: it must focus the field (the link also works as a plain in-page anchor). */
  onSelect: (fieldId: string) => void;
  ref?: Ref<HTMLDivElement>;
  /** Root selector; the list items get `${data-cy}-item`. */
  'data-cy'?: string;
}

/** "There is a problem": a list of what to fix, each item a link that focuses its field. Focus the root after a failed submit. */
export function ErrorSummary({ title, items, onSelect, ref, 'data-cy': dataCy }: ErrorSummaryProps) {
  const titleId = useId();
  if (items.length === 0) return null;
  return (
    <div ref={ref} tabIndex={-1} role="group" aria-labelledby={titleId} className={styles.summary} data-cy={dataCy}>
      <p id={titleId} className={styles.title}>
        {title}
      </p>
      <ul className={styles.list}>
        {items.map((item) => (
          <li key={item.key} data-cy={dataCy ? `${dataCy}-item` : undefined}>
            {item.fieldId ? (
              <a
                href={`#${item.fieldId}`}
                onClick={(event) => {
                  event.preventDefault();
                  onSelect(item.fieldId ?? '');
                }}
              >
                {item.text}
              </a>
            ) : (
              item.text
            )}
          </li>
        ))}
      </ul>
    </div>
  );
}
