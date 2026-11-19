import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import {
  getGetAdminRecipeQueryKey,
  useApproveUserSubmission,
  useDeclineUserSubmissionVisibility,
  useGetAdminRecipe,
  useRejectUserSubmission,
  useRetryUserSubmissionTranslation,
} from '../../api/generated/endpoints/admin/admin';
import type { AdminRecipeResponse } from '../../api/generated/model/adminRecipeResponse';
import { Language } from '../../api/generated/model/language';
import { Origin } from '../../api/generated/model/origin';
import { Visibility } from '../../api/generated/model/visibility';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { cuisineName } from '../../lib/cuisine';
import { formatQuantity } from '../../lib/quantity';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { formatDate, formatDuration } from '../../ui/format';
import { ChevronLeftIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { ModalCancel } from '../../ui/Modal/ModalCancel';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tag } from '../../ui/Tag/Tag';
import { Textarea } from '../../ui/Textarea/Textarea';
import { useToast } from '../../ui/Toast/toastContext';
import { describeUserRecipeError } from '../userRecipes/userRecipeErrors';
import styles from './Admin.module.css';
import submissionStyles from './Submissions.module.css';

const LANGUAGES = [Language.bg, Language.en, Language.fi] as const;
const MAX_NOTE = 1000;

/** Refreshes every admin list and detail query after a decision. */
function invalidateAdmin(queryClient: ReturnType<typeof useQueryClient>) {
  void queryClient.invalidateQueries({
    predicate: (query) => typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/v1/admin/'),
  });
}

/** Submission review (`/:lang/admin/review/submissions/:id`): the user recipe in all three languages, with approve, reject and retry. */
export function SubmissionReviewPage() {
  const { t } = useTranslation();
  const { id = '' } = useParams();
  const recipeQuery = useGetAdminRecipe(id, { query: { enabled: id !== '', staleTime: 0 } });

  if (recipeQuery.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="admin-submission-loading">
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
  const [message, setMessage] = useState<{ tone: 'success' | 'error'; text: string } | null>(null);
  const [rejecting, setRejecting] = useState(false);
  const [note, setNote] = useState('');
  const [noteError, setNoteError] = useState(false);
  const [retranslating, setRetranslating] = useState(false);
  const [declining, setDeclining] = useState(false);
  const [declineNote, setDeclineNote] = useState('');
  const [declineNoteError, setDeclineNoteError] = useState(false);

  const ifMatch = { request: { headers: { 'If-Match': recipe.etag } } };
  const approve = useApproveUserSubmission(ifMatch);
  const reject = useRejectUserSubmission(ifMatch);
  const decline = useDeclineUserSubmissionVisibility(ifMatch);
  const retry = useRetryUserSubmissionTranslation();

  const source = recipe.translations.find((entry) => entry.lang === recipe.sourceLang) ?? recipe.translations[0];
  const present = new Set(recipe.translations.map((entry) => entry.lang));
  const translationMissing = LANGUAGES.some((code) => !present.has(code));
  const isUserRecipe = recipe.origin === Origin.user;
  const isPending = recipe.visibility === Visibility.pending;
  const isRejected = recipe.visibility === Visibility.rejected;
  // Pending and rejected recipes can still be edited, re-translated and approved; only pending ones can be rejected.
  // An approved recipe with an open request is in the queue too: approve the change or decline it.
  const hasVisibilityRequest =
    isUserRecipe && !isPending && !isRejected && recipe.requestedVisibility !== null;
  // A pending or rejected submission also carries the author's chosen visibility: shown as plain info, not as a change.
  const showRequestedVisibility = isUserRecipe && recipe.requestedVisibility !== null;
  const awaitingDecision = isUserRecipe && (isPending || isRejected || hasVisibilityRequest);
  const canEditRecipe = isUserRecipe && (isPending || isRejected);
  const canReject = isUserRecipe && isPending;
  const busy = approve.isPending || reject.isPending || retry.isPending || decline.isPending;

  const failed = (failure: unknown) => {
    setRejecting(false);
    setDeclining(false);
    setRetranslating(false);
    setMessage({ tone: 'error', text: describeUserRecipeError(t, lang, failure) });
    // A stale version or a changed state: load the latest one so the next try works.
    invalidateAdmin(queryClient);
  };

  const runApprove = () => {
    setMessage(null);
    approve.mutate(
      { id: recipe.id },
      {
        onSuccess: (saved) => {
          queryClient.setQueryData(getGetAdminRecipeQueryKey(saved.id), saved);
          invalidateAdmin(queryClient);
          toast.show({ message: t(hasVisibilityRequest ? 'admin.submissions.changeApproved' : 'admin.submissions.approved'), tone: 'success', 'data-cy': 'admin-submission-toast' });
          void navigate(paths.adminSubmissions(lang));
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
      { id: recipe.id, data: { note: trimmed } },
      {
        onSuccess: (saved) => {
          queryClient.setQueryData(getGetAdminRecipeQueryKey(saved.id), saved);
          invalidateAdmin(queryClient);
          setRejecting(false);
          toast.show({ message: t('admin.submissions.rejected'), tone: 'success', 'data-cy': 'admin-submission-toast' });
          void navigate(paths.adminSubmissions(lang));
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
      { id: recipe.id, data: { note: trimmed } },
      {
        onSuccess: (saved) => {
          queryClient.setQueryData(getGetAdminRecipeQueryKey(saved.id), saved);
          invalidateAdmin(queryClient);
          setDeclining(false);
          toast.show({ message: t('admin.submissions.declined'), tone: 'success', 'data-cy': 'admin-submission-toast' });
          void navigate(paths.adminSubmissions(lang));
        },
        onError: failed,
      },
    );
  };

  const closeDecline = () => {
    setDeclining(false);
    setDeclineNoteError(false);
  };

  const runRetry = (force: boolean) => {
    setMessage(null);
    retry.mutate(
      force ? { id: recipe.id, params: { force: true } } : { id: recipe.id },
      {
        onSuccess: (saved) => {
          queryClient.setQueryData(getGetAdminRecipeQueryKey(saved.id), saved);
          invalidateAdmin(queryClient);
          setRetranslating(false);
          setMessage({ tone: 'success', text: t(force ? 'admin.submissions.retranslated' : 'admin.submissions.retried') });
        },
        onError: failed,
      },
    );
  };

  const closeReject = () => {
    setRejecting(false);
    setNoteError(false);
  };

  return (
    <div className={styles.page} data-cy="admin-submission">
      <Link to={paths.adminSubmissions(lang)} className={styles.back} data-cy="admin-submission-back">
        <ChevronLeftIcon />
        {t('admin.submissions.back')}
      </Link>
      <h1 className={styles.title} data-cy="admin-submission-title">
        {source?.title ?? recipe.slug}
      </h1>

      <div className={submissionStyles.tags}>
        <Tag tone={isPending ? 'notice' : 'neutral'} data-cy="admin-submission-status">
          {t(`admin.recipes.visibilityValue.${recipe.visibility}`)}
        </Tag>
        {showRequestedVisibility && recipe.requestedVisibility !== null ? (
          <Tag tone="notice" data-cy="admin-submission-requested-visibility">
            {t('admin.submissions.requestedVisibility', { visibility: t(`admin.recipes.visibilityValue.${recipe.requestedVisibility}`) })}
          </Tag>
        ) : null}
        {translationMissing ? (
          <Tag tone="missing" data-cy="admin-submission-translation-missing">
            {t('admin.submissions.translationMissing')}
          </Tag>
        ) : null}
        <Tag tone="neutral" data-cy="admin-submission-submitted">
          {t('admin.submissions.submittedOn', { date: formatDate(lang, recipe.updatedAt) })}
        </Tag>
      </div>

      <dl className={submissionStyles.facts} data-cy="admin-submission-facts">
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

      {isUserRecipe ? null : (
        <p className={styles.bannerInfo} role="status" data-cy="admin-submission-not-user">
          {t('admin.submissions.notUserRecipe')}
        </p>
      )}
      {isUserRecipe && !awaitingDecision ? (
        <p className={styles.bannerInfo} role="status" data-cy="admin-submission-not-pending">
          {t('admin.submissions.notPending')}
        </p>
      ) : null}
      {hasVisibilityRequest && recipe.requestedVisibility !== null ? (
        <p className={styles.bannerInfo} role="status" data-cy="admin-submission-visibility-request">
          {t('admin.submissions.visibilityRequestBanner', {
            from: t(`admin.recipes.visibilityValue.${recipe.visibility}`),
            to: t(`admin.recipes.visibilityValue.${recipe.requestedVisibility}`),
          })}
        </p>
      ) : null}
      {recipe.visibility === Visibility.rejected && recipe.moderationNote ? (
        <p className={submissionStyles.noteText} data-cy="admin-submission-moderation-note">
          {recipe.moderationNote}
        </p>
      ) : null}
      {translationMissing && awaitingDecision ? (
        <p className={styles.bannerInfo} role="status" data-cy="admin-submission-approve-blocked">
          {t('admin.submissions.approveBlocked')}
        </p>
      ) : null}

      {message ? (
        <p
          className={message.tone === 'error' ? styles.bannerError : styles.bannerSuccess}
          role={message.tone === 'error' ? 'alert' : 'status'}
          data-cy="admin-submission-message"
        >
          {message.text}
        </p>
      ) : null}

      <div className={submissionStyles.actions}>
        <Button
          variant="primary"
          size="lg"
          disabled={!awaitingDecision || translationMissing || busy}
          loading={approve.isPending}
          onClick={runApprove}
          data-cy="admin-submission-approve"
        >
          {t(hasVisibilityRequest ? 'admin.submissions.approveChange' : 'admin.submissions.approve')}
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
            data-cy="admin-submission-decline-visibility"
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
          data-cy="admin-submission-reject"
        >
          {t('admin.submissions.reject')}
        </Button>
        {canEditRecipe ? (
          <ButtonLink
            to={paths.adminRecipeEditFromSubmission(lang, recipe.id)}
            variant="outline"
            size="lg"
            data-cy="admin-submission-edit"
          >
            {t('admin.submissions.edit')}
          </ButtonLink>
        ) : null}
        {translationMissing && canEditRecipe ? (
          <Button
            variant="outline"
            size="lg"
            disabled={busy}
            loading={retry.isPending}
            onClick={() => {
              runRetry(false);
            }}
            data-cy="admin-submission-retry"
          >
            {t('admin.submissions.retry')}
          </Button>
        ) : null}
        {!translationMissing && canEditRecipe ? (
          <Button
            variant="outline"
            size="lg"
            disabled={busy}
            onClick={() => {
              setMessage(null);
              setRetranslating(true);
            }}
            data-cy="admin-submission-retranslate"
          >
            {t('admin.submissions.retranslate')}
          </Button>
        ) : null}
      </div>

      <div className={styles.columns} data-cy="admin-submission-languages">
        {LANGUAGES.map((code) => (
          <LanguageColumn key={code} recipe={recipe} code={code} />
        ))}
      </div>

      <Modal
        open={retranslating}
        onClose={() => {
          setRetranslating(false);
        }}
        title={t('admin.submissions.retranslateTitle')}
        description={t('admin.submissions.retranslateBody')}
        data-cy="admin-submission-retranslate-dialog"
      >
        <div className={styles.dialogActions}>
          <Button
            variant="dark"
            size="lg"
            loading={retry.isPending}
            onClick={() => {
              runRetry(true);
            }}
            data-cy="admin-submission-retranslate-confirm"
          >
            {t('admin.submissions.retranslateConfirm')}
          </Button>
          <Button
            variant="ghost"
            size="lg"
            onClick={() => {
              setRetranslating(false);
            }}
            data-cy="admin-submission-retranslate-cancel"
          >
            {t('common.cancel')}
          </Button>
        </div>
      </Modal>

      <Modal
        open={declining}
        onClose={closeDecline}
        title={t('admin.submissions.declineTitle')}
        description={t('admin.submissions.declineBody')}
        dirty={declineNote.trim() !== ''}
        confirmCloseWhenDirty
        data-cy="admin-submission-decline-dialog"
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
          data-cy="admin-submission-decline-note"
        />
        <div className={styles.dialogActions}>
          <Button variant="dark" size="lg" loading={decline.isPending} onClick={runDecline} data-cy="admin-submission-decline-confirm">
            {t('admin.submissions.declineConfirm')}
          </Button>
          <ModalCancel onClose={closeDecline} data-cy="admin-submission-decline-cancel" />
        </div>
      </Modal>

      <Modal
        open={rejecting}
        onClose={closeReject}
        title={t('admin.submissions.rejectTitle')}
        description={t('admin.submissions.rejectBody')}
        dirty={note.trim() !== ''}
        confirmCloseWhenDirty
        data-cy="admin-submission-reject-dialog"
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
          data-cy="admin-submission-note"
        />
        <div className={styles.dialogActions}>
          <Button variant="dark" size="lg" loading={reject.isPending} onClick={runReject} data-cy="admin-submission-reject-confirm">
            {t('admin.submissions.rejectConfirm')}
          </Button>
          <ModalCancel onClose={closeReject} data-cy="admin-submission-reject-cancel" />
        </div>
      </Modal>
    </div>
  );
}

function textFor(texts: readonly { lang: Language; text: string }[], code: Language): string {
  return texts.find((entry) => entry.lang === code)?.text ?? '';
}

/** One language of a submission: title, description, ingredients and steps. Also used by the company review page (own selector prefix). */
export function LanguageColumn({ recipe, code, cyPrefix = 'admin-submission' }: { recipe: AdminRecipeResponse; code: Language; cyPrefix?: string }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const translation = recipe.translations.find((entry) => entry.lang === code);

  if (!translation) {
    return (
      <section className={styles.editor} aria-labelledby={`${cyPrefix}-${code}-heading`} data-cy={`${cyPrefix}-${code}`}>
        <header className={styles.editorHeader}>
          <h2 id={`${cyPrefix}-${code}-heading`} className={styles.editorTitle}>
            {t(`language.${code}`)}
          </h2>
          <Tag tone="missing" data-cy={`${cyPrefix}-${code}-status`}>
            {t('admin.submissions.missingLanguage')}
          </Tag>
        </header>
        <p className={styles.hint} data-cy={`${cyPrefix}-${code}-empty`}>
          {t('admin.submissions.missingLanguageBody')}
        </p>
      </section>
    );
  }

  return (
    <section className={styles.editor} aria-labelledby={`${cyPrefix}-${code}-heading`} data-cy={`${cyPrefix}-${code}`}>
      <header className={styles.editorHeader}>
        <h2 id={`${cyPrefix}-${code}-heading`} className={styles.editorTitle}>
          {code === recipe.sourceLang
            ? t('admin.recipe.sourceHeading', { language: t(`language.${code}`) })
            : t(`language.${code}`)}
        </h2>
        <Tag tone={translation.status === 'source' ? 'neutral' : 'notice'} data-cy={`${cyPrefix}-${code}-status`}>
          {t(`admin.status.${translation.status}`)}
        </Tag>
      </header>
      <p className={styles.sourceTitle} data-cy={`${cyPrefix}-${code}-title`}>
        {translation.title}
      </p>
      {translation.description ? <p data-cy={`${cyPrefix}-${code}-description`}>{translation.description}</p> : null}

      <h3 className={styles.legend}>{t('admin.recipe.ingredients')}</h3>
      <ul className={submissionStyles.ingredients} data-cy={`${cyPrefix}-${code}-ingredients`}>
        {recipe.ingredients.map((ingredient) => {
          const name =
            ingredient.productNames.find((entry) => entry.lang === code)?.name ??
            ingredient.productNames.find((entry) => entry.lang === recipe.sourceLang)?.name ??
            ingredient.productId;
          const quantity = formatQuantity(t, lang, ingredient.quantity);
          const lineNote = textFor(ingredient.notes, code);
          return (
            <li key={ingredient.ingredientId} data-cy={`${cyPrefix}-${code}-ingredient`}>
              <span>{[quantity, name].filter((part) => part !== '').join(' ')}</span>
              {ingredient.isOptional ? <span className={styles.hint}> ({t('admin.submissions.optional')})</span> : null}
              {lineNote === '' ? null : <span className={styles.hint}> — {lineNote}</span>}
            </li>
          );
        })}
      </ul>

      <h3 className={styles.legend}>{t('admin.recipe.steps')}</h3>
      <ol className={styles.sourceSteps} data-cy={`${cyPrefix}-${code}-steps`}>
        {recipe.steps.map((step) => (
          <li key={step.order} data-cy={`${cyPrefix}-${code}-step`}>
            {textFor(step.texts, code)}
          </li>
        ))}
      </ol>
    </section>
  );
}
