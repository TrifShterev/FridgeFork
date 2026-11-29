import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getGetMyCookbookQueryOptions, useAddRecipeToMyCookbook, useUpdateMyCookbook } from '../../../api/generated/endpoints/me/me';
import { KitchenTargetKind } from '../../../api/generated/model/kitchenTargetKind';
import { isApiError } from '../../../api/problem';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { Input } from '../../../ui/Input/Input';
import { Modal } from '../../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { Textarea } from '../../../ui/Textarea/Textarea';
import { useToast } from '../../../ui/Toast/toastContext';
import { useSaveGate } from '../../auth/saveGateContext';
import { useCapabilities, useCapabilitiesPending } from '../../auth/session';
import { UpsellPrompt } from '../../pro/UpsellPrompt';
import { useInvalidateKitchen, useMyCookbooks } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { MAX_COOKBOOK_DESCRIPTION, MAX_COOKBOOK_NAME } from './cookbookLimits';

export interface CookbookTarget {
  kind: KitchenTargetKind;
  id: string;
  /** Plain-text name for the confirmation. */
  title: string;
}

export interface AddToCookbookModalProps {
  target: CookbookTarget;
  onClose: () => void;
}

/**
 * Choose one of the user's cookbooks and append a recipe or menu to it. A recipe goes through the one-step endpoint
 * (saves the recipe when needed, can create the cookbook); a menu appends to the chosen cookbook.
 */
export function AddToCookbookModal({ target, onClose }: AddToCookbookModalProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const { requestUpsell } = useSaveGate();
  const { cookbookLimit } = useCapabilities();
  const capsPending = useCapabilitiesPending();
  const cookbooks = useMyCookbooks(true);
  const update = useUpdateMyCookbook();
  const addRecipe = useAddRecipeToMyCookbook();
  const [chosen, setChosen] = useState<string | null>(null);
  const [creating, setCreating] = useState(false);
  const [newName, setNewName] = useState('');
  const [newDescription, setNewDescription] = useState('');
  const [submitted, setSubmitted] = useState(false);
  const [busy, setBusy] = useState(false);
  const list = cookbooks.data?.cookbooks ?? [];
  const isRecipe = target.kind === KitchenTargetKind.recipe;
  // A recipe can start a new cookbook right here, unless the plan's cookbook cap is reached.
  // Until /me answers the capabilities are guest defaults (limit 0): no cap is decided yet.
  const atLimit = !capsPending && cookbookLimit !== null && list.length >= cookbookLimit;
  const canCreate = isRecipe && !atLimit;
  const makingNew = canCreate && (creating || list.length === 0);
  const nameTrimmed = newName.trim();
  const nameError = submitted && makingNew && nameTrimmed === '' ? t('kitchen.cookbooks.nameRequired') : undefined;
  const ready = makingNew ? nameTrimmed !== '' : chosen !== null;

  const added = (name: string, cookbookId: string) => {
    toast.show({
      message: t('kitchen.addToCookbook.added', { title: target.title, name }),
      tone: 'success',
      action: { label: t('kitchen.addToCookbook.open'), to: paths.cookbook(lang, cookbookId) },
      'data-cy': 'kitchen-cookbook-added-toast',
    });
  };
  const already = (name: string) => {
    toast.show({ message: t('kitchen.addToCookbook.already', { name }), tone: 'info', 'data-cy': 'kitchen-cookbook-already-toast' });
  };

  const onAddRecipe = async () => {
    const description = newDescription.trim();
    const result = await addRecipe.mutateAsync({
      data: {
        recipeId: target.id,
        ...(makingNew ? { newCookbook: { name: nameTrimmed, ...(description === '' ? {} : { description }) } } : { cookbookId: chosen }),
      },
    });
    // The recipe may have been saved on the way: the Saved button and the lists follow.
    invalidate('cookbooks', 'saved');
    if (result.alreadyInCookbook) already(result.cookbookName);
    else added(result.cookbookName, result.cookbookId);
  };

  const onAddMenu = async () => {
    if (chosen === null) return;
    // The list has no entries: read the cookbook fresh, so the new entry goes to the end of what is really there.
    const book = await queryClient.query({ ...getGetMyCookbookQueryOptions(chosen), staleTime: 0 });
    if (book.entries.some((entry) => entry.kind === target.kind && entry.id === target.id)) {
      already(book.name);
      return;
    }
    await update.mutateAsync({
      cookbookId: book.id,
      data: {
        name: book.name,
        description: book.description,
        entries: [...book.entries.map(({ kind, id }) => ({ kind, id })), { kind: target.kind, id: target.id }],
      },
    });
    invalidate('cookbooks');
    added(book.name, book.id);
  };

  const onSubmit = async () => {
    setSubmitted(true);
    if (!ready) return;
    setBusy(true);
    try {
      if (isRecipe) await onAddRecipe();
      else await onAddMenu();
      onClose();
    } catch (error) {
      if (isRecipe && isApiError(error) && error.status === 409 && error.problem.code === 'saved-limit-reached') {
        onClose();
        requestUpsell(error.problem.kind === 'recipe' ? 'savedRecipes' : 'cookbooks');
      } else if (isRecipe && isApiError(error) && error.status === 403) {
        onClose();
        requestUpsell('cookbooks');
      } else {
        failed(error);
      }
    } finally {
      setBusy(false);
    }
  };

  const newFields = (
    <div className={styles.section} data-cy="kitchen-add-to-cookbook-new-fields">
      <Input
        label={t('kitchen.cookbooks.name')}
        value={newName}
        maxLength={MAX_COOKBOOK_NAME}
        onChange={(event) => {
          setNewName(event.target.value);
        }}
        {...(nameError ? { error: nameError } : {})}
        autoComplete="off"
        data-cy="kitchen-add-to-cookbook-new-name"
      />
      <Textarea
        label={t('kitchen.cookbooks.description')}
        value={newDescription}
        maxLength={MAX_COOKBOOK_DESCRIPTION}
        onChange={(event) => {
          setNewDescription(event.target.value);
        }}
        data-cy="kitchen-add-to-cookbook-new-description"
      />
    </div>
  );
  const limitPrompt =
    isRecipe && atLimit ? (
      <UpsellPrompt
        message={t('kitchen.addToCookbook.limitUpsell', { limit: cookbookLimit })}
        data-cy="kitchen-add-to-cookbook-limit-upsell"
        ctaDataCy="kitchen-add-to-cookbook-limit-upsell-cta"
      />
    ) : null;

  return (
    <Modal
      open
      onClose={onClose}
      title={t('kitchen.addToCookbook.title')}
      description={t('kitchen.addToCookbook.lead', { title: target.title })}
      className={styles.dialog}
      data-cy="kitchen-add-to-cookbook"
    >
      <div className={styles.form}>
        {cookbooks.isPending ? (
          <SkeletonGroup label={t('common.loading')} data-cy="kitchen-add-to-cookbook-loading">
            <Skeleton />
            <Skeleton />
          </SkeletonGroup>
        ) : list.length === 0 ? (
          <div className={styles.section} data-cy="kitchen-add-to-cookbook-empty">
            <p className={styles.lead}>{t('kitchen.addToCookbook.none')}</p>
            {canCreate ? newFields : limitPrompt}
          </div>
        ) : (
          <>
            <ul className={styles.pickList} data-cy="kitchen-add-to-cookbook-list">
              {list.map((book) => (
                <li key={book.id}>
                  <label className={styles.pickLabel}>
                    <input
                      type="radio"
                      name="kitchen-add-to-cookbook"
                      className={styles.pickInput}
                      checked={!makingNew && chosen === book.id}
                      onChange={() => {
                        setChosen(book.id);
                        setCreating(false);
                      }}
                      data-cy="kitchen-add-to-cookbook-item"
                    />
                    <span className={styles.pickText}>{book.name}</span>
                    <span className={styles.pickKind}>{t('kitchen.cookbooks.entries', { count: book.entryCount })}</span>
                  </label>
                </li>
              ))}
              {canCreate ? (
                <li>
                  <label className={styles.pickLabel}>
                    <input
                      type="radio"
                      name="kitchen-add-to-cookbook"
                      className={styles.pickInput}
                      checked={makingNew}
                      onChange={() => {
                        setCreating(true);
                      }}
                      data-cy="kitchen-add-to-cookbook-new"
                    />
                    <span className={styles.pickText}>{t('kitchen.addToCookbook.newOption')}</span>
                  </label>
                </li>
              ) : null}
            </ul>
            {makingNew ? newFields : null}
            {limitPrompt}
          </>
        )}
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-add-to-cookbook-cancel">
            {t('common.cancel')}
          </Button>
          <Button
            variant="primary"
            size="lg"
            disabled={!ready}
            loading={busy}
            onClick={() => {
              void onSubmit();
            }}
            data-cy="kitchen-add-to-cookbook-submit"
          >
            {makingNew ? t('kitchen.addToCookbook.createAndAdd') : t('kitchen.addToCookbook.submit')}
          </Button>
        </div>
      </div>
    </Modal>
  );
}
