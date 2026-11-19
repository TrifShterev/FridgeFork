import { keepPreviousData } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { useListCompanySubmissions } from '../../api/generated/endpoints/company/company';
import type { SubmissionItemDto } from '../../api/generated/model/submissionItemDto';
import { SubmissionKind } from '../../api/generated/model/submissionKind';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { formatDate, formatDuration } from '../../ui/format';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import styles from '../admin/Admin.module.css';
import { AdminPager, ResultCount } from '../admin/AdminListControls';
import { useListTop } from '../admin/adminListHelpers';

const PAGE_SIZE = 25;

/** Private recipes of the company's people (the CompanyAdmin's own included) that wait for approval. Public requests go to FridgeFork staff. */
export function CompanySubmissionsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const listTop = useListTop();
  const [searchParams, setSearchParams] = useSearchParams();
  const page = Math.max(1, Number(searchParams.get('page')) || 1);
  const query = useListCompanySubmissions(
    { page, pageSize: PAGE_SIZE },
    { query: { placeholderData: keepPreviousData, staleTime: 0 } },
  );

  let body;
  if (query.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="company-submissions-loading">
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  } else if (query.isError) {
    body = (
      <QueryErrorView
        error={query.error}
        onRetry={() => {
          void query.refetch();
        }}
      />
    );
  } else if (query.data.items.length === 0) {
    body = (
      <p className={styles.empty} data-cy="company-submissions-empty">
        {t('company.submissions.empty')}
      </p>
    );
  } else {
    const { items, totalCount, pageSize } = query.data;
    const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));
    body = (
      <>
        <ResultCount innerRef={listTop.ref} text={t('company.submissions.count', { count: totalCount })} data-cy="company-submissions-count" />
        <ul className={styles.rows} aria-busy={query.isPlaceholderData} data-cy="company-submissions-list">
          {items.map((item) => (
            <SubmissionRow key={item.recipeId} item={item} lang={lang} />
          ))}
        </ul>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            setSearchParams({ page: String(next) }, { replace: true });
          }}
          onPaged={listTop.focusTop}
          data-cy="company-submissions"
        />
      </>
    );
  }

  return (
    <div className={styles.page} data-cy="company-submissions">
      <h1 className={styles.title} data-cy="company-submissions-title">
        {t('company.submissions.title')}
      </h1>
      <p className={styles.lead} data-cy="company-submissions-note">
        {t('company.submissions.privateOnly')}
      </p>
      {body}
    </div>
  );
}

function SubmissionRow({ item, lang }: { item: SubmissionItemDto; lang: ReturnType<typeof useLanguage> }) {
  const { t } = useTranslation();
  return (
    <li className={styles.row} data-cy="company-submissions-row">
      <div className={styles.rowMain}>
        <Link to={paths.companySubmission(lang, item.recipeId)} className={styles.rowTitle} data-cy="company-submissions-row-open">
          {item.title}
        </Link>
        <p className={styles.rowMeta} data-cy="company-submissions-row-meta">
          <span data-cy="company-submissions-row-author">{item.authorName ?? t('admin.submissions.unknownAuthor')}</span>
          {' · '}
          <span data-cy="company-submissions-row-date">{formatDate(lang, item.submittedAt)}</span>
          {' · '}
          {item.course ? `${t(`course.${item.course}`)} · ` : ''}
          {formatDuration(t, item.minutes)}
          {' · '}
          {t('admin.submissions.writtenIn', { language: t(`language.${item.sourceLang}`) })}
        </p>
      </div>
      <div className={styles.rowTags}>
        <Tag tone={item.kind === SubmissionKind.visibilityChange ? 'notice' : 'neutral'} data-cy="company-submissions-row-kind">
          {item.kind === SubmissionKind.visibilityChange ? t('admin.submissions.kindVisibility') : t('admin.submissions.kindNew')}
        </Tag>
        {item.translationMissing ? (
          <Tag tone="missing" data-cy="company-submissions-row-translation-missing">
            {t('admin.submissions.translationMissing')}
          </Tag>
        ) : null}
      </div>
    </li>
  );
}
