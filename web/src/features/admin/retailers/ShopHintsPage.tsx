import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type ReactNode, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useSearchParams } from 'react-router';
import { getListShopHintsQueryKey, useListShopHints, useUpdateProductCatalogueHints } from '../../../api/generated/endpoints/admin/admin';
import { Language } from '../../../api/generated/model/language';
import type { QuantityDto } from '../../../api/generated/model/quantityDto';
import type { LanguageCatalogueHintsRequest } from '../../../api/generated/model/languageCatalogueHintsRequest';
import { ShopHintStatus } from '../../../api/generated/model/shopHintStatus';
import type { ShopHintDto } from '../../../api/generated/model/shopHintDto';
import type { UpdateCatalogueHintsRequest } from '../../../api/generated/model/updateCatalogueHintsRequest';
import { Unit } from '../../../api/generated/model/unit';
import { isApiError } from '../../../api/problem';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { formatQuantity } from '../../../lib/quantity';
import { useDebouncedValue } from '../../../lib/useDebouncedValue';
import { Button } from '../../../ui/Button/Button';
import { cx } from '../../../ui/cx';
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
const MAX_NAME = 100;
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
  };

  const q = (searchParams.get('q') ?? '').slice(0, 100);
  const [searchText, setSearchText] = useState(q);
  const debounced = useDebouncedValue(searchText, 300);
  useEffect(() => {
    const trimmed = debounced.trim();
    if (trimmed !== q) update({ q: trimmed });
    // Only the debounced text should trigger this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debounced]);
  const searching = q.trim() !== '';

  const list = useListShopHints({ lang, status, ...(searching ? { q: q.trim() } : {}), page, pageSize: PAGE_SIZE }, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;
  const items = list.data?.items ?? [];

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
  } else if (items.length === 0) {
    body = (
      <p className={styles.empty} data-cy="admin-shop-hints-empty">
        {t(searching ? 'admin.shopHints.searchEmpty' : status === ShopHintStatus.draft ? 'admin.shopHints.emptyDraft' : 'admin.shopHints.emptyReviewed')}
      </p>
    );
  } else {
    body = (
      <>
        <div className={hintStyles.hintList} data-cy="admin-shop-hints-list">
          {items.map((item) => (
            <HintCard key={`${item.productId}-${lang}`} item={item} lang={lang} />
          ))}
        </div>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={() => { /* nothing to reset: the page shows every product */ }}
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
          disabled={searching}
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
        <Input
          label={t('admin.shopHints.search')}
          type="search"
          value={searchText}
          maxLength={100}
          autoComplete="off"
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          data-cy="admin-shop-hints-search"
        />
      </div>
      {searching ? (
        <p className={styles.rowMeta} data-cy="admin-shop-hints-search-hint">
          {t('admin.shopHints.searchHint')}
        </p>
      ) : null}
      <ResultCount text={list.data ? t('admin.shopHints.count', { count: list.data.totalCount }) : ''} data-cy="admin-shop-hints-count" />
      {body}
    </div>
  );
}

interface HintCardProps {
  item: ShopHintDto;
  lang: Language;
}

type LangErrors = Partial<Record<Language, { name?: string; term?: string }>>;

function HintCard({ item, lang }: HintCardProps) {
  const { t } = useTranslation();
  const uiLang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const update = useUpdateProductCatalogueHints();
  const [names, setNames] = useState<Record<Language, string>>({ bg: item.names.bg ?? '', en: item.names.en ?? '', fi: item.names.fi ?? '' });
  const [terms, setTerms] = useState<Record<Language, string>>({ bg: item.terms.bg?.term ?? '', en: item.terms.en?.term ?? '', fi: item.terms.fi?.term ?? '' });
  const [packAmount, setPackAmount] = useState(item.typicalPack?.amount != null ? String(item.typicalPack.amount) : '');
  const [packUnit, setPackUnit] = useState<Unit>(PACK_UNITS.find((unit) => unit === item.typicalPack?.unit) ?? Unit.gram);
  const [error, setError] = useState<string | null>(null);
  const [langErrors, setLangErrors] = useState<LangErrors>({});
  const [packError, setPackError] = useState<string | undefined>();

  const save = (approve: boolean) => {
    const errors: LangErrors = {};
    const body: Record<Language, LanguageCatalogueHintsRequest | null> = { bg: null, en: null, fi: null };
    for (const code of LANGS) {
      const name = names[code].trim();
      const term = terms[code].trim();
      const oldName = item.names[code] ?? '';
      const oldTerm = item.terms[code]?.term ?? '';
      const nameChanged = name !== oldName.trim() && !(name === '' && oldName === '');
      const termChanged = term !== oldTerm;
      if (nameChanged && (name === '' || name.length > MAX_NAME)) errors[code] = { ...errors[code], name: t('admin.shopHints.errors.name', { max: MAX_NAME }) };
      if (term.length > MAX_TERM) errors[code] = { ...errors[code], term: t('admin.shopHints.errors.term', { max: MAX_TERM }) };
      const hasTermAfter = term !== '';
      if (nameChanged || termChanged || (approve && hasTermAfter)) {
        body[code] = {
          name: nameChanged ? name : null,
          shopSearchTerm: termChanged && term !== '' ? term : null,
          removeShopSearchTerm: termChanged && term === '',
        };
      }
    }
    let pack: QuantityDto | null = null;
    let nextPackError: string | undefined;
    if (packAmount.trim() !== '') {
      const amount = Number(packAmount.replace(',', '.'));
      if (!Number.isFinite(amount) || amount <= 0 || amount > MAX_PACK) nextPackError = t('admin.shopHints.errors.pack');
      else pack = { unit: packUnit, amount };
    }
    setLangErrors(errors);
    setPackError(nextPackError);
    if (Object.keys(errors).length > 0 || nextPackError !== undefined) return;

    const old = item.typicalPack;
    const packChanged = pack !== null && (old == null || old.amount !== pack.amount || old.unit !== pack.unit);
    const data: UpdateCatalogueHintsRequest = {
      bg: body.bg,
      en: body.en,
      fi: body.fi,
      typicalPack: packChanged ? pack : null,
      removeTypicalPack: pack === null && old != null,
      approve,
    };
    if (!approve && !packChanged && !data.removeTypicalPack && body.bg === null && body.en === null && body.fi === null) {
      setError(t('admin.shopHints.errors.nothing'));
      return;
    }
    setError(null);
    update.mutate(
      { id: item.productId, data, params: { lang } },
      {
        onSuccess: () => {
          toast.show({ message: t(approve ? 'admin.shopHints.approved' : 'admin.shopHints.saved'), tone: 'success', 'data-cy': 'admin-shop-hints-saved-toast' });
          void queryClient.invalidateQueries({ queryKey: getListShopHintsQueryKey() });
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.problem.code === 'product-translation-missing') {
            const missing = LANGS.find((code) => terms[code].trim() !== '' && names[code].trim() === '');
            if (missing !== undefined) {
              setLangErrors({ [missing]: { name: t('admin.shopHints.errors.nameFirst') } });
              return;
            }
          }
          setError(describeRetailerError(t, failure));
        },
      },
    );
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    save(true);
  };

  const title = item.name ?? item.names[uiLang] ?? item.productId;
  return (
    <form className={hintStyles.hintCard} onSubmit={submit} noValidate data-cy="admin-shop-hints-card" data-product-id={item.productId}>
      <div>
        <h2 className={styles.rowTitle} data-cy="admin-shop-hints-product-name">
          {title}
        </h2>
        <p className={styles.rowMeta}>
          {item.category === null ? '' : `${t(`category.${item.category}`)} · `}
          {t('admin.shopHints.listCount', { count: item.listCount })}
        </p>
      </div>
      <div className={hintStyles.hintLangs}>
        {LANGS.map((code) => {
          const termStatus = item.terms[code]?.status ?? null;
          return (
            <fieldset key={code} className={cx(hintStyles.hintLang, code === lang && hintStyles.hintLangActive)} data-cy={`admin-shop-hints-lang-${code}`}>
              <legend className={hintStyles.hintLangLegend}>{t(`language.${code}`)}</legend>
              <Input
                label={t('admin.shopHints.name')}
                value={names[code]}
                maxLength={MAX_NAME + 20}
                autoComplete="off"
                onChange={(event) => {
                  setNames((previous) => ({ ...previous, [code]: event.target.value }));
                }}
                {...(langErrors[code]?.name ? { error: langErrors[code].name } : {})}
                data-cy={`admin-shop-hints-name-${code}`}
              />
              <Input
                label={t('admin.shopHints.term')}
                value={terms[code]}
                maxLength={MAX_TERM + 20}
                autoComplete="off"
                onChange={(event) => {
                  setTerms((previous) => ({ ...previous, [code]: event.target.value }));
                }}
                {...(langErrors[code]?.term ? { error: langErrors[code].term } : {})}
                data-cy={`admin-shop-hints-term-${code}`}
              />
              <div className={hintStyles.hintLangStatus}>
                {termStatus === null ? null : (
                  <Tag tone={termStatus === 'reviewed' ? 'success' : 'neutral'} data-cy={`admin-shop-hints-term-status-${code}`}>
                    {t(`admin.shopHints.status.${termStatus}`)}
                  </Tag>
                )}
              </div>
            </fieldset>
          );
        })}
      </div>
      <div className={hintStyles.hintFields}>
        <Input
          label={t('admin.shopHints.packAmount')}
          inputMode="decimal"
          value={packAmount}
          autoComplete="off"
          onChange={(event) => {
            setPackAmount(event.target.value);
          }}
          {...(packError ? { error: packError } : {})}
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
        <p className={styles.rowMeta}>
          {item.typicalPackStatus === null ? null : (
            <Tag tone={item.typicalPackStatus === 'reviewed' ? 'success' : 'neutral'} data-cy="admin-shop-hints-pack-status">
              {t('admin.shopHints.packStatus', { status: t(`admin.shopHints.status.${item.typicalPackStatus}`) })}
              {item.typicalPack ? ` · ${formatQuantity(t, uiLang, item.typicalPack)}` : ''}
            </Tag>
          )}
        </p>
      </div>
      {error ? (
        <p className={userStyles.formError} role="alert" data-cy="admin-shop-hints-error">
          {error}
        </p>
      ) : null}
      <div className={hintStyles.hintActions}>
        <Button type="submit" variant="primary" size="md" loading={update.isPending} data-cy="admin-shop-hints-approve">
          {t('admin.shopHints.approve')}
        </Button>
        <Button
          variant="outline"
          size="md"
          disabled={update.isPending}
          onClick={() => {
            save(false);
          }}
          data-cy="admin-shop-hints-save"
        >
          {t('admin.shopHints.save')}
        </Button>
      </div>
      <p className={hintStyles.keys}>{t('admin.shopHints.keys')}</p>
    </form>
  );
}
