import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import {
  getGetCompanySubmissionQueryKey,
  useApproveCompanySubmission,
  useDeclineCompanyVisibilityChange,
  useGetCompanySubmission,
  useRejectCompanySubmission,
} from '../../api/generated/endpoints/company/company';
import type { AdminRecipeResponse } from '../../api/generated/model/adminRecipeResponse';
import { Language } from '../../api/generated/model/language';
import { Visibility } from '../../api/generated/model/visibility';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { Button } from '../../ui/Button/Button';
import { formatDate, formatDuration } from '../../ui/format';
import { ChevronLeftIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { ModalCancel } from '../../ui/Modal/ModalCancel';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import { Textarea } from '../../ui/Textarea/Textarea';
import { useToast } from '../../ui/Toast/toastContext';
import styles from '../admin/Admin.module.css';
import { LanguageColumn } from '../admin/SubmissionReviewPage';
import submissionStyles from '../admin/Submissions.module.css';
import { describeCompanyError, invalidateCompany } from './companyErrors';

const LANGUAGES = [Language.bg, Language.en, Language.fi] as const;
const MAX_NOTE = 1000;

/** Review of one private recipe of the company (`/:lang/company/submissions/:id`): approve, reject with a note, or decline a visibility change. */
export function CompanySubmissionReviewPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const recipeQuery = useGetCompanySubmission(id, { query: { enabled: id !== '', staleTime: 0 } });

  if (recipeQuery.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="company-submission-loading">
        <Skeleton shape="heading" width="md" />
        <Skeleton shape="block" />
        <Skeleton shape="block" />
      </SkeletonGroup>
    );
  }
  if (recipeQuery.isError) {
    return (
      <QueryErrorView
        error={recipeQuery.error}
        onRetry={() => {
          void recipeQuery.refetch();
        }}
      />
    );
  }
  return <SubmissionReview recipe={recipeQuery.data} />;
}

function SubmissionReview({ recipe }: { recipe: AdminRecipeResponse }) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [message, setMessage] = useState<string | null>(null);
  const [rejecting, setRejecting] = useState(false);
  const [note, setNote] = useState('');
  const [noteError, setNoteError] = useState(false);
  const [declining, setDeclining] = useState(false);
  const [declineNote, setDeclineNote] = useState('');
  const [declineNoteError, setDeclineNoteError] = useState(false);

  const ifMatch = { request: { headers: { 'If-Match': recipe.etag } } };
  const approve = useApproveCompanySubmission(ifMatch);
  const reject = useRejectCompanySubmission(ifMatch);
  const decline = useDeclineCompanyVisibilityChange(ifMatch);

  const source = recipe.translations.find((entry) => entry.lang === recipe.sourceLang) ?? recipe.translations[0];
  const present = new Set(recipe.translations.map((entry) => entry.lang));
  const translationMissing = LANGUAGES.some((code) => !present.has(code));
  const isPending = recipe.visibility === Visibility.pending;
  const isRejected = recipe.visibility === Visibility.rejected;
  // An approved recipe with an open request is in the list too: approve the change or decline it.
  const hasVisibilityRequest = !isPending && !isRejected && recipe.requestedVisibility !== null;
  const awaitingDecision = isPending || isRejected || hasVisibilityRequest;
  const canReject = isPending;
  const busy = approve.isPending || reject.isPending || decline.isPending;

  const failed = (failure: unknown) => {
    setRejecting(false);
    setDeclining(false);
    setMessage(describeCompanyError(t, failure));
    // A stale version or a changed state: load the latest one so the next try works.
    invalidateCompany(queryClient);
  };

  const done = (
    saved: AdminRecipeResponse,
    toastKey: 'company.submissions.approved' | 'company.submissions.rejected' | 'company.submissions.declined' | 'admin.submissions.changeApproved',
  ) => {
    queryClient.setQueryData(getGetCompanySubmissionQueryKey(saved.id), saved);
    invalidateCompany(queryClient);
    toast.show({ message: t(toastKey), tone: 'success', 'data-cy': 'company-submission-toast' });
    void navigate(paths.companySubmissions(lang));
  };

  const runApprove = () => {
    setMessage(null);
    approve.mutate(
      { recipeId: recipe.id },
      {
        onSuccess: (saved) => {
          done(saved, hasVisibilityRequest ? 'admin.submissions.changeApproved' : 'company.submissions.approved');
        },
        onError: failed,
      },
    );
  };

  const runReject = () => {
    const trimmed = note.trim();
    if (trimmed === '' || trimmed.length > MAX_NOTE) {
      setNoteError(true);
      return;
    }
    setNoteError(false);
    setMessage(null);
    reject.mutate(
      { recipeId: recipe.id, data: { note: trimmed } },
      {
        onSuccess: (saved) => {
          setRejecting(false);
          done(saved, 'company.submissions.rejected');
        },
        onError: failed,
      },
    );
  };

  const runDecline = () => {
    const trimmed = declineNote.trim();
    if (trimmed === '' || trimmed.length > MAX_NOTE) {
      setDeclineNoteError(true);
      return;
    }
    setDeclineNoteError(false);
    setMessage(null);
    decline.mutate(
      { recipeId: recipe.id, data: { note: trimmed } },
      {
        onSuccess: (saved) => {
          setDeclining(false);
          done(saved, 'company.submissions.declined');
        },
        onError: failed,
      },
    );
  };

  const closeReject = () => {
    setRejecting(false);
    setNoteError(false);
  };
  const closeDecline = () => {
    setDeclining(false);
    setDeclineNoteError(false);
  };

  return (
    <div className={styles.page} data-cy="company-submission">
      <Link to={paths.companySubmissions(lang)} className={styles.back} data-cy="company-submission-back">
        <ChevronLeftIcon />
        {t('company.submissions.back')}
      </Link>
      <h1 className={styles.title} data-cy="company-submission-title">
        {source?.title ?? recipe.slug}
      </h1>

      <div className={submissionStyles.tags}>
        <Tag tone={isPending ? 'notice' : 'neutral'} data-cy="company-submission-status">
          {t(`admin.recipes.visibilityValue.${recipe.visibility}`)}
        </Tag>
        {recipe.requestedVisibility !== null ? (
          <Tag tone="notice" data-cy="company-submission-requested-visibility">
            {t('admin.submissions.requestedVisibility', { visibility: t(`admin.recipes.visibilityValue.${recipe.requestedVisibility}`) })}
          </Tag>
        ) : null}
        {translationMissing ? (
          <Tag tone="missing" data-cy="company-submission-translation-missing">
            {t('admin.submissions.translationMissing')}
          </Tag>
        ) : null}
        <Tag tone="neutral" data-cy="company-submission-submitted">
          {t('admin.submissions.submittedOn', { date: formatDate(lang, recipe.updatedAt) })}
        </Tag>
      </div>

      <dl className={submissionStyles.facts} data-cy="company-submission-facts">
        <div>
          <dt>{t('admin.submissions.servings')}</dt>
          <dd>{recipe.baseServings}</dd>
        </div>
        <div>
          <dt>{t('admin.submissions.time')}</dt>
          <dd>{formatDuration(t, recipe.minutes)}</dd>
        </div>
        <div>
          <dt>{t('admin.recipe.course')}</dt>
          <dd>{recipe.course ? t(`course.${recipe.course}`) : t('admin.queue.noCourse')}</dd>
        </div>
        <div>
          <dt>{t('admin.recipe.cuisine')}</dt>
          <dd>{recipe.cuisine ? cuisineName(i18n, t, recipe.cuisine) : t('admin.queue.noCuisine')}</dd>
        </div>
      </dl>

      {awaitingDecision ? null : (
        <p className={styles.bannerInfo} role="status" data-cy="company-submission-not-pending">
          {t('admin.submissions.notPending')}
        </p>
      )}
      {hasVisibilityRequest && recipe.requestedVisibility !== null ? (
        <p className={styles.bannerInfo} role="status" data-cy="company-submission-visibility-request">
          {t('admin.submissions.visibilityRequestBanner', {
            from: t(`admin.recipes.visibilityValue.${recipe.visibility}`),
            to: t(`admin.recipes.visibilityValue.${recipe.requestedVisibility}`),
          })}
        </p>
      ) : null}
      {isRejected && recipe.moderationNote ? (
        <p className={submissionStyles.noteText} data-cy="company-submission-moderation-note">
          {recipe.moderationNote}
        </p>
      ) : null}
      {translationMissing && awaitingDecision ? (
        <p className={styles.bannerInfo} role="status" data-cy="company-submission-approve-blocked">
          {t('company.submissions.approveBlocked')}
        </p>
      ) : null}

      {message ? (
        <p className={styles.bannerError} role="alert" data-cy="company-submission-message">
          {message}
        </p>
      ) : null}

      <div className={submissionStyles.actions}>
        <Button
          variant="primary"
          size="lg"
          disabled={!awaitingDecision || translationMissing || busy}
          loading={approve.isPending}
          onClick={runApprove}
          data-cy="company-submission-approve"
        >
          {t(hasVisibilityRequest ? 'admin.submissions.approveChange' : 'company.submissions.approve')}
        </Button>
        {hasVisibilityRequest ? (
          <Button
            variant="outline"
            size="lg"
            disabled={busy}
            onClick={() => {
              setMessage(null);
              setDeclining(true);
            }}
            data-cy="company-submission-decline-visibility"
          >
            {t('admin.submissions.declineVisibility')}
          </Button>
        ) : null}
        <Button
          variant="outline"
          size="lg"
          disabled={!canReject || busy}
          onClick={() => {
            setMessage(null);
            setRejecting(true);
          }}
          data-cy="company-submission-reject"
        >
          {t('company.submissions.reject')}
        </Button>
      </div>

      <div className={styles.columns} data-cy="company-submission-languages">
        {LANGUAGES.map((code) => (
          <LanguageColumn key={code} recipe={recipe} code={code} cyPrefix="company-submission" />
        ))}
      </div>

      <Modal
        open={declining}
        onClose={closeDecline}
        title={t('admin.submissions.declineTitle')}
        description={t('admin.submissions.declineBody')}
        dirty={declineNote.trim() !== ''}
        confirmCloseWhenDirty
        data-cy="company-submission-decline-dialog"
      >
        <Textarea
          label={t('admin.submissions.noteLabel')}
          hint={t('admin.submissions.noteHint', { max: MAX_NOTE })}
          value={declineNote}
          onChange={(event) => {
            setDeclineNote(event.target.value);
            setDeclineNoteError(false);
          }}
          maxLength={MAX_NOTE}
          rows={5}
          {...(declineNoteError ? { error: t('admin.submissions.noteRequired') } : {})}
          data-cy="company-submission-decline-note"
        />
        <div className={styles.dialogActions}>
          <Button variant="dark" size="lg" loading={decline.isPending} onClick={runDecline} data-cy="company-submission-decline-confirm">
            {t('admin.submissions.declineConfirm')}
          </Button>
          <ModalCancel onClose={closeDecline} data-cy="company-submission-decline-cancel" />
        </div>
      </Modal>

      <Modal
        open={rejecting}
        onClose={closeReject}
        title={t('admin.submissions.rejectTitle')}
        description={t('admin.submissions.rejectBody')}
        dirty={note.trim() !== ''}
        confirmCloseWhenDirty
        data-cy="company-submission-reject-dialog"
      >
        <Textarea
          label={t('admin.submissions.noteLabel')}
          hint={t('admin.submissions.noteHint', { max: MAX_NOTE })}
          value={note}
          onChange={(event) => {
            setNote(event.target.value);
            setNoteError(false);
          }}
          maxLength={MAX_NOTE}
          rows={5}
          {...(noteError ? { error: t('admin.submissions.noteRequired') } : {})}
          data-cy="company-submission-note"
        />
        <div className={styles.dialogActions}>
          <Button variant="dark" size="lg" loading={reject.isPending} onClick={runReject} data-cy="company-submission-reject-confirm">
            {t('admin.submissions.rejectConfirm')}
          </Button>
          <ModalCancel onClose={closeReject} data-cy="company-submission-reject-cancel" />
        </div>
      </Modal>
    </div>
  );
}
