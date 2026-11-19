import { useEffect, useId, useState, type KeyboardEvent, type Ref } from 'react';
import { useTranslation } from 'react-i18next';
import type { ProductCategory } from '../catalogue';
import { CategoryDot } from '../CategoryDot/CategoryDot';
import { cx } from '../cx';
import { Input } from '../Input/Input';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './Autocomplete.module.css';

export interface AutocompleteOption {
  id: string;
  label: string;
  category?: ProductCategory;
  /** Secondary text on the right, e.g. a synonym that matched. */
  hint?: string;
}

export interface AutocompleteProps {
  label: string;
  value: string;
  onValueChange: (value: string) => void;
  /** Suggestions for the current value; the parent fetches and filters them. */
  options: readonly AutocompleteOption[];
  onSelect: (option: AutocompleteOption) => void;
  /** Enter pressed with no highlighted option (e.g. "add as typed"). */
  onSubmitText?: (text: string) => void;
  loading?: boolean;
  placeholder?: string;
  /** Text when there are no options. Defaults to the "No suggestions" string. */
  emptyText?: string;
  className?: string;
  /** Error text under the field: sets aria-invalid, is linked with aria-describedby and is announced. */
  error?: string;
  /** Selector of the error text (default `${data-cy}-input-error`). */
  errorDataCy?: string;
  inputRef?: Ref<HTMLInputElement>;
  /** Id of the input, so an error summary can link to it. */
  id?: string;
  /** Called whenever the suggestion list opens or closes. */
  onExpandedChange?: (expanded: boolean) => void;
  /**
   * Base selector. Input: `${data-cy}-input`, listbox: `${data-cy}-listbox`,
   * each option: `${data-cy}-option`, empty/loading row: `${data-cy}-status`.
   */
  'data-cy'?: string;
}

/** Text input with a suggestion list (WAI-ARIA 1.2 combobox with listbox popup). */
export function Autocomplete({
  label,
  value,
  onValueChange,
  options,
  onSelect,
  onSubmitText,
  loading = false,
  placeholder,
  emptyText,
  className,
  error,
  errorDataCy,
  inputRef,
  id,
  onExpandedChange,
  'data-cy': dataCy,
}: AutocompleteProps) {
  const { t } = useTranslation();
  const baseId = useId();
  const listboxId = `${baseId}-listbox`;
  const [open, setOpen] = useState(false);
  const [activeId, setActiveId] = useState<string | null>(null);

  // Derived during render: a highlighted option that left the list is simply not highlighted.
  const activeIndex = activeId === null ? -1 : options.findIndex((o) => o.id === activeId);
  const hasText = value.trim().length > 0;
  const expanded = open && hasText;
  useEffect(() => {
    onExpandedChange?.(expanded);
  }, [expanded, onExpandedChange]);
  const emptyMessage = emptyText ?? t('autocomplete.noResults');
  // One polite message at a time: what is happening to the list, else the error under the field.
  const announcement = !expanded
    ? (error ?? '')
    : options.length > 0
      ? loading
        ? ''
        : t('autocomplete.results', { count: options.length })
      : loading
        ? t('autocomplete.searching')
        : emptyMessage;
  const optionId = (id: string) => `${baseId}-option-${id}`;
  const sel = (suffix: string) => (dataCy ? `${dataCy}-${suffix}` : undefined);

  const choose = (option: AutocompleteOption) => {
    onSelect(option);
    setActiveId(null);
    setOpen(false);
  };

  const move = (delta: number) => {
    if (options.length === 0) return;
    const next = activeIndex === -1 ? (delta > 0 ? 0 : options.length - 1) : (activeIndex + delta + options.length) % options.length;
    setActiveId(options[next]?.id ?? null);
    setOpen(true);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    switch (event.key) {
      case 'ArrowDown':
        event.preventDefault();
        move(1);
        break;
      case 'ArrowUp':
        event.preventDefault();
        move(-1);
        break;
      case 'Enter': {
        const active = expanded && activeIndex >= 0 ? options[activeIndex] : undefined;
        if (active) {
          event.preventDefault();
          choose(active);
        } else if (onSubmitText && hasText) {
          event.preventDefault();
          // The list stays open: when the text is not a clear match the parent asks the user to pick a suggestion.
          onSubmitText(value.trim());
        } else if (expanded) {
          // An open list swallows Enter, so it never submits the form around the field.
          event.preventDefault();
        }
        break;
      }
      case 'Escape':
        if (expanded) {
          event.preventDefault();
          setOpen(false);
          setActiveId(null);
        }
        break;
    }
  };

  return (
    <div className={cx(styles.root, className)} data-cy={dataCy}>
      <Input
        ref={inputRef}
        {...(id ? { id } : {})}
        label={label}
        {...(error ? { error } : {})}
        {...(errorDataCy ? { errorDataCy } : {})}
        value={value}
        placeholder={placeholder}
        autoComplete="off"
        role="combobox"
        aria-autocomplete="list"
        aria-expanded={expanded}
        aria-controls={listboxId}
        aria-activedescendant={expanded && activeIndex >= 0 ? optionId(options[activeIndex]?.id ?? '') : undefined}
        onChange={(event) => {
          onValueChange(event.target.value);
          setOpen(true);
        }}
        onFocus={(event) => {
          setOpen(true);
          // Keep the field (and its dropdown) clear of the sticky header: honours the scroll-margin set in global.css.
          event.currentTarget.scrollIntoView({ block: 'nearest' });
        }}
        onBlur={() => {
          setOpen(false);
        }}
        onKeyDown={onKeyDown}
        data-cy={sel('input')}
      />
      <ul id={listboxId} role="listbox" aria-label={label} className={styles.listbox} hidden={!expanded} data-cy={sel('listbox')}>
        {options.map((option, index) => (
          <li
            key={option.id}
            id={optionId(option.id)}
            role="option"
            aria-selected={index === activeIndex}
            className={styles.option}
            // Keep focus in the input so the click lands before blur closes the list.
            onMouseDown={(event) => {
              event.preventDefault();
            }}
            onClick={() => {
              choose(option);
            }}
            data-cy={sel('option')}
          >
            {option.category ? <CategoryDot category={option.category} /> : null}
            <span className={styles.optionLabel}>{option.label}</span>
            {option.hint ? <span className={styles.optionHint}>{option.hint}</span> : null}
          </li>
        ))}
        {options.length === 0 ? (
          <li role="presentation" className={styles.status} data-cy={sel('status')}>
            {loading ? t('autocomplete.searching') : emptyMessage}
          </li>
        ) : null}
      </ul>
      <VisuallyHidden aria-live="polite" role="status" data-cy={sel('live')}>
        {announcement}
      </VisuallyHidden>
    </div>
  );
}
