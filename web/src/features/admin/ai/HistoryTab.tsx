import { keepPreviousData } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useListAuditLog } from '../../../api/generated/endpoints/admin/admin';
import { paths } from '../../../app/paths';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { useLanguage } from '../../../i18n/useLanguage';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { VisuallyHidden } from '../../../ui/VisuallyHidden/VisuallyHidden';
import auditStyles from '../AdminAudit.module.css';
import { AdminPager, ResultCount } from '../AdminListControls';
import { useListTop } from '../adminListHelpers';
import styles from './Ai.module.css';
import { useAiFormat } from './aiShared';

const PAGE_SIZE = 20;
const DETAILS_PREVIEW = 60;

/** The audit log narrowed to the `ai.*` actions (the API's action filter matches the whole family). */
export function HistoryTab() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const format = useAiFormat();
  const listTop = useListTop();
  const [page, setPage] = useState(1);
  const list = useListAuditLog({ action: 'ai', page, pageSize: PAGE_SIZE }, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });

  if (list.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.stack} data-cy="admin-ai-history-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (list.isError) {
    return (
      <QueryErrorView
        error={list.error}
        onRetry={() => {
          void list.refetch();
        }}
      />
    );
  }
  const totalPages = Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize));

  return (
    <div className={styles.stack} data-cy="admin-ai-history">
      <p className={styles.hint}>
        {t('admin.ai.history.lead')}{' '}
        <Link to={`${paths.adminAudit(lang)}?action=ai`} data-cy="admin-ai-history-full-log">
          {t('admin.ai.history.fullLog')}
        </Link>
      </p>
      <ResultCount innerRef={listTop.ref} text={t('admin.audit.count', { count: list.data.totalCount })} data-cy="admin-ai-history-count" />
      {list.data.items.length === 0 ? (
        <p className={styles.empty} data-cy="admin-ai-history-empty">
          {t('admin.ai.history.empty')}
        </p>
      ) : (
        <>
          <div className={auditStyles.scroll} tabIndex={0} role="region" aria-label={t('admin.ai.history.tableLabel')} aria-busy={list.isPlaceholderData}>
            <table className={auditStyles.table} data-cy="admin-ai-history-table">
              <thead>
                <tr>
                  <th scope="col">{t('admin.audit.when')}</th>
                  <th scope="col">{t('admin.audit.actor')}</th>
                  <th scope="col">{t('admin.audit.action')}</th>
                  <th scope="col">{t('admin.audit.target')}</th>
                  <th scope="col">{t('admin.audit.details')}</th>
                </tr>
              </thead>
              <tbody>
                {list.data.items.map((entry) => (
                  <tr key={entry.id} data-cy="admin-ai-history-row">
                    <td className={auditStyles.nowrap}>{format.dateTime(entry.at)}</td>
                    <td>{entry.actorEmail ?? entry.actorDisplayName ?? t('admin.audit.anonymous')}</td>
                    <td>
                      <code>{entry.action}</code>
                    </td>
                    <td>{`${entry.targetType ?? ''} ${entry.targetId ?? ''}`.trim()}</td>
                    <td>
                      {entry.details === null ? null : (
                        // Plain text: the details are JSON as stored, shown in a <pre> (never as HTML).
                        <details className={auditStyles.details}>
                          <summary>
                            {entry.details.length > DETAILS_PREVIEW ? `${entry.details.slice(0, DETAILS_PREVIEW)}…` : entry.details}
                            <VisuallyHidden> {t('admin.audit.showDetails')}</VisuallyHidden>
                          </summary>
                          <pre className={auditStyles.pre}>{entry.details}</pre>
                        </details>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <AdminPager page={page} totalPages={totalPages} onPage={setPage} onPaged={listTop.focusTop} data-cy="admin-ai-history" />
        </>
      )}
    </div>
  );
}
