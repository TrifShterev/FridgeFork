import { useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { EXPIRY_MIN, daysFromToday, expiryMaxIso, formatIsoDate, isValidExpiry } from '../../lib/dates';
import { cx } from '../../ui/cx';
import { DateInput } from '../../ui/DateInput/DateInput';
import { ClockIcon } from '../../ui/Icon/icons';
import { useToast } from '../../ui/Toast/toastContext';
import styles from './ExpiryEditor.module.css';

interface ExpiryEditorProps {
  name: string;
  lang: string;
  expiresOn: string | undefined;
  onChange: (expiresOn: string | null) => Promise<void>;
}

// Keys that edit the date by hand: a change that follows one of them is typing, not a calendar pick.
const TYPING_KEYS = new Set(['Backspace', 'Delete', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight']);
const DIGIT = /^\d$/;

/**
 * Optional best-before date of one fridge item: shown in the UI language, edited with a date field.
 * Typing is only saved on Enter or when the field loses focus (a half-typed year like 0002 is a valid
 * value for the browser but not for the API); a pick from the calendar saves at once.
 */
export function ExpiryEditor({ name, lang, expiresOn, onChange }: ExpiryEditorProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState('');
  const [invalid, setInvalid] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);
  const typedRef = useRef(false);
  const doneRef = useRef(false);
  const hintId = useId();

  const close = () => {
    doneRef.current = true;
    typedRef.current = false;
    setInvalid(false);
    setEditing(false);
  };

  const save = (value: string | null) => {
    close();
    onChange(value).catch(() => {
      toast.show({ message: t('fridge.expiry.error'), tone: 'error', 'data-cy': 'fridge-expiry-error' });
    });
  };

  /** Enter or leaving the field: save a complete valid date, flag a partial or out-of-range one, ignore an empty field. */
  const commit = () => {
    const badInput = inputRef.current?.validity.badInput === true;
    if (badInput || (draft !== '' && !isValidExpiry(draft))) {
      setInvalid(true);
      return;
    }
    if (draft === '' || draft === (expiresOn ?? '')) close();
    else save(draft);
  };

  if (editing) {
    return (
      <div
        ref={rootRef}
        className={styles.editor}
        onBlur={(event) => {
          if (doneRef.current) return;
          if (!(event.relatedTarget instanceof Node && rootRef.current?.contains(event.relatedTarget))) commit();
        }}
        onKeyDown={(event) => {
          if (event.key === 'Escape') close();
          else if (event.key === 'Enter' && event.target === inputRef.current) {
            event.preventDefault();
            commit();
          } else if (TYPING_KEYS.has(event.key) || DIGIT.test(event.key)) typedRef.current = true;
        }}
      >
        <div className={styles.field}>
          <DateInput
            ref={inputRef}
            label={t('fridge.expiry.label', { name })}
            hideLabel
            value={draft}
            min={EXPIRY_MIN}
            max={expiryMaxIso()}
            autoFocus
            aria-invalid={invalid || undefined}
            aria-describedby={invalid ? hintId : undefined}
            onValueChange={(value) => {
              const typed = typedRef.current;
              typedRef.current = false;
              setDraft(value);
              if (typed) {
                setInvalid(false);
                return;
              }
              if (value === '') return;
              if (isValidExpiry(value)) save(value);
              else setInvalid(true);
            }}
            data-cy="fridge-expiry-input"
          />
          {invalid ? (
            <p id={hintId} className={styles.hint} role="alert" data-cy="fridge-expiry-invalid">
              {t('fridge.expiry.invalid')}
            </p>
          ) : null}
        </div>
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
        <BlogLink article={BLOG_ARTICLE.dateLabels} textKey="blogLinks.dateMeaning" data-cy="fridge-expiry-blog-link" />
      </div>
    );
  }

  // Spelled out, never colour alone: "Expired", "Expires today", "Expires tomorrow" (danger), within a week (peach), later (plain).
  const days = expiresOn ? daysFromToday(expiresOn) : null;
  const date = expiresOn ? formatIsoDate(lang, expiresOn) : '';
  let label = t('fridge.expiry.add');
  let tone: 'none' | 'danger' | 'soon' | 'later' = 'none';
  if (expiresOn) {
    if (days !== null && days < 0) {
      label = t('fridge.expiry.expired', { date });
      tone = 'danger';
    } else if (days === 0) {
      label = t('fridge.expiry.today');
      tone = 'danger';
    } else if (days === 1) {
      label = t('fridge.expiry.tomorrow');
      tone = 'danger';
    } else {
      label = t('fridge.expiry.expires', { date });
      tone = days !== null && days <= 7 ? 'soon' : 'later';
    }
  }
  return (
    <button
      type="button"
      className={cx(styles.toggle, tone === 'none' ? styles.link : styles.chip, tone === 'danger' && styles.danger, tone === 'soon' && styles.soon)}
      aria-label={`${label}: ${name}`}
      onClick={() => {
        doneRef.current = false;
        typedRef.current = false;
        setDraft(expiresOn ?? '');
        setInvalid(false);
        setEditing(true);
      }}
      data-cy="fridge-expiry-toggle"
    >
      {tone === 'danger' || tone === 'soon' ? <ClockIcon size={14} /> : null}
      {label}
    </button>
  );
}
