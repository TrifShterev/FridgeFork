import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import {
  useApproveTranslations,
  usePreviewTranslationApproval,
  useReloadCatalogue,
  useUndoApprovalBatch,
} from '../../api/generated/endpoints/admin/admin';
import type { ApprovalFilterDto } from '../../api/generated/model/approvalFilterDto';
import type { ApprovalResultResponse } from '../../api/generated/model/approvalResultResponse';
import { ApprovalAction } from '../../api/generated/model/approvalAction';
import { ApprovalScope } from '../../api/generated/model/approvalScope';
import { Language } from '../../api/generated/model/language';
import type { ReviewQueueItemDto } from '../../api/generated/model/reviewQueueItemDto';
import { TranslationStatus } from '../../api/generated/model/translationStatus';
import { isApiError } from '../../api/problem';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import styles from './Admin.module.css';
import { describeAdminError } from './adminErrors';

type ReviewLangFilter = Language | 'all';

export interface BulkApprovePanelProps {
  selected: readonly ReviewQueueItemDto[];
  reviewLang: ReviewLangFilter;
  filter: ApprovalFilterDto;
}

type Confirm = { scope: 'filter' | 'all' | 'selection'; count: number } | null;

/** The languages an approval covers: the reviewed language, or all three when the queue shows all. */
function approvalLangs(reviewLang: ReviewLangFilter): Language[] {
  return reviewLang === 'all' ? [Language.bg, Language.en, Language.fi] : [reviewLang];
}

/** Drafts the selection holds in the given languages: the count the server must agree with. */
function selectionDraftCount(selected: readonly ReviewQueueItemDto[], langs: readonly Language[]): number {
  let count = 0;
  for (const item of selected) {
    for (const translation of item.translations) {
      if (langs.includes(translation.lang) && translation.status === TranslationStatus.draft) count++;
    }
  }
  return count;
}

/**
 * Bulk approval: approve the selection directly; approve everything matching the filter after a count
 * confirmation (from the preview); approve everything after typing a confirmation word. Every approval
 * can be undone from the result banner.
 */
export function BulkApprovePanel({ selected, reviewLang, filter }: BulkApprovePanelProps) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const langs = approvalLangs(reviewLang);
  const preview = usePreviewTranslationApproval();
  const approve = useApproveTranslations();
  const undo = useUndoApprovalBatch();
  const reload = useReloadCatalogue();
  const [confirm, setConfirm] = useState<Confirm>(null);
  const [typed, setTyped] = useState('');
  const [result, setResult] = useState<ApprovalResultResponse | null>(null);
  const [notice, setNotice] = useState<{ tone: 'info' | 'error'; message: string } | null>(null);

  const confirmWord = t('admin.bulk.confirmWord');
  const typedOk = typed.trim().toLocaleUpperCase() === confirmWord.toLocaleUpperCase();

  const refresh = () =>
    queryClient.invalidateQueries({
      predicate: (query) => typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/v1/admin/'),
    });

  const runApprove = (scope: ApprovalScope, expectedCount: number, recipeIds: string[] | null) => {
    setNotice(null);
    approve.mutate(
      {
        data: {
          scope,
          langs,
          recipeIds,
          filter: scope === ApprovalScope.filter ? filter : null,
          expectedCount,
        },
      },
      {
        onSuccess: (response) => {
          setConfirm(null);
          setTyped('');
          setResult(response);
          void refresh();
        },
        onError: (failure) => {
          setConfirm(null);
          setTyped('');
          setNotice({ tone: 'error', message: describeAdminError(t, failure) });
          void refresh(); // the counts on screen are stale when the server disagreed
        },
      },
    );
  };

  const approveSelection = () => {
    const expected = selectionDraftCount(selected, langs);
    if (expected === 0) {
      setNotice({ tone: 'info', message: t('admin.bulk.nothingToApprove') });
      return;
    }
    // Approving publishes translations: ask first (the result banner still offers Undo).
    setConfirm({ scope: 'selection', count: expected });
  };

  const startPreview = (scope: 'filter' | 'all') => {
    setNotice(null);
    preview.mutate(
      {
        data: {
          action: ApprovalAction.approve,
          scope,
          langs,
          recipeIds: null,
          filter: scope === 'filter' ? filter : null,
        },
      },
      {
        onSuccess: ({ count }) => {
          if (count === 0) setNotice({ tone: 'info', message: t('admin.bulk.nothingToApprove') });
          else setConfirm({ scope, count });
        },
        onError: (failure) => {
          setNotice({ tone: 'error', message: describeAdminError(t, failure) });
        },
      },
    );
  };

  const closeConfirm = () => {
    setConfirm(null);
    setTyped('');
  };

  const undoBatch = (batchId: string) => {
    undo.mutate(
      { batchId },
      {
        onSuccess: (response) => {
          setResult(null);
          setNotice({ tone: 'info', message: t('admin.bulk.undone', { count: response.count }) });
          void refresh();
        },
        onError: (failure) => {
          if (isApiError(failure) && failure.status === 409 && failure.problem.code === 'batch-already-undone') {
            setResult(null);
            setNotice({ tone: 'info', message: t('admin.bulk.alreadyUndone') });
          } else {
            setNotice({ tone: 'error', message: describeAdminError(t, failure) });
          }
        },
      },
    );
  };

  const busy = approve.isPending || preview.isPending;
  const langLabel = langs.map((lang) => t(`language.${lang}`)).join(' + ');

  return (
    <section className={styles.bulk} aria-label={t('admin.bulk.title')} data-cy="admin-bulk">
      <div className={styles.bulkActions}>
        <Button
          variant="primary"
          size="md"
          disabled={selected.length === 0 || busy}
          loading={approve.isPending && confirm === null}
          onClick={approveSelection}
          data-cy="admin-bulk-approve-selected"
        >
          {t('admin.bulk.approveSelected', { count: selected.length, langs: langLabel })}
        </Button>
        <Button
          variant="outline"
          size="md"
          disabled={busy}
          loading={preview.isPending && preview.variables.data.scope === ApprovalScope.filter}
          onClick={() => {
            startPreview(ApprovalScope.filter);
          }}
          data-cy="admin-bulk-approve-filter"
        >
          {t('admin.bulk.approveFilter', { langs: langLabel })}
        </Button>
        <Button
          variant="dark"
          size="md"
          disabled={busy}
          loading={preview.isPending && preview.variables.data.scope === ApprovalScope.all}
          onClick={() => {
            startPreview(ApprovalScope.all);
          }}
          data-cy="admin-bulk-approve-all"
        >
          {t('admin.bulk.approveAll', { langs: langLabel })}
        </Button>
      </div>

      {notice ? (
        <p
          className={notice.tone === 'error' ? styles.bannerError : styles.bannerInfo}
          role={notice.tone === 'error' ? 'alert' : 'status'}
          data-cy="admin-bulk-notice"
        >
          {notice.message}
        </p>
      ) : null}

      {result ? (
        <div className={styles.bannerSuccess} role="status" data-cy="admin-bulk-result">
          <p data-cy="admin-bulk-result-text">
            {t('admin.bulk.result', { count: result.count, recipes: result.recipeCount })}
          </p>
          {!result.catalogueUpdated ? (
            <p className={styles.warnText} data-cy="admin-bulk-catalogue-warning">
              {t('admin.bulk.catalogueNotUpdated')}
            </p>
          ) : null}
          <div className={styles.bannerActions}>
            {result.batchId ? (
              <Button
                variant="outline"
                size="sm"
                loading={undo.isPending}
                onClick={() => {
                  if (result.batchId) undoBatch(result.batchId);
                }}
                data-cy="admin-bulk-undo"
              >
                {t('admin.bulk.undo')}
              </Button>
            ) : null}
            {!result.catalogueUpdated ? (
              <Button
                variant="outline"
                size="sm"
                loading={reload.isPending}
                onClick={() => {
                  reload.mutate(undefined, {
                    onSuccess: () => {
                      setResult({ ...result, catalogueUpdated: true });
                    },
                    onError: (failure) => {
                      setNotice({ tone: 'error', message: describeAdminError(t, failure) });
                    },
                  });
                }}
                data-cy="admin-bulk-reload-catalogue"
              >
                {t('admin.bulk.reloadCatalogue')}
              </Button>
            ) : null}
            <Button
              variant="ghost"
              size="sm"
              onClick={() => {
                setResult(null);
              }}
              data-cy="admin-bulk-result-dismiss"
            >
              {t('common.close')}
            </Button>
          </div>
        </div>
      ) : null}

      <Modal
        open={confirm !== null}
        onClose={closeConfirm}
        title={
          confirm?.scope === 'all'
            ? t('admin.bulk.confirmAllTitle')
            : confirm?.scope === 'selection'
              ? t('admin.bulk.confirmSelectionTitle')
              : t('admin.bulk.confirmFilterTitle')
        }
        description={
          confirm
            ? confirm.scope === 'selection'
              ? t('admin.bulk.confirmSelectionBody', { recipes: selected.length, count: confirm.count, langs: langLabel })
              : t(confirm.scope === 'all' ? 'admin.bulk.confirmAllBody' : 'admin.bulk.confirmFilterBody', {
                  count: confirm.count,
                  langs: langLabel,
                })
            : undefined
        }
        data-cy="admin-bulk-confirm"
      >
        {confirm?.scope === 'all' ? (
          <Input
            label={t('admin.bulk.typeToConfirm', { word: confirmWord })}
            value={typed}
            onChange={(event) => {
              setTyped(event.target.value);
            }}
            autoComplete="off"
            data-cy="admin-bulk-confirm-input"
          />
        ) : null}
        <p className={styles.confirmCount} data-cy="admin-bulk-confirm-count">
          {confirm ? t('admin.bulk.willApprove', { count: confirm.count }) : null}
        </p>
        <div className={styles.dialogActions}>
          <Button
            variant="primary"
            size="lg"
            block
            disabled={confirm?.scope === 'all' && !typedOk}
            loading={approve.isPending}
            onClick={() => {
              if (!confirm) return;
              if (confirm.scope === 'selection') {
                runApprove(
                  ApprovalScope.selection,
                  confirm.count,
                  selected.map((item) => item.recipeId),
                );
              } else runApprove(confirm.scope, confirm.count, null);
            }}
            data-cy="admin-bulk-confirm-submit"
          >
            {t('admin.bulk.confirmSubmit')}
          </Button>
          <Button variant="ghost" size="md" block onClick={closeConfirm} data-cy="admin-bulk-confirm-cancel">
            {t('admin.bulk.cancel')}
          </Button>
        </div>
      </Modal>
    </section>
  );
}
