import { useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import { formatQuantity, parseQuantity } from '../../lib/quantity';
import { useToast } from '../../ui/Toast/toastContext';
import styles from './QuantityEditor.module.css';

export interface QuantityEditorProps {
  name: string;
  lang: string;
  quantity: QuantityDto | undefined;
  /** Called with the new quantity, or null to clear it. A rejected promise shows an error toast. */
  onChange: (quantity: QuantityDto | null) => Promise<void>;
}

/** The amount of one fridge item as a button; pressing it opens a text field ("200 g"). Enter or leaving the field saves, Escape cancels. */
export function QuantityEditor({ name, lang, quantity, onChange }: QuantityEditorProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState('');
  const [invalid, setInvalid] = useState(false);
  const doneRef = useRef(false);
  const errorId = useId();

  const current = formatQuantity(t, lang, quantity);

  const close = () => {
    doneRef.current = true;
    setInvalid(false);
    setEditing(false);
  };

  const commit = () => {
    if (doneRef.current) return;
    const parsed = parseQuantity(draft);
    if (parsed === null) {
      setInvalid(true);
      return;
    }
    close();
    // An empty field clears the amount; an unchanged one saves nothing.
    if (parsed === undefined ? quantity === undefined : current === formatQuantity(t, lang, parsed)) return;
    onChange(parsed ?? null).catch(() => {
      toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'fridge-quantity-error' });
    });
  };

  if (editing) {
    return (
      <div className={styles.editor}>
        <input
          className={styles.input}
          aria-label={t('fridge.quantity.label', { name })}
          aria-invalid={invalid || undefined}
          aria-describedby={invalid ? errorId : undefined}
          value={draft}
          autoFocus
          autoComplete="off"
          inputMode="text"
          placeholder={t('fridge.amountPlaceholder')}
          onChange={(event) => {
            setDraft(event.target.value);
            setInvalid(false);
          }}
          onBlur={commit}
          onKeyDown={(event) => {
            if (event.key === 'Escape') close();
            else if (event.key === 'Enter') {
              event.preventDefault();
              commit();
            }
          }}
          data-cy="fridge-quantity-input"
        />
        {invalid ? (
          <p id={errorId} className={styles.error} role="alert" data-cy="fridge-quantity-invalid">
            {t('fridge.amountInvalid')}
          </p>
        ) : null}
      </div>
    );
  }

  const label = current === '' ? t('fridge.quantity.add') : t('fridge.quantity.edit', { amount: current });
  return (
    <button
      type="button"
      className={styles.link}
      aria-label={`${label}: ${name}`}
      onClick={() => {
        doneRef.current = false;
        setDraft(current);
        setInvalid(false);
        setEditing(true);
      }}
      data-cy="fridge-quantity-toggle"
    >
      {label}
    </button>
  );
}
