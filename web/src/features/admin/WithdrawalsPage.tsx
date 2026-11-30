import { keepPreviousData } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useListWithdrawalQueue } from '../../api/generated/endpoints/admin/admin';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { formatDate, formatDateTime } from '../../ui/format';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import billing from '../billing/Billing.module.css';
import { AdminPager } from './AdminListControls';
import styles from './Admin.module.css';

const PAGE_SIZE = 25;

/** The statutory-withdrawal queue: every withdrawal received (in the app, by the public form or recorded by an admin). */
export function WithdrawalsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [page, setPage] = useState(1);
  const [overdueOnly, setOverdueOnly] = useState(false);
  const list = useListWithdrawalQueue(
    { overdueOnly, page, pageSize: PAGE_SIZE },
    { query: { placeholderData: keepPreviousData, staleTime: 15_000 } },
  );

  return (
    <div className={styles.page} data-cy="admin-withdrawals">
      <h1 className={styles.title} data-cy="admin-withdrawals-title">
        {t('admin.withdrawals.title')}
      </h1>
      <p className={billing.muted}>{t('admin.withdrawals.lead')}</p>
      <Checkbox
        checked={overdueOnly}
        onChange={(checked) => {
          setOverdueOnly(checked);
          setPage(1);
        }}
        label={t('admin.withdrawals.overdueOnly')}
        data-cy="admin-withdrawals-overdue-only"
      />
      {list.isPending ? (
        <SkeletonGroup label={t('common.loading')} data-cy="admin-withdrawals-loading">
          <Skeleton shape="block" width="full" />
        </SkeletonGroup>
      ) : list.isError ? (
        <QueryErrorView error={list.error} onRetry={() => void list.refetch()} />
      ) : list.data.items.length === 0 ? (
        <p className={billing.muted} data-cy="admin-withdrawals-empty">
          {t('admin.withdrawals.empty')}
        </p>
      ) : (
        <>
          <ul className={billing.list} data-cy="admin-withdrawals-list" aria-busy={list.isPlaceholderData}>
            {list.data.items.map((item) => (
              <li key={item.id} className={billing.listItem} data-cy="admin-withdrawals-row">
                <span>
                  <strong data-cy="admin-withdrawals-row-received">{formatDateTime(lang, item.receivedAt)}</strong>{' '}
                  <Tag tone="neutral" data-cy="admin-withdrawals-row-status">
                    {t(`billing.withdraw.statuses.${item.status}`)}
                  </Tag>{' '}
                  {item.overdue ? (
                    <Tag tone="missing" data-cy="admin-withdrawals-row-overdue">
                      {t('admin.withdrawals.overdue')}
                    </Tag>
                  ) : null}
                  <span className={billing.small} data-cy="admin-withdrawals-row-meta">
                    {' · '}
                    {t(`admin.withdrawals.channels.${item.channel}`)}
                    {item.contractRef ? ` · ${item.contractRef}` : ''}
                    {item.email ? ` · ${item.email}` : ''}
                    {item.name ? ` · ${item.name}` : ''}
                    {item.refundDueBy ? ` · ${t('billing.withdraw.refundDueBy')}: ${formatDate(lang, item.refundDueBy)}` : ''}
                  </span>
                </span>
                <span className={billing.amount} data-cy="admin-withdrawals-row-refund">
                  {item.refundAmount !== null ? item.refundAmount.toFixed(2) : ''}
                </span>
              </li>
            ))}
          </ul>
          <AdminPager
            page={page}
            totalPages={Math.max(1, Math.ceil(list.data.totalCount / PAGE_SIZE))}
            onPage={setPage}
            onPaged={() => undefined}
            data-cy="admin-withdrawals"
          />
        </>
      )}
    </div>
  );
}
