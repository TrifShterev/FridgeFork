import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import {
  getGetDashboardQueryKey,
  getListMyRecipesQueryKey,
  useDeleteMyRecipe,
  useListMyRecipes,
  useRequestMyRecipeVisibility,
  useSaveRecipe,
  useRetryMyRecipeTranslation,
} from '../../api/generated/endpoints/me/me';
import { MyRecipeStatus } from '../../api/generated/model/myRecipeStatus';
import type { MyRecipeSummaryDto } from '../../api/generated/model/myRecipeSummaryDto';
import { Visibility } from '../../api/generated/model/visibility';
import { paths } from '../../app/paths';
import { QueryErrorView } from '../../app/QueryErrorView';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { PlusIcon } from '../../ui/Icon/icons';
import { Modal } from '../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { MyRecipeCard } from './MyRecipeCard';
import { RequireSignIn } from './RequireSignIn';
import { describeUserRecipeError } from './userRecipeErrors';
import styles from './UserRecipes.module.css';

/** The signed-in user's own recipes with their approval status (`/:lang/my-recipes`). Guests go to the login page. */
export function MyRecipesPage() {
  return (
    <RequireSignIn>
      <MyRecipes />
    </RequireSignIn>
  );
}

function MyRecipes() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  // Always refetch on arrival: an admin may have approved or rejected a recipe since the last visit.
  const query = useListMyRecipes({ query: { staleTime: 0 } });
  const [message, setMessage] = useState<string | null>(null);
  const [toDelete, setToDelete] = useState<MyRecipeSummaryDto | null>(null);
  const deleteCancelRef = useRef<HTMLButtonElement>(null);

  const [toRequest, setToRequest] = useState<MyRecipeSummaryDto | null>(null);

  const retry = useRetryMyRecipeTranslation();
  const remove = useDeleteMyRecipe({ request: { headers: { 'If-Match': toDelete?.etag ?? '' } } });
  const requestVisibility = useRequestMyRecipeVisibility({ request: { headers: { 'If-Match': toRequest?.etag ?? '' } } });
  const addToKitchen = useSaveRecipe();

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: getListMyRecipesQueryKey() });
    void queryClient.invalidateQueries({ queryKey: getGetDashboardQueryKey() });
  };

  const onAddToKitchen = (recipe: MyRecipeSummaryDto) => {
    setMessage(null);
    addToKitchen.mutate(
      { recipeId: recipe.id },
      {
        onSuccess: () => {
          toast.show({ message: t('userRecipes.toast.addedToKitchen'), tone: 'success', 'data-cy': 'my-recipes-toast' });
          refresh();
        },
        onError: (failure) => {
          setMessage(describeUserRecipeError(t, lang, failure));
          refresh();
        },
      },
    );
  };

  const confirmVisibility = () => {
    if (!toRequest) return;
    setMessage(null);
    const wanted = toRequest.status === MyRecipeStatus.public ? Visibility.private : Visibility.public;
    requestVisibility.mutate(
      { id: toRequest.id, data: { visibility: wanted } },
      {
        onSuccess: () => {
          setToRequest(null);
          toast.show({ message: t('userRecipes.toast.visibilityRequested'), tone: 'success', 'data-cy': 'my-recipes-toast' });
          refresh();
        },
        onError: (failure) => {
          setToRequest(null);
          setMessage(describeUserRecipeError(t, lang, failure));
          refresh();
        },
      },
    );
  };

  const onRetry = (recipe: MyRecipeSummaryDto) => {
    setMessage(null);
    retry.mutate(
      { id: recipe.id },
      {
        onSuccess: () => {
          toast.show({ message: t('userRecipes.toast.retried'), tone: 'success', 'data-cy': 'my-recipes-toast' });
          refresh();
        },
        onError: (failure) => {
          setMessage(describeUserRecipeError(t, lang, failure));
          refresh();
        },
      },
    );
  };

  const confirmDelete = () => {
    if (!toDelete) return;
    setMessage(null);
    remove.mutate(
      { id: toDelete.id },
      {
        onSuccess: () => {
          setToDelete(null);
          toast.show({ message: t('userRecipes.toast.deleted'), tone: 'success', 'data-cy': 'my-recipes-toast' });
          refresh();
        },
        onError: (failure) => {
          setToDelete(null);
          setMessage(describeUserRecipeError(t, lang, failure));
          refresh();
        },
      },
    );
  };

  if (query.isPending) {
    return (
      <SkeletonGroup label={t('common.loading')} className={styles.page} data-cy="my-recipes-loading">
        <Skeleton shape="heading" width="md" />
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

  const { items, submissionsLast24Hours, dailyLimit } = query.data;
  const retryingId = retry.isPending ? retry.variables.id : null;
  const addingId = addToKitchen.isPending ? addToKitchen.variables.recipeId : null;
  const makingPublic = toRequest?.status === MyRecipeStatus.private;

  return (
    <div className={styles.page} data-cy="my-recipes-page">
      <header className={styles.head}>
        <div className={styles.headText}>
          <h1 className={styles.title} data-cy="my-recipes-title-heading">
            {t('userRecipes.page.title')}
          </h1>
          <p className={styles.lead}>{t('userRecipes.page.lead')}</p>
          <p className={styles.usage} data-cy="my-recipes-usage">
            {t('userRecipes.usage', { used: submissionsLast24Hours, limit: dailyLimit })}
          </p>
        </div>
        <ButtonLink to={paths.myRecipeNew(lang)} variant="primary" size="lg" iconStart={<PlusIcon />} data-cy="my-recipes-add">
          {t('userRecipes.page.add')}
        </ButtonLink>
      </header>

      {message ? (
        <p className={styles.bannerError} role="alert" data-cy="my-recipes-message">
          {message}
        </p>
      ) : null}

      {items.length === 0 ? (
        <section className={styles.empty} aria-live="polite" data-cy="my-recipes-empty">
          <h2 className={styles.emptyTitle}>{t('userRecipes.page.emptyTitle')}</h2>
          <p>{t('userRecipes.page.emptyBody')}</p>
          <ButtonLink to={paths.myRecipeNew(lang)} variant="primary" size="lg" data-cy="my-recipes-empty-add">
            {t('userRecipes.page.add')}
          </ButtonLink>
          <BlogLink article={BLOG_ARTICLE.familyRecipes} textKey="blogLinks.familyRecipes" data-cy="my-recipes-empty-blog-link" />
        </section>
      ) : (
        <ul className={styles.list} aria-busy={query.isFetching} data-cy="my-recipes-list">
          {items.map((recipe) => (
            <li key={recipe.id} className={styles.listItem}>
              <MyRecipeCard
                recipe={recipe}
                retrying={retryingId === recipe.id}
                addingToKitchen={addingId === recipe.id}
                onRetry={onRetry}
                onDelete={setToDelete}
                onRequestVisibility={setToRequest}
                onAddToKitchen={onAddToKitchen}
              />
            </li>
          ))}
        </ul>
      )}

      <Modal
        open={toRequest !== null}
        onClose={() => {
          setToRequest(null);
        }}
        title={t(makingPublic ? 'userRecipes.visibilityRequest.titlePublic' : 'userRecipes.visibilityRequest.titlePrivate')}
        description={t(makingPublic ? 'userRecipes.visibilityRequest.bodyPublic' : 'userRecipes.visibilityRequest.bodyPrivate')}
        data-cy="my-recipes-visibility-dialog"
      >
        <div className={styles.dialogActions}>
          <Button
            variant="dark"
            size="lg"
            loading={requestVisibility.isPending}
            onClick={confirmVisibility}
            data-cy="my-recipes-visibility-dialog-confirm"
          >
            {t('userRecipes.visibilityRequest.confirm')}
          </Button>
          <Button
            variant="ghost"
            size="lg"
            onClick={() => {
              setToRequest(null);
            }}
            data-cy="my-recipes-visibility-dialog-cancel"
          >
            {t('common.cancel')}
          </Button>
        </div>
      </Modal>

      <Modal
        open={toDelete !== null}
        onClose={() => {
          setToDelete(null);
        }}
        title={t('userRecipes.delete.title')}
        description={t('userRecipes.delete.body', { title: toDelete?.title ?? '' })}
        initialFocusRef={deleteCancelRef}
        data-cy="my-recipes-delete-dialog"
      >
        <div className={styles.dialogActions}>
          <Button variant="danger" size="lg" loading={remove.isPending} onClick={confirmDelete} data-cy="my-recipes-delete-confirm">
            {t('userRecipes.delete.confirm')}
          </Button>
          <Button
            ref={deleteCancelRef}
            variant="ghost"
            size="lg"
            onClick={() => {
              setToDelete(null);
            }}
            data-cy="my-recipes-delete-cancel"
          >
            {t('common.cancel')}
          </Button>
        </div>
      </Modal>
    </div>
  );
}
