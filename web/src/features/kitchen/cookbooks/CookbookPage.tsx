import { useEffect, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, useNavigate, useParams } from 'react-router';
import { useDeleteMyCookbook, useUpdateMyCookbook } from '../../../api/generated/endpoints/me/me';
import type { CookbookDto } from '../../../api/generated/model/cookbookDto';
import type { KitchenTargetDto } from '../../../api/generated/model/kitchenTargetDto';
import { QueryErrorView } from '../../../app/QueryErrorView';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { toCourse } from '../../../ui/catalogue';
import { formatDuration } from '../../../ui/format';
import { ArrowDownIcon, ArrowUpIcon, BookIcon, ChevronLeftIcon, PlusIcon, TrashIcon } from '../../../ui/Icon/icons';
import { Input } from '../../../ui/Input/Input';
import { LockedFeature } from '../../../ui/LockedFeature/LockedFeature';
import { Modal } from '../../../ui/Modal/Modal';
import { TicketPhoto } from '../../../ui/RecipeTicket/TicketPhoto';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { mediaUrl } from '../../../api/http';
import { Textarea } from '../../../ui/Textarea/Textarea';
import { useToast } from '../../../ui/Toast/toastContext';
import { useUnsavedChangesGuard } from '../../../ui/UnsavedChanges/useUnsavedChangesGuard';
import { useCapabilities, useCurrentUser } from '../../auth/session';
import { RequireSignIn } from '../../userRecipes/RequireSignIn';
import { KitchenAddToList } from '../KitchenAddToList';
import { useInvalidateKitchen, useMyCookbook } from '../kitchenData';
import { useMenuTitle } from '../kitchenText';
import { UpsellCta } from '../../pro/UpsellPrompt';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { MAX_COOKBOOK_DESCRIPTION, MAX_COOKBOOK_NAME } from './cookbookLimits';
import { CookbookPickerModal } from './CookbookPickerModal';
import pageStyles from '../../dashboard/Dashboard.module.css';
import bookStyles from './CookbookPage.module.css';

/** One cookbook of My Kitchen (`/:lang/dashboard/cookbooks/:cookbookId`). Guests are sent to log in and come back. */
export function CookbookPage() {
  return (
    <RequireSignIn>
      <CookbookGate />
    </RequireSignIn>
  );
}

function PageSkeleton({ label }: { label: string }) {
  return (
    <SkeletonGroup label={label} className={pageStyles.page} data-cy="kitchen-cookbook-loading">
      <Skeleton shape="heading" width="md" />
      <Skeleton shape="block" />
      <Skeleton shape="block" />
    </SkeletonGroup>
  );
}

function CookbookGate() {
  const { t } = useTranslation();
  const user = useCurrentUser();
  const { canUseCookbooks } = useCapabilities();
  if (user === null) return <PageSkeleton label={t('common.loading')} />;
  if (!canUseCookbooks) {
    return (
      <div className={pageStyles.page}>
        <LockedFeature
          size="page"
          headingLevel="h1"
          icon={<BookIcon size={26} />}
          title={t('kitchen.cookbooks.lockedTitle')}
          body={t('kitchen.cookbooks.lockedPageBody')}
          actions={
            <UpsellCta showPrice data-cy="kitchen-cookbook-locked-pro" />
          }
          data-cy="kitchen-cookbook-locked"
        />
      </div>
    );
  }
  return <CookbookView />;
}

/** The recipes an entry stands for: the recipe itself, or the available courses of a menu. */
function entryRecipeIds(entry: KitchenTargetDto): string[] {
  if (entry.recipe) return [entry.recipe.recipeId];
  return entry.menu ? entry.menu.items.flatMap((item) => (item.recipe === null ? [] : [item.recipeId])) : [];
}

function entryTitle(entry: KitchenTargetDto, menuTitle: ReturnType<typeof useMenuTitle>): string | null {
  if (entry.recipe) return entry.recipe.title;
  if (entry.menu) return menuTitle(entry.menu);
  return null;
}

function CookbookView() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const { cookbookId = '' } = useParams();
  const query = useMyCookbook(cookbookId, cookbookId !== '');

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
  if (!query.data) return <PageSkeleton label={t('common.loading')} />;
  // Keyed by the cookbook only: a move or a removal refetches the book, and the editor merges the new server values
  // without remounting, so unsaved name or description edits and the keyboard focus stay.
  return <CookbookEditor key={query.data.id} book={query.data} lang={lang} />;
}

function CookbookEditor({ book, lang }: { book: CookbookDto; lang: ReturnType<typeof useLanguage> }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const menuTitle = useMenuTitle();
  const update = useUpdateMyCookbook();
  const remove = useDeleteMyCookbook();
  const serverDescription = book.description ?? '';
  const [name, setName] = useState(book.name);
  const [description, setDescription] = useState(serverDescription);
  // The server values the fields were last in step with. A refetch changes a field only when the user has not edited it.
  const [base, setBase] = useState({ name: book.name, description: serverDescription });
  if (base.name !== book.name || base.description !== serverDescription) {
    setBase({ name: book.name, description: serverDescription });
    if (name === base.name) setName(book.name);
    if (description === base.description) setDescription(serverDescription);
  }
  const detailsDirty = name !== base.name || description !== base.description;
  const guard = useUnsavedChangesGuard(detailsDirty);
  const entriesRef = useRef(book.entries);
  useEffect(() => {
    entriesRef.current = book.entries;
  }, [book.entries]);
  const [submitted, setSubmitted] = useState(false);
  const [picking, setPicking] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const deleteCancelRef = useRef<HTMLButtonElement>(null);
  const nameError = submitted && name.trim() === '' ? t('kitchen.cookbooks.nameRequired') : undefined;
  const busy = update.isPending;

  const write = (entries: readonly KitchenTargetDto[], onDone: () => void) => {
    update.mutate(
      {
        cookbookId: book.id,
        data: { name: book.name, description: book.description, entries: entries.map(({ kind, id }) => ({ kind, id })) },
      },
      {
        onSuccess: () => {
          invalidate('cookbooks');
          onDone();
        },
        onError: failed,
      },
    );
  };

  const move = (index: number, by: -1 | 1) => {
    const entries = [...book.entries];
    const a = entries[index];
    const b = entries[index + by];
    if (a === undefined || b === undefined) return;
    entries[index] = b;
    entries[index + by] = a;
    write(entries, () => undefined);
  };

  const onSaveDetails = (event: SyntheticEvent) => {
    event.preventDefault();
    setSubmitted(true);
    if (name.trim() === '') return;
    const trimmed = description.trim();
    update.mutate(
      {
        cookbookId: book.id,
        data: {
          name: name.trim(),
          description: trimmed === '' ? null : trimmed,
          entries: book.entries.map(({ kind, id }) => ({ kind, id })),
        },
      },
      {
        onSuccess: () => {
          invalidate('cookbooks');
          setBase({ name: name.trim(), description: trimmed });
          toast.show({ message: t('kitchen.cookbook.detailsSaved'), tone: 'success', 'data-cy': 'kitchen-cookbook-saved-toast' });
        },
        onError: failed,
      },
    );
  };

  return (
    <div className={pageStyles.page} data-cy="kitchen-cookbook-page">
      <Link to={paths.kitchen(lang, 'cookbooks')} className={`${styles.bannerLink} ${styles.back}`} data-cy="kitchen-cookbook-back">
        <ChevronLeftIcon /> {t('kitchen.cookbook.back')}
      </Link>
      <header className={styles.toolbar}>
        <div className={styles.toolbarText}>
          <h1 className={bookStyles.title} data-cy="kitchen-cookbook-title">
            {book.name}
          </h1>
          <p className={styles.muted} data-cy="kitchen-cookbook-count">
            {t('kitchen.cookbooks.entries', { count: book.entries.length })}
          </p>
        </div>
        <Button variant="outline" size="lg" iconStart={<TrashIcon />} onClick={() => { setConfirmDelete(true); }} data-cy="kitchen-cookbook-delete">
          {t('kitchen.cookbook.delete')}
        </Button>
      </header>

      <div className={bookStyles.open} data-cy="kitchen-cookbook-open">
      <form className={styles.form} onSubmit={onSaveDetails} noValidate data-cy="kitchen-cookbook-details">
        {detailsDirty ? (
          <p className={styles.muted} role="status" data-cy="kitchen-cookbook-unsaved">
            {t('kitchen.cookbook.unsaved')}
          </p>
        ) : null}
        <Input
          label={t('kitchen.cookbooks.name')}
          value={name}
          maxLength={MAX_COOKBOOK_NAME}
          onChange={(event) => {
            setName(event.target.value);
          }}
          {...(nameError ? { error: nameError } : {})}
          autoComplete="off"
          data-cy="kitchen-cookbook-name"
        />
        <Textarea
          label={t('kitchen.cookbooks.description')}
          value={description}
          maxLength={MAX_COOKBOOK_DESCRIPTION}
          onChange={(event) => {
            setDescription(event.target.value);
          }}
          data-cy="kitchen-cookbook-description"
        />
        <div className={styles.formActions}>
          <Button type="submit" variant="primary" size="lg" loading={busy} data-cy="kitchen-cookbook-save">
            {t('kitchen.cookbook.saveDetails')}
          </Button>
        </div>
      </form>

      <section className={styles.section} aria-labelledby="kitchen-cookbook-entries-title" data-cy="kitchen-cookbook-entries">
        <div className={styles.toolbar}>
          <h2 id="kitchen-cookbook-entries-title" className={bookStyles.h2}>
            {t('kitchen.cookbook.entriesTitle')}
          </h2>
          <Button
            variant="primary"
            size="md"
            iconStart={<PlusIcon />}
            onClick={() => {
              setPicking(true);
            }}
            data-cy="kitchen-cookbook-add"
          >
            {t('kitchen.cookbook.add')}
          </Button>
        </div>
        {book.entries.length === 0 ? (
          <p className={styles.lead} data-cy="kitchen-cookbook-empty">
            {t('kitchen.cookbook.empty')}
          </p>
        ) : (
          <ul className={bookStyles.entries}>
            {book.entries.map((entry, index) => {
              const title = entryTitle(entry, menuTitle);
              const shown = title ?? t('kitchen.cookbook.gone');
              const photoRecipe = entry.recipe ?? entry.menu?.items.find((item) => item.recipe !== null)?.recipe ?? null;
              const thumb = photoRecipe ? (
                <div className={bookStyles.thumb}>
                  <TicketPhoto imageUrl={mediaUrl(photoRecipe.imageUrl)} alt="" course={toCourse(photoRecipe.course)} seed={photoRecipe.slug} data-cy="kitchen-cookbook-entry-photo" />
                </div>
              ) : (
                <div className={bookStyles.thumb} aria-hidden="true" />
              );
              return (
                <li key={`${entry.kind}:${entry.id}`} className={bookStyles.entry} data-cy="kitchen-cookbook-entry">
                  {thumb}
                  <div className={styles.rowMain}>
                    <span className={title === null ? styles.gone : styles.rowTitle} data-cy={title === null ? 'kitchen-cookbook-entry-unavailable' : 'kitchen-cookbook-entry-title'}>
                      {entry.recipe ? (
                        <Link to={paths.recipe(lang, entry.recipe.slug)} data-cy="kitchen-cookbook-entry-link">
                          {shown}
                        </Link>
                      ) : (
                        shown
                      )}
                    </span>
                    {entry.recipe ? (
                      <span className={styles.muted}>
                        {t(`course.${toCourse(entry.recipe.course)}`)} · {formatDuration(t, entry.recipe.minutes)}
                      </span>
                    ) : null}
                    {entry.menu ? (
                      <span className={styles.muted}>
                        {t('kitchen.cookbook.menuKind')} ·{' '}
                        {entry.menu.items.map((item, i) => (
                          <span key={item.recipeId}>
                            {i > 0 ? ' · ' : null}
                            {item.recipe ? (
                              <Link to={paths.recipe(lang, item.recipe.slug)} data-cy="kitchen-cookbook-menu-recipe">
                                {item.recipe.title}
                              </Link>
                            ) : (
                              t('dashboard.menuDishGone')
                            )}
                          </span>
                        ))}
                      </span>
                    ) : null}
                  </div>
                  <div className={bookStyles.controls}>
                    <KitchenAddToList
                      recipeIds={entryRecipeIds(entry)}
                      title={shown}
                      data-cy="kitchen-cookbook-entry-add-to-list"
                    />
                    <Button
                      variant="outline"
                      size="md"
                      disabled={busy || index === 0}
                      aria-label={t('kitchen.cookbook.moveUp', { title: shown })}
                      onClick={() => {
                        move(index, -1);
                      }}
                      data-cy="kitchen-cookbook-entry-up"
                    >
                      <ArrowUpIcon />
                    </Button>
                    <Button
                      variant="outline"
                      size="md"
                      disabled={busy || index === book.entries.length - 1}
                      aria-label={t('kitchen.cookbook.moveDown', { title: shown })}
                      onClick={() => {
                        move(index, 1);
                      }}
                      data-cy="kitchen-cookbook-entry-down"
                    >
                      <ArrowDownIcon />
                    </Button>
                    <Button
                      variant="outline"
                      size="md"
                      disabled={busy}
                      aria-label={t('kitchen.cookbook.removeEntry', { title: shown })}
                      onClick={() => {
                        write(
                          book.entries.filter((candidate) => candidate !== entry),
                          () => {
                            toast.show({
                              message: t('kitchen.cookbook.entryRemoved'),
                              tone: 'success',
                              'data-cy': 'kitchen-cookbook-entry-removed-toast',
                              ...(title === null
                                ? {}
                                : {
                                    action: {
                                      label: t('common.undo'),
                                      onClick: () => {
                                        // Back at the old position, into whatever the cookbook holds now.
                                        const current = entriesRef.current;
                                        if (current.some((candidate) => candidate.kind === entry.kind && candidate.id === entry.id)) return;
                                        const restored = [...current];
                                        restored.splice(Math.min(index, restored.length), 0, entry);
                                        write(restored, () => undefined);
                                      },
                                    },
                                  }),
                            });
                          },
                        );
                      }}
                      data-cy="kitchen-cookbook-entry-remove"
                    >
                      <TrashIcon />
                    </Button>
                  </div>
                </li>
              );
            })}
          </ul>
        )}
      </section>
      </div>

      {guard.dialog}

      {picking ? (
        <CookbookPickerModal
          book={book}
          onClose={() => {
            setPicking(false);
          }}
        />
      ) : null}

      {confirmDelete ? (
        <Modal
          open
          onClose={() => {
            setConfirmDelete(false);
          }}
          title={t('kitchen.cookbook.deleteTitle')}
          description={t('kitchen.cookbook.deleteBody', { name: book.name })}
          initialFocusRef={deleteCancelRef}
          data-cy="kitchen-cookbook-delete-confirm"
        >
          <div className={styles.formActions}>
            <Button
              ref={deleteCancelRef}
              variant="ghost"
              size="lg"
              onClick={() => {
                setConfirmDelete(false);
              }}
              data-cy="kitchen-cookbook-delete-cancel"
            >
              {t('common.cancel')}
            </Button>
            <Button
              variant="danger"
              size="lg"
              loading={remove.isPending}
              onClick={() => {
                remove.mutate(
                  { cookbookId: book.id },
                  {
                    onSuccess: () => {
                      invalidate('cookbooks');
                      toast.show({ message: t('kitchen.cookbook.deleted'), tone: 'success', 'data-cy': 'kitchen-cookbook-deleted-toast' });
                      guard.allowNavigation();
                      void navigate(paths.kitchen(lang, 'cookbooks'));
                    },
                    onError: failed,
                  },
                );
              }}
              data-cy="kitchen-cookbook-delete-yes"
            >
              {t('kitchen.cookbook.deleteConfirm')}
            </Button>
          </div>
        </Modal>
      ) : null}
    </div>
  );
}
