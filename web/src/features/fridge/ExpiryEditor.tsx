import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { formatIsoDate, inYearsIso, isBeforeToday } from '../../lib/dates';
import { cx } from '../../ui/cx';
import { DateInput } from '../../ui/DateInput/DateInput';
import { useToast } from '../../ui/Toast/toastContext';
import styles from './ExpiryEditor.module.css';

/** The API accepts best-before dates from this day on. */
const MIN_DATE = '2000-01-01';
const MAX_YEARS_AHEAD = 10;

interface ExpiryEditorProps {
  name: string;
  lang: string;
  expiresOn: string | undefined;
  onChange: (expiresOn: string | null) => Promise<void>;
}

/** Optional best-before date of one fridge item: shown in the UI language, edited with a date field. */
export function ExpiryEditor({ name, lang, expiresOn, onChange }: ExpiryEditorProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const [editing, setEditing] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);

  const save = (value: string | null) => {
    setEditing(false);
    onChange(value).catch(() => {
      toast.show({ message: t('fridge.expiry.error'), tone: 'error', 'data-cy': 'fridge-expiry-error' });
    });
  };

  if (editing) {
    return (
      <div
        ref={rootRef}
        className={styles.editor}
        onBlur={(event) => {
          if (!(event.relatedTarget instanceof Node && rootRef.current?.contains(event.relatedTarget))) setEditing(false);
        }}
        onKeyDown={(event) => {
          if (event.key === 'Escape') setEditing(false);
        }}
      >
        <DateInput
          label={t('fridge.expiry.label', { name })}
          hideLabel
          value={expiresOn ?? ''}
          min={MIN_DATE}
          max={inYearsIso(MAX_YEARS_AHEAD)}
          autoFocus
          onValueChange={(value) => {
            if (value !== '') save(value);
          }}
          data-cy="fridge-expiry-input"
        />
        {expiresOn ? (
          <button
            type="button"
            className={styles.link}
            onClick={() => {
              save(null);
            }}
            data-cy="fridge-expiry-clear"
          >
            {t('fridge.expiry.clear')}
          </button>
        ) : null}
      </div>
    );
  }

  const expired = expiresOn !== undefined && isBeforeToday(expiresOn);
  const label = expiresOn
    ? t(expired ? 'fridge.expiry.expired' : 'fridge.expiry.expires', { date: formatIsoDate(lang, expiresOn) })
    : t('fridge.expiry.add');
  return (
    <button
      type="button"
      className={cx(styles.link, expired && styles.expired)}
      aria-label={`${label}: ${name}`}
      onClick={() => {
        setEditing(true);
      }}
      data-cy="fridge-expiry-toggle"
    >
      {label}
    </button>
  );
}
