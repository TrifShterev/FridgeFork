import { keepPreviousData, useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState, type ReactNode, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import {
  getListAdminCommentsQueryKey,
  useDeleteAdminComment,
  useEditAdminComment,
  useHideComment,
  useListAdminComments,
  useRestoreComment,
  useUnhideComment,
} from '../../api/generated/endpoints/admin/admin';
import { getListRecipeCommentsQueryKey } from '../../api/generated/endpoints/comments/comments';
import type { AdminCommentDto } from '../../api/generated/model/adminCommentDto';
import { AdminCommentStatus } from '../../api/generated/model/adminCommentStatus';
import type { ListAdminCommentsParams } from '../../api/generated/model/listAdminCommentsParams';
import { isApiError } from '../../api/problem';
import { QueryErrorView } from '../../app/QueryErrorView';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Button } from '../../ui/Button/Button';
import { formatDateTime } from '../../ui/format';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { Tabs } from '../../ui/Tabs/Tabs';
import { Tag } from '../../ui/Tag/Tag';
import { Textarea } from '../../ui/Textarea/Textarea';
import { useToast } from '../../ui/Toast/toastContext';
import { AdminPager, ResultCount, SortSelect } from './AdminListControls';
import { sortedBy, useListTop } from './adminListHelpers';
import { describeAdminError } from './adminErrors';
import styles from './Admin.module.css';
import commentStyles from './AdminComments.module.css';
import userStyles from './AdminUsers.module.css';
import recipeStyles from './AdminRecipes.module.css';

const PAGE_SIZE = 20;
const MAX_LENGTH = 2000;
const EXCERPT_LENGTH = 300;
const STATUSES = [AdminCommentStatus.all, AdminCommentStatus.visible, AdminCommentStatus.hidden, AdminCommentStatus.deleted] as const;

function parseStatus(value: string | null): AdminCommentStatus {
  return STATUSES.find((status) => status === value) ?? AdminCommentStatus.all;
}

function excerpt(body: string): string {
  return body.length > EXCERPT_LENGTH ? `${body.slice(0, EXCERPT_LENGTH).trimEnd()}…` : body;
}

/** Reloads the admin list, and the public comments of the touched recipe, after any moderation action. */
function useRefreshAdminComments(): (recipeId: string) => Promise<unknown> {
  const queryClient = useQueryClient();
  return (recipeId) =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: [getListAdminCommentsQueryKey()[0]] }),
      queryClient.invalidateQueries({ queryKey: [getListRecipeCommentsQueryKey(recipeId)[0]] }),
    ]);
}

const COMMENT_SORTS = ['default', 'newest', 'oldest', 'author', 'recipe'] as const;
type CommentSort = (typeof COMMENT_SORTS)[number];

function toCommentSort(value: string | null): CommentSort {
  return COMMENT_SORTS.find((candidate) => candidate === value) ?? 'default';
}

function commentComparator(sort: CommentSort, collator: Intl.Collator): ((a: AdminCommentDto, b: AdminCommentDto) => number) | null {
  const author = (item: AdminCommentDto) => item.authorName ?? item.authorEmail ?? '';
  switch (sort) {
    case 'newest':
      return (a, b) => b.createdAt.localeCompare(a.createdAt);
    case 'oldest':
      return (a, b) => a.createdAt.localeCompare(b.createdAt);
    case 'author':
      return (a, b) => collator.compare(author(a), author(b));
    case 'recipe':
      return (a, b) => collator.compare(a.recipeTitle, b.recipeTitle);
    case 'default':
      return null;
  }
}

type Pending =
  | { kind: 'edit'; item: AdminCommentDto }
  | { kind: 'delete'; item: AdminCommentDto }
  | { kind: 'restore'; item: AdminCommentDto };

/** Admin → Comments: find, edit, hide, delete and restore comments (every action is audited on the server). */
export function CommentsPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const listTop = useListTop();
  const [searchParams, setSearchParams] = useSearchParams();
  const [pending, setPending] = useState<Pending | null>(null);

  const search = searchParams.get('q')?.trim() ?? '';
  const status = parseStatus(searchParams.get('status'));
  const page = Math.max(1, Number(searchParams.get('page')) || 1);
  const sort = toCommentSort(searchParams.get('sort'));

  // The search box keeps its own text so typing does not hit the API per key.
  const [searchText, setSearchText] = useState(search);
  const debouncedSearch = useDebouncedValue(searchText, 300);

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

  useEffect(() => {
    const trimmed = debouncedSearch.trim();
    if (trimmed === search) return;
    update({ q: trimmed });
    // Only the debounced text should trigger this; the URL value is what it is compared with.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [debouncedSearch]);

  const params: ListAdminCommentsParams = {
    page,
    pageSize: PAGE_SIZE,
    status,
    ...(search ? { q: search } : {}),
  };
  const list = useListAdminComments(params, { query: { placeholderData: keepPreviousData, staleTime: 15_000 } });
  const totalPages = list.data ? Math.max(1, Math.ceil(list.data.totalCount / list.data.pageSize)) : 1;

  let body: ReactNode;
  if (list.isPending) {
    body = (
      <SkeletonGroup label={t('common.loading')} className={styles.listSkeleton} data-cy="admin-comments-loading">
        <Skeleton shape="block" />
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
      <p className={styles.empty} data-cy="admin-comments-empty">
        {t('admin.comments.empty')}
      </p>
    );
  } else {
    body = (
      <>
        <ul className={styles.rows} data-cy="admin-comments-list" aria-busy={list.isPlaceholderData}>
          {sortedBy(list.data.items, commentComparator(sort, new Intl.Collator(lang))).map((item) => (
            <CommentRow
              key={item.id}
              item={item}
              onEdit={() => {
                setPending({ kind: 'edit', item });
              }}
              onDelete={() => {
                setPending({ kind: 'delete', item });
              }}
              onRestore={() => {
                setPending({ kind: 'restore', item });
              }}
            />
          ))}
        </ul>
        <AdminPager
          page={page}
          totalPages={totalPages}
          onPage={(next) => {
            update({ page: String(next) });
          }}
          onPaged={listTop.focusTop}
          data-cy="admin-comments"
        />
      </>
    );
  }

  const close = () => {
    setPending(null);
  };

  return (
    <div className={styles.page} data-cy="admin-comments">
      <h1 className={styles.title} data-cy="admin-comments-title">
        {t('admin.comments.title')}
      </h1>
      <p className={styles.lead}>{t('admin.comments.lead')}</p>

      <div className={styles.filters} role="search" data-cy="admin-comments-filters">
        <Input
          className={styles.filterSearch}
          label={t('admin.comments.search')}
          type="search"
          value={searchText}
          onChange={(event) => {
            setSearchText(event.target.value);
          }}
          autoComplete="off"
          maxLength={100}
          data-cy="admin-comments-filter-search"
        />
        <SortSelect<CommentSort>
          value={sort}
          options={COMMENT_SORTS.map((value) => ({ value, label: t(`admin.sort.${value}`) }))}
          onChange={(next) => {
            // Sorting is local to the page: keep the page number.
            update({ sort: next === 'default' ? null : next, page: String(page) });
          }}
          data-cy="admin-comments-sort"
        />
      </div>

      <ResultCount
        innerRef={listTop.ref}
        text={list.data ? t('admin.comments.count', { count: list.data.totalCount }) : ''}
        data-cy="admin-comments-count"
      />

      <Tabs<AdminCommentStatus>
        label={t('admin.comments.statusTabs')}
        value={status}
        onChange={(next) => {
          update({ status: next === AdminCommentStatus.all ? null : next });
        }}
        items={STATUSES.map((id) => ({ id, label: t(`admin.comments.status.${id}`), content: id === status ? body : null }))}
        tabDataCy="admin-comments-tab"
        data-cy="admin-comments-tabs"
      />

      <EditDialog item={pending?.kind === 'edit' ? pending.item : null} onClose={close} />
      <DeleteDialog item={pending?.kind === 'delete' ? pending.item : null} onClose={close} />
      <RestoreDialog item={pending?.kind === 'restore' ? pending.item : null} onClose={close} />
    </div>
  );
}

interface RowProps {
  item: AdminCommentDto;
  onEdit: () => void;
  onDelete: () => void;
  onRestore: () => void;
}

function CommentRow({ item, onEdit, onDelete, onRestore }: RowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const refresh = useRefreshAdminComments();
  const hide = useHideComment();
  const unhide = useUnhideComment();
  const busy = hide.isPending || unhide.isPending;

  const author = item.authorName ?? item.authorEmail ?? t('admin.comments.deletedUser');
  const visible = !item.isHidden && !item.isDeleted;

  const toggleHidden = () => {
    const mutation = item.isHidden ? unhide : hide;
    mutation.mutate(
      { id: item.id },
      {
        onSuccess: () => {
          toast.show({
            message: item.isHidden ? t('admin.comments.unhidden') : t('admin.comments.hidden'),
            tone: 'success',
            durationMs: 3000,
            'data-cy': 'admin-comments-done-toast',
          });
          void refresh(item.recipeId);
        },
        onError: (error) => {
          toast.show({ message: describeAdminError(t, error), tone: 'error', 'data-cy': 'admin-comments-error-toast' });
          void refresh(item.recipeId);
        },
      },
    );
  };

  return (
    <li className={styles.row} data-cy="admin-comments-row">
      <div className={styles.rowMain}>
        <p className={styles.rowTitle}>
          <Link
            to={`${paths.recipe(lang, item.recipeSlug)}#comment-${item.id}`}
            className={styles.inlineLink}
            data-cy="admin-comments-row-recipe"
          >
            {item.recipeTitle}
          </Link>
        </p>
        <p className={styles.rowMeta} data-cy="admin-comments-row-author">
          {author}
          {item.authorName !== null && item.authorEmail !== null ? ` · ${item.authorEmail}` : ''}
          {' · '}
          {formatDateTime(lang, item.createdAt)}
        </p>
        {/* Plain text only: comment text is never rendered as HTML. */}
        <p className={commentStyles.body} data-cy="admin-comments-row-body">
          {excerpt(item.body)}
        </p>
        <div className={recipeStyles.tags}>
          {visible ? (
            <Tag tone="success" data-cy="admin-comments-row-status-visible">
              {t('admin.comments.status.visible')}
            </Tag>
          ) : null}
          {item.isHidden ? (
            <Tag tone="notice" data-cy="admin-comments-row-status-hidden">
              {t('admin.comments.status.hidden')}
            </Tag>
          ) : null}
          {item.isDeleted ? (
            <Tag tone="missing" data-cy="admin-comments-row-status-deleted">
              {t('admin.comments.status.deleted')}
            </Tag>
          ) : null}
          {item.editedAt !== null ? (
            <Tag tone="neutral" data-cy="admin-comments-row-edited">
              {item.editedByAdmin ? t('admin.comments.editedByAdmin') : t('admin.comments.edited')}
            </Tag>
          ) : null}
          {item.replyToId !== null ? (
            <Tag tone="neutral" data-cy="admin-comments-row-reply">
              {t('admin.comments.reply')}
            </Tag>
          ) : null}
        </div>
      </div>
      <div className={commentStyles.actions}>
        <Button variant="outline" size="sm" onClick={onEdit} data-cy="admin-comments-edit">
          {t('admin.comments.edit')}
        </Button>
        {!item.isDeleted ? (
          <Button variant="outline" size="sm" loading={busy} onClick={toggleHidden} data-cy={item.isHidden ? 'admin-comments-unhide' : 'admin-comments-hide'}>
            {item.isHidden ? t('admin.comments.unhide') : t('admin.comments.hide')}
          </Button>
        ) : null}
        {item.isDeleted ? (
          <Button variant="outline" size="sm" onClick={onRestore} data-cy="admin-comments-restore">
            {t('admin.comments.restore')}
          </Button>
        ) : (
          <Button variant="outline" size="sm" onClick={onDelete} data-cy="admin-comments-delete">
            {t('admin.comments.delete')}
          </Button>
        )}
      </div>
    </li>
  );
}

interface DialogProps {
  item: AdminCommentDto | null;
  onClose: () => void;
}

function EditDialog({ item, onClose }: DialogProps) {
  const { t } = useTranslation();
  return (
    <Modal
      open={item !== null}
      onClose={onClose}
      title={t('admin.comments.editTitle')}
      description={t('admin.comments.editLead')}
      data-cy="admin-comments-edit-dialog"
    >
      {item ? <EditForm key={item.id} item={item} onClose={onClose} /> : null}
    </Modal>
  );
}

function EditForm({ item, onClose }: { item: AdminCommentDto; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefreshAdminComments();
  const edit = useEditAdminComment();
  const [text, setText] = useState(item.body);
  const [error, setError] = useState<string | null>(null);
  const trimmed = text.trim();

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (trimmed === '') {
      setError(t('admin.comments.errors.empty'));
      return;
    }
    setError(null);
    edit.mutate(
      { id: item.id, data: { body: trimmed } },
      {
        onSuccess: () => {
          toast.show({ message: t('admin.comments.saved'), tone: 'success', durationMs: 3000, 'data-cy': 'admin-comments-done-toast' });
          void refresh(item.recipeId);
          onClose();
        },
        onError: (failure) => {
          setError(isApiError(failure) && failure.status === 400 ? t('admin.comments.errors.invalid') : describeAdminError(t, failure));
        },
      },
    );
  };

  return (
    <form className={userStyles.form} onSubmit={submit} noValidate data-cy="admin-comments-edit-form">
      <Textarea
        label={t('admin.comments.bodyLabel')}
        value={text}
        rows={6}
        maxLength={MAX_LENGTH}
        onChange={(event) => {
          setText(event.target.value);
        }}
        hint={t('comments.counter', { count: text.length, max: MAX_LENGTH })}
        {...(error ? { error } : {})}
        data-cy="admin-comments-edit-input"
      />
      <div className={userStyles.formActions}>
        <Button variant="outline" onClick={onClose} disabled={edit.isPending} data-cy="admin-comments-edit-cancel">
          {t('common.cancel')}
        </Button>
        <Button type="submit" variant="primary" loading={edit.isPending} disabled={trimmed === ''} data-cy="admin-comments-edit-save">
          {t('admin.comments.save')}
        </Button>
      </div>
    </form>
  );
}

function DeleteDialog({ item, onClose }: DialogProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefreshAdminComments();
  const remove = useDeleteAdminComment();
  const [error, setError] = useState<string | null>(null);
  const cancelRef = useRef<HTMLButtonElement>(null);

  const close = () => {
    setError(null);
    onClose();
  };

  return (
    <Modal
      open={item !== null}
      onClose={close}
      title={t('admin.comments.deleteTitle')}
      description={t('admin.comments.deleteBody')}
      initialFocusRef={cancelRef}
      data-cy="admin-comments-delete-dialog"
    >
      {error ? (
        <p className={userStyles.formError} role="alert" data-cy="admin-comments-delete-error">
          {error}
        </p>
      ) : null}
      <div className={userStyles.formActions}>
        <Button ref={cancelRef} variant="outline" onClick={close} disabled={remove.isPending} data-cy="admin-comments-delete-cancel">
          {t('common.cancel')}
        </Button>
        <Button
          variant="danger"
          loading={remove.isPending}
          onClick={() => {
            if (item === null) return;
            remove.mutate(
              { id: item.id },
              {
                onSuccess: () => {
                  toast.show({ message: t('admin.comments.deleted'), tone: 'success', durationMs: 3000, 'data-cy': 'admin-comments-done-toast' });
                  void refresh(item.recipeId);
                  close();
                },
                onError: (failure) => {
                  setError(describeAdminError(t, failure));
                },
              },
            );
          }}
          data-cy="admin-comments-delete-confirm"
        >
          {t('admin.comments.deleteConfirm')}
        </Button>
      </div>
    </Modal>
  );
}

function RestoreDialog({ item, onClose }: DialogProps) {
  const { t } = useTranslation();
  const toast = useToast();
  const refresh = useRefreshAdminComments();
  const restore = useRestoreComment();
  const [error, setError] = useState<string | null>(null);

  const close = () => {
    setError(null);
    onClose();
  };

  return (
    <Modal
      open={item !== null}
      onClose={close}
      title={t('admin.comments.restoreTitle')}
      description={t('admin.comments.restoreBody')}
      data-cy="admin-comments-restore-dialog"
    >
      {error ? (
        <p className={userStyles.formError} role="alert" data-cy="admin-comments-restore-error">
          {error}
        </p>
      ) : null}
      <div className={userStyles.formActions}>
        <Button variant="outline" onClick={close} disabled={restore.isPending} data-cy="admin-comments-restore-cancel">
          {t('common.cancel')}
        </Button>
        <Button
          variant="dark"
          loading={restore.isPending}
          onClick={() => {
            if (item === null) return;
            restore.mutate(
              { id: item.id },
              {
                onSuccess: () => {
                  toast.show({ message: t('admin.comments.restored'), tone: 'success', durationMs: 3000, 'data-cy': 'admin-comments-done-toast' });
                  void refresh(item.recipeId);
                  close();
                },
                onError: (failure) => {
                  setError(describeAdminError(t, failure));
                },
              },
            );
          }}
          data-cy="admin-comments-restore-confirm"
        >
          {t('admin.comments.restoreConfirm')}
        </Button>
      </div>
    </Modal>
  );
}
