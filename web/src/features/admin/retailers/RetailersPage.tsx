import { keepPreviousData } from '@tanstack/react-query';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { useListAdminRetailers } from '../../../api/generated/endpoints/admin/admin';
import type { AdminRetailerDto } from '../../../api/generated/model/adminRetailerDto';
import { paths } from '../../../app/paths';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { ButtonLink } from '../../../ui/Button/ButtonLink';
import { PlusIcon } from '../../../ui/Icon/icons';
import { Select } from '../../../ui/Select/Select';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Tag } from '../../../ui/Tag/Tag';
import styles from '../Admin.module.css';
import recipeStyles from '../AdminRecipes.module.css';

const ALL = '';

/** Admin: the shops (retailers) users can hand their shopping list to, with a country filter. */
export function RetailersPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [searchParams, setSearchParams] = useSearchParams();
  const country = searchParams.get('country') ?? ALL;
  const list = useListAdminRetailers(country === ALL ? {} : { country }, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  // Countries for the filter come from the unfiltered list, so choosing one does not hide the others.
  const all = useListAdminRetailers({}, { query: { staleTime: 15_000 } });
  const names = new Intl.DisplayNames([lang], { type: 'region' });
  const countries = [...new Set((all.data?.items ?? []).map((item) => item.countryCode))].sort((a, b) =>
    (names.of(a) ?? a).localeCompare(names.of(b) ?? b, lang),
  );

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-retailers-loading">
        <Skeleton shape="block" />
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
  } else if (list.data.items.length === 0) {
    body = (
      <p className={styles.empty} data-cy="admin-retailers-empty">
        {t('admin.retailers.empty')}
      </p>
    );
  } else {
    body = (
      <ul className={styles.rows} aria-busy={list.isPlaceholderData} data-cy="admin-retailers-list">
        {list.data.items.map((item) => (
          <RetailerRow key={item.id} item={item} country={names.of(item.countryCode) ?? item.countryCode} />
        ))}
      </ul>
    );
  }

  return (
    <div className={styles.page} data-cy="admin-retailers">
      <div className={recipeStyles.titleRow}>
        <h1 className={styles.title} data-cy="admin-retailers-title">
          {t('admin.retailers.title')}
        </h1>
        <ButtonLink to={paths.adminRetailerNew(lang)} variant="primary" size="md" iconStart={<PlusIcon />} data-cy="admin-retailers-create">
          {t('admin.retailers.create')}
        </ButtonLink>
      </div>
      <p className={styles.lead}>{t('admin.retailers.lead')}</p>

      <div className={styles.filters} role="search" data-cy="admin-retailers-filters">
        <Select
          label={t('admin.retailers.filterCountry')}
          value={country}
          options={[{ value: ALL, label: t('admin.retailers.allCountries') }, ...countries.map((code) => ({ value: code, label: names.of(code) ?? code }))]}
          onChange={(event) => {
            setSearchParams(event.target.value === ALL ? {} : { country: event.target.value }, { replace: true });
          }}
          data-cy="admin-retailers-filter-country"
        />
      </div>

      <p className={styles.counts} role="status" data-cy="admin-retailers-count">
        {list.data ? t('admin.retailers.count', { count: list.data.items.length }) : ''}
      </p>
      {body}
    </div>
  );
}

function RetailerRow({ item, country }: { item: AdminRetailerDto; country: string }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <li className={styles.row} data-cy="admin-retailers-row">
      <div className={styles.rowMain}>
        <Link to={paths.adminRetailer(lang, item.id)} className={styles.rowTitle} data-cy="admin-retailers-row-open">
          {item.name}
        </Link>
        <p className={styles.rowMeta}>
          <span data-cy="admin-retailers-row-code">{item.code}</span>
          {` · ${country}`}
          {` · ${t('admin.retailers.sortOrderValue', { order: item.sortOrder })}`}
          {` · ${t('admin.retailers.grantCount', { count: item.grantCount })}`}
        </p>
      </div>
      <div className={styles.rowTags}>
        <Tag tone="neutral" data-cy="admin-retailers-row-kind">
          {t(item.kind === 'wholesale' ? 'shoppingBasket.kind.wholesale' : 'shoppingBasket.kind.consumer')}
        </Tag>
        <Tag tone={item.visibility === 'restricted' ? 'notice' : 'neutral'} data-cy="admin-retailers-row-visibility">
          {t(`admin.retailers.visibility.${item.visibility}`)}
        </Tag>
        <Tag tone={item.isEnabled ? 'success' : 'missing'} data-cy="admin-retailers-row-enabled">
          {t(item.isEnabled ? 'admin.retailers.enabled' : 'admin.retailers.disabled')}
        </Tag>
      </div>
    </li>
  );
}
