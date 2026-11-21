import { useState, type Ref, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { Select } from '../../ui/Select/Select';
import styles from './Admin.module.css';

export interface ResultCountProps {
  /** The translated count ("212 users"); empty while the list loads. */
  text: string;
  /** The element to focus after paging (from {@link useListTop}). */
  innerRef?: Ref<HTMLParagraphElement>;
  'data-cy': string;
}

/**
 * The result count as a polite live region that is always in the page, so a change of filters announces the new
 * count. It is also the focus target after a page change.
 */
export function ResultCount({ text, innerRef, 'data-cy': dataCy }: ResultCountProps) {
  return (
    <p ref={innerRef} className={styles.counts} role="status" tabIndex={-1} data-cy={dataCy}>
      {text}
    </p>
  );
}

export interface AdminPagerProps {
  page: number;
  totalPages: number;
  /** Called with the new page (already within 1..totalPages). */
  onPage: (page: number) => void;
  /** Called after a page change, to move focus to the top of the list. */
  onPaged: () => void;
  /** Selector prefix: `${prefix}-pager`, `-prev`, `-next`, `-page`, `-jump`, `-jump-go`. */
  'data-cy': string;
}

/** Previous / next, "Page X of Y" announced on change, and a jump-to-page field for long lists. */
export function AdminPager({ page, totalPages, onPage, onPaged, 'data-cy': prefix }: AdminPagerProps) {
  const { t } = useTranslation();
  const [jump, setJump] = useState('');
  const [jumpError, setJumpError] = useState(false);

  const go = (next: number) => {
    const target = Math.min(Math.max(1, next), totalPages);
    if (target === page) return;
    onPage(target);
    onPaged();
  };

  const submitJump: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const value = Number.parseInt(jump, 10);
    if (Number.isNaN(value)) return;
    if (value < 1 || value > totalPages) {
      setJumpError(true);
      return;
    }
    setJumpError(false);
    setJump('');
    go(value);
  };

  return (
    <nav className={styles.pager} aria-label={t('admin.queue.pagination')} data-cy={`${prefix}-pager`}>
      <Button
        variant="outline"
        size="sm"
        disabled={page <= 1}
        onClick={() => {
          go(page - 1);
        }}
        data-cy={`${prefix}-prev`}
      >
        {t('admin.queue.prev')}
      </Button>
      <span data-cy={`${prefix}-page`}>
        {t('admin.queue.pageOf', { page, total: totalPages })}
      </span>
      <Button
        variant="outline"
        size="sm"
        disabled={page >= totalPages}
        onClick={() => {
          go(page + 1);
        }}
        data-cy={`${prefix}-next`}
      >
        {t('admin.queue.next')}
      </Button>
      {totalPages > 2 ? (
        <form className={styles.pageJump} onSubmit={submitJump} noValidate>
          <label className={styles.pageJumpLabel}>
            <span>{t('admin.pager.jump')}</span>
            <input
              type="number"
              min={1}
              max={totalPages}
              inputMode="numeric"
              aria-invalid={jumpError || undefined}
              aria-describedby={jumpError ? `${prefix}-jump-error` : undefined}
              value={jump}
              className={styles.pageJumpInput}
              onChange={(event) => {
                setJump(event.target.value);
                setJumpError(false);
              }}
              data-cy={`${prefix}-jump`}
            />
          </label>
          <Button type="submit" variant="outline" size="sm" data-cy={`${prefix}-jump-go`}>
            {t('admin.pager.go')}
          </Button>
          {jumpError ? (
            <span id={`${prefix}-jump-error`} role="alert" className={styles.pageJumpError} data-cy={`${prefix}-jump-error`}>
              {t('admin.pager.outOfRange', { total: totalPages })}
            </span>
          ) : null}
        </form>
      ) : null}
    </nav>
  );
}

export interface SortSelectProps<T extends string> {
  value: T;
  /** `value` of the first option is the default (server) order. */
  options: readonly { value: T; label: string }[];
  onChange: (value: T) => void;
  'data-cy': string;
}

/**
 * "Sort this page by": the API does not sort these lists, so the order is applied in the browser to the rows of the
 * current page only. The hint says so.
 */
export function SortSelect<T extends string>({ value, options, onChange, 'data-cy': dataCy }: SortSelectProps<T>) {
  const { t } = useTranslation();
  return (
    <Select
      label={t('admin.sort.label')}
      hint={t('admin.sort.note')}
      value={value}
      options={options}
      onChange={(event) => {
        const next = options.find((option) => option.value === event.target.value);
        if (next) onChange(next.value);
      }}
      data-cy={dataCy}
    />
  );
}
