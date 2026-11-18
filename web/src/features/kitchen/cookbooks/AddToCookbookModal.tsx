import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { getGetMyCookbookQueryOptions, useUpdateMyCookbook } from '../../../api/generated/endpoints/me/me';
import type { KitchenTargetKind } from '../../../api/generated/model/kitchenTargetKind';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { Button } from '../../../ui/Button/Button';
import { ButtonLink } from '../../../ui/Button/ButtonLink';
import { Modal } from '../../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../../ui/Skeleton/Skeleton';
import { useToast } from '../../../ui/Toast/toastContext';
import { useInvalidateKitchen, useMyCookbooks } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';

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

/** Choose one of the user's cookbooks and append a recipe or menu to it. */
export function AddToCookbookModal({ target, onClose }: AddToCookbookModalProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const cookbooks = useMyCookbooks(true);
  const update = useUpdateMyCookbook();
  const [chosen, setChosen] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const list = cookbooks.data?.cookbooks ?? [];

  const onAdd = async () => {
    if (chosen === null) return;
    setBusy(true);
    try {
      // The list has no entries: read the cookbook fresh, so the new entry goes to the end of what is really there.
      const book = await queryClient.query({ ...getGetMyCookbookQueryOptions(chosen), staleTime: 0 });
      if (book.entries.some((entry) => entry.kind === target.kind && entry.id === target.id)) {
        toast.show({ message: t('kitchen.addToCookbook.already', { name: book.name }), tone: 'info', 'data-cy': 'kitchen-cookbook-already-toast' });
        onClose();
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
      toast.show({
        message: t('kitchen.addToCookbook.added', { title: target.title, name: book.name }),
        tone: 'success',
        action: { label: t('kitchen.addToCookbook.open'), to: paths.cookbook(lang, book.id) },
        'data-cy': 'kitchen-cookbook-added-toast',
      });
      onClose();
    } catch (error) {
      failed(error);
    } finally {
      setBusy(false);
    }
  };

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
            <ButtonLink to={paths.kitchen(lang, 'cookbooks')} variant="outline" size="md" onClick={onClose} data-cy="kitchen-add-to-cookbook-create">
              {t('kitchen.addToCookbook.create')}
            </ButtonLink>
          </div>
        ) : (
          <ul className={styles.pickList} data-cy="kitchen-add-to-cookbook-list">
            {list.map((book) => (
              <li key={book.id}>
                <label className={styles.pickLabel}>
                  <input
                    type="radio"
                    name="kitchen-add-to-cookbook"
                    className={styles.pickInput}
                    checked={chosen === book.id}
                    onChange={() => {
                      setChosen(book.id);
                    }}
                    data-cy="kitchen-add-to-cookbook-item"
                  />
                  <span className={styles.pickText}>{book.name}</span>
                  <span className={styles.pickKind}>{t('kitchen.cookbooks.entries', { count: book.entryCount })}</span>
                </label>
              </li>
            ))}
          </ul>
        )}
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-add-to-cookbook-cancel">
            {t('common.cancel')}
          </Button>
          <Button
            variant="primary"
            size="lg"
            disabled={chosen === null}
            loading={busy}
            onClick={() => {
              void onAdd();
            }}
            data-cy="kitchen-add-to-cookbook-submit"
          >
            {t('kitchen.addToCookbook.submit')}
          </Button>
        </div>
      </div>
    </Modal>
  );
}
