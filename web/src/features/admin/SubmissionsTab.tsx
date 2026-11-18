import { keepPreviousData } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { useListUserSubmissions } from '../../api/generated/endpoints/admin/admin';
import type { SubmissionItemDto } from '../../api/generated/model/submissionItemDto';
import { SubmissionKind } from '../../api/generated/model/submissionKind';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { formatDate, formatDuration } from '../../ui/format';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import styles from './Admin.module.css';

const PAGE_SIZE = 25;

export interface SubmissionsTabProps {
  page: number;
  onPageChange: (page: number) => void;
}

/** The "User recipes" tab of the review queue: pending user submissions, oldest first. */
export function SubmissionsTab({ page, onPageChange }: SubmissionsTabProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const query = useListUserSubmissions(
    { page, pageSize: PAGE_SIZE },
    { query: { placeholderData: keepPreviousData, staleTime: 0 } },
  );

  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-submissions-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (query.isError) {
    return (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  }

  const { items, totalCount, pageSize } = query.data;
  if (items.length === 0) {
    return (
      <p className={styles.empty} data-cy="admin-submissions-empty">
        {t('admin.submissions.empty')}
      </p>
    );
  }
  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));

  return (
    <>
      <ul className={styles.rows} aria-busy={query.isPlaceholderData} data-cy="admin-submissions-list">
        {items.map((item) => (
          <SubmissionRow key={item.recipeId} item={item} lang={lang} />
        ))}
      </ul>
      <nav className={styles.pager} aria-label={t('admin.queue.pagination')} data-cy="admin-submissions-pager">
        <Button
          variant="outline"
          size="sm"
          disabled={page <= 1}
          onClick={() => {
            onPageChange(page - 1);
          }}
          data-cy="admin-submissions-prev"
        >
          {t('admin.queue.prev')}
        </Button>
        <span data-cy="admin-submissions-page">{t('admin.queue.pageOf', { page, total: totalPages })}</span>
        <Button
          variant="outline"
          size="sm"
          disabled={page >= totalPages}
          onClick={() => {
            onPageChange(page + 1);
          }}
          data-cy="admin-submissions-next"
        >
          {t('admin.queue.next')}
        </Button>
      </nav>
    </>
  );
}

function SubmissionRow({ item, lang }: { item: SubmissionItemDto; lang: ReturnType<typeof useLanguage> }) {
  const { t } = useTranslation();
  return (
    <li className={styles.row} data-cy="admin-submissions-row">
      <div className={styles.rowMain}>
        <Link to={paths.adminSubmission(lang, item.recipeId)} className={styles.rowTitle} data-cy="admin-submissions-row-open">
          {item.title}
        </Link>
        <p className={styles.rowMeta} data-cy="admin-submissions-row-meta">
          <span data-cy="admin-submissions-row-author">{item.authorName ?? t('admin.submissions.unknownAuthor')}</span>
          {' · '}
          <span data-cy="admin-submissions-row-date">{formatDate(lang, item.submittedAt)}</span>
          {' · '}
          {item.course ? `${t(`course.${item.course}`)} · ` : ''}
          {formatDuration(t, item.minutes)}
          {' · '}
          {t('admin.submissions.writtenIn', { language: t(`language.${item.sourceLang}`) })}
        </p>
      </div>
      <div className={styles.rowTags}>
        <Tag tone={item.kind === SubmissionKind.visibilityChange ? 'notice' : 'neutral'} data-cy="admin-submissions-row-kind">
          {item.kind === SubmissionKind.visibilityChange
            ? `${t('admin.submissions.kindVisibility')}: ${t(`admin.recipes.visibilityValue.${item.visibility}`)} → ${t(`admin.recipes.visibilityValue.${item.requestedVisibility ?? item.visibility}`)}`
            : t('admin.submissions.kindNew')}
        </Tag>
        {item.languages.map((code) => (
          <Tag key={code} tone={code === item.sourceLang ? 'neutral' : 'notice'} data-cy={`admin-submissions-row-lang-${code}`}>
            {code.toUpperCase()}
          </Tag>
        ))}
        {item.translationMissing ? (
          <Tag tone="missing" data-cy="admin-submissions-row-translation-missing">
            {t('admin.submissions.translationMissing')}
          </Tag>
        ) : null}
      </div>
    </li>
  );
}
