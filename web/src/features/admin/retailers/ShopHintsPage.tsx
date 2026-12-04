import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useState, type ReactNode, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { getListShopHintsQueryKey, useListShopHints, useReviewShopHints } from '../../../api/generated/endpoints/admin/admin';
import { Language } from '../../../api/generated/model/language';
import type { QuantityDto } from '../../../api/generated/model/quantityDto';
import type { ReviewShopHintsRequest } from '../../../api/generated/model/reviewShopHintsRequest';
import { ShopHintStatus } from '../../../api/generated/model/shopHintStatus';
import type { ShopHintDto } from '../../../api/generated/model/shopHintDto';
import { Unit } from '../../../api/generated/model/unit';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { formatQuantity } from '../../../lib/quantity';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import { useToast } from '../../../ui/Toast/toastContext';
import styles from '../Admin.module.css';
import { AdminPager, ResultCount } from '../AdminListControls';
import userStyles from '../AdminUsers.module.css';
import { describeRetailerError } from './retailerErrors';
import hintStyles from './Retailers.module.css';

const PAGE_SIZE = 20;
const MAX_TERM = 80;
const MAX_PACK = 100_000;
const LANGS = [Language.bg, Language.en, Language.fi] as const;
const STATUSES = [ShopHintStatus.draft, ShopHintStatus.reviewed] as const;
/** Units a typical pack can be given in: weights, volumes and countable packs (never "to taste" or unspecified). */
const PACK_UNITS = [Unit.gram, Unit.kilogram, Unit.millilitre, Unit.litre, Unit.piece, Unit.packet, Unit.can, Unit.jar, Unit.bottle, Unit.bunch, Unit.head] as const;

function oneOf<T extends string>(values: readonly T[], value: string | null): T | undefined {
  return values.find((candidate) => candidate === value);
}

/** Admin review queue for the AI-drafted shop search terms and typical pack sizes. Only reviewed drafts reach users. */
export function ShopHintsPage() {
  const { t } = useTranslation();
  const uiLang = useLanguage();
  const [searchParams, setSearchParams] = useSearchParams();
  const lang = oneOf(LANGS, searchParams.get('lang')) ?? uiLang;
  const status = oneOf(STATUSES, searchParams.get('status')) ?? ShopHintStatus.draft;
  const page = Math.max(1, Number(searchParams.get('page')) || 1);
  const [index, setIndex] = useState(0);

  const update = (changes: Record<string, string | null>) => {
    setSearchParams(
      (previous) => {
        const next = new URLSearchParams(previous);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null || value === '') next.delete(key);
          else next.set(key, value);
        }
        if (!('page' in changes)) next.delete('page');
        return next;
      },
      { replace: true },
    );
    setIndex(0);
  };

  const list = useListShopHints({ lang, status, page, pageSize: PAGE_SIZE }, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;
  const items = list.data?.items ?? [];
  const current = items[index];

  const skip = () => {
    if (index + 1 < items.length) setIndex(index + 1);
    else if (page < totalPages) update({ page: String(page + 1) });
    else setIndex(0);
  };

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-shop-hints-loading">
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (list.isError) {
    body = (
      <QueryErrorView
        error={list.error}
        onRetry={() => {
          void list.refetch();
        }}
      />
    );
  } else if (current === undefined) {
    body = (
      <p className={styles.empty} data-cy="admin-shop-hints-empty">
        {t(status === ShopHintStatus.draft ? 'admin.shopHints.emptyDraft' : 'admin.shopHints.emptyReviewed')}
      </p>
    );
  } else {
    body = (
      <>
        <p className={styles.hint} data-cy="admin-shop-hints-position">
          {t('admin.shopHints.position', { index: index + 1, count: items.length })}
        </p>
        <HintCard key={`${current.productId}-${lang}`} item={current} lang={lang} onSkip={skip} onSaved={() => { /* the refetch drops an approved draft; the same slot then shows the next one */ }} />
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={() => {
            setIndex(0);
          }}
          data-cy="admin-shop-hints"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="admin-shop-hints">
      <h1 className={styles.title} data-cy="admin-shop-hints-title">
        {t('admin.shopHints.title')}
      </h1>
      <p className={styles.lead}>{t('admin.shopHints.lead')}</p>
      <div className={styles.filters} role="search" data-cy="admin-shop-hints-filters">
        <Select
          label={t('admin.shopHints.status.label')}
          value={status}
          options={STATUSES.map((value) => ({ value, label: t(`admin.shopHints.status.${value}`) }))}
          onChange={(event) => {
            update({ status: event.target.value === ShopHintStatus.draft ? null : event.target.value });
          }}
          data-cy="admin-shop-hints-filter-status"
        />
        <Select
          label={t('admin.shopHints.language')}
          value={lang}
          options={LANGS.map((value) => ({ value, label: t(`language.${value}`) }))}
          onChange={(event) => {
            update({ lang: event.target.value === uiLang ? null : event.target.value });
          }}
          data-cy="admin-shop-hints-filter-language"
        />
      </div>
      <ResultCount text={list.data ? t('admin.shopHints.count', { count: list.data.totalCount }) : ''} data-cy="admin-shop-hints-count" />
      {body}
    </div>
  );
}

interface HintCardProps {
  item: ShopHintDto;
  lang: Language;
  onSkip: () => void;
  onSaved: () => void;
}

function HintCard({ item, lang, onSkip, onSaved }: HintCardProps) {
  const { t } = useTranslation();
  const uiLang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const review = useReviewShopHints();
  const [term, setTerm] = useState(item.shopSearchTerm ?? '');
  const [packAmount, setPackAmount] = useState(item.typicalPack?.amount != null ? String(item.typicalPack.amount) : '');
  const [packUnit, setPackUnit] = useState<Unit>(PACK_UNITS.find((unit) => unit === item.typicalPack?.unit) ?? Unit.gram);
  const [error, setError] = useState<string | null>(null);
  const [fieldError, setFieldError] = useState<{ term?: string; pack?: string }>({});

  const save = (approve: boolean) => {
    const next: { term?: string; pack?: string } = {};
    const trimmed = term.trim();
    if (trimmed.length > MAX_TERM) next.term = t('admin.shopHints.errors.term', { max: MAX_TERM });
    let pack: QuantityDto | null = null;
    if (packAmount.trim() !== '') {
      const amount = Number(packAmount.replace(',', '.'));
      if (!Number.isFinite(amount) || amount <= 0 || amount > MAX_PACK) next.pack = t('admin.shopHints.errors.pack');
      else pack = { unit: packUnit, amount };
    }
    setFieldError(next);
    if (next.term !== undefined || next.pack !== undefined) return;

    const data: ReviewShopHintsRequest = {
      lang,
      shopSearchTerm: trimmed === '' ? null : trimmed,
      removeShopSearchTerm: trimmed === '' && item.shopSearchTerm !== null,
      typicalPack: pack,
      removeTypicalPack: pack === null && item.typicalPack !== null,
      approve,
    };
    setError(null);
    review.mutate(
      { id: item.productId, data },
      {
        onSuccess: () => {
          toast.show({ message: t(approve ? 'admin.shopHints.approved' : 'admin.shopHints.saved'), tone: 'success', 'data-cy': 'admin-shop-hints-saved-toast' });
          void queryClient.invalidateQueries({ queryKey: getListShopHintsQueryKey() });
          onSaved();
        },
        onError: (failure) => {
          setError(describeRetailerError(t, failure));
        },
      },
    );
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    save(true);
  };

  const name = item.name ?? item.names[uiLang] ?? item.productId;
  return (
    <form className={hintStyles.hintCard} onSubmit={submit} noValidate data-cy="admin-shop-hints-card" data-product-id={item.productId}>
      <div>
        <h2 className={styles.rowTitle} data-cy="admin-shop-hints-name">
          {name}
        </h2>
        <p className={styles.rowMeta}>
          {item.category === null ? '' : `${t(`category.${item.category}`)} · `}
          {t('admin.shopHints.listCount', { count: item.listCount })}
        </p>
      </div>
      <ul className={hintStyles.hintNames} aria-label={t('admin.shopHints.names')} data-cy="admin-shop-hints-names">
        {LANGS.map((code) => (
          <li key={code}>
            <strong>{t(`language.${code}`)}</strong>: {item.names[code] ?? t('admin.shopHints.noName')}
          </li>
        ))}
      </ul>
      <div className={hintStyles.hintFields}>
        <Input
          label={t('admin.shopHints.term')}
          hint={t('admin.shopHints.termHint', { language: t(`language.${lang}`) })}
          value={term}
          maxLength={MAX_TERM + 20}
          autoComplete="off"
          autoFocus
          onChange={(event) => {
            setTerm(event.target.value);
          }}
          {...(fieldError.term ? { error: fieldError.term } : {})}
          data-cy="admin-shop-hints-term"
        />
        <Input
          label={t('admin.shopHints.packAmount')}
          inputMode="decimal"
          value={packAmount}
          autoComplete="off"
          onChange={(event) => {
            setPackAmount(event.target.value);
          }}
          {...(fieldError.pack ? { error: fieldError.pack } : {})}
          data-cy="admin-shop-hints-pack-amount"
        />
        <Select
          label={t('admin.shopHints.packUnit')}
          value={packUnit}
          options={PACK_UNITS.map((unit) => ({ value: unit, label: t(`unit.${unit}`) }))}
          onChange={(event) => {
            setPackUnit(PACK_UNITS.find((unit) => unit === event.target.value) ?? Unit.gram);
          }}
          data-cy="admin-shop-hints-pack-unit"
        />
      </div>
      <p className={styles.rowMeta}>
        {item.shopSearchTermStatus === null ? null : (
          <Tag tone={item.shopSearchTermStatus === 'reviewed' ? 'success' : 'neutral'} data-cy="admin-shop-hints-term-status">
            {t('admin.shopHints.termStatus', { status: t(`admin.shopHints.status.${item.shopSearchTermStatus}`) })}
          </Tag>
        )}{' '}
        {item.typicalPackStatus === null ? null : (
          <Tag tone={item.typicalPackStatus === 'reviewed' ? 'success' : 'neutral'} data-cy="admin-shop-hints-pack-status">
            {t('admin.shopHints.packStatus', { status: t(`admin.shopHints.status.${item.typicalPackStatus}`) })}
            {item.typicalPack ? ` · ${formatQuantity(t, uiLang, item.typicalPack)}` : ''}
          </Tag>
        )}
      </p>
      {error ? (
        <p className={userStyles.formError} role="alert" data-cy="admin-shop-hints-error">
          {error}
        </p>
      ) : null}
      <div className={hintStyles.hintActions}>
        <Button type="submit" variant="primary" size="md" loading={review.isPending} data-cy="admin-shop-hints-approve">
          {t('admin.shopHints.approve')}
        </Button>
        <Button
          variant="outline"
          size="md"
          disabled={review.isPending}
          onClick={() => {
            save(false);
          }}
          data-cy="admin-shop-hints-save"
        >
          {t('admin.shopHints.save')}
        </Button>
        <Button variant="ghost" size="md" onClick={onSkip} data-cy="admin-shop-hints-skip">
          {t('admin.shopHints.skip')}
        </Button>
      </div>
      <p className={hintStyles.keys}>{t('admin.shopHints.keys')}</p>
    </form>
  );
}
