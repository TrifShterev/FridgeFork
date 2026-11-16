import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useUpdateMyCookbook } from '../../../api/generated/endpoints/me/me';
import type { CookbookDto } from '../../../api/generated/model/cookbookDto';
import { Button } from '../../../ui/Button/Button';
import { Modal } from '../../../ui/Modal/Modal';
import { useToast } from '../../../ui/Toast/toastContext';
import { ItemPicker } from '../ItemPicker';
import { useInvalidateKitchen } from '../kitchenData';
import styles from '../Kitchen.module.css';
import { useKitchenFailure } from '../useKitchenFailure';
import { pickKey, usePickables } from '../usePickables';
import { MAX_COOKBOOK_ENTRIES } from './cookbookLimits';

/** Adds several saved or own recipes and menus to a cookbook at once; what is already in it is not offered again. */
export function CookbookPickerModal({ book, onClose }: { book: CookbookDto; onClose: () => void }) {
  const { t } = useTranslation();
  const toast = useToast();
  const invalidate = useInvalidateKitchen();
  const failed = useKitchenFailure();
  const update = useUpdateMyCookbook();
  const pickables = usePickables({ menus: true });
  const [chosen, setChosen] = useState<ReadonlySet<string>>(new Set());
  const inBook = new Set(book.entries.map((entry) => pickKey(entry.kind, entry.id)));
  const offered = pickables.items.filter((item) => !inBook.has(item.key));
  const room = MAX_COOKBOOK_ENTRIES - book.entries.length;
  const full = chosen.size >= room;
  const disabled = full ? new Set(offered.filter((item) => !chosen.has(item.key)).map((item) => item.key)) : undefined;

  const onSubmit = () => {
    const additions = offered.filter((item) => chosen.has(item.key)).map(({ kind, id }) => ({ kind, id }));
    if (additions.length === 0) return;
    update.mutate(
      {
        cookbookId: book.id,
        data: {
          name: book.name,
          description: book.description,
          entries: [...book.entries.map(({ kind, id }) => ({ kind, id })), ...additions],
        },
      },
      {
        onSuccess: () => {
          invalidate('cookbooks');
          toast.show({ message: t('kitchen.cookbook.addedMany', { count: additions.length }), tone: 'success', 'data-cy': 'kitchen-cookbook-entries-added-toast' });
          onClose();
        },
        onError: failed,
      },
    );
  };

  return (
    <Modal
      open
      onClose={onClose}
      title={t('kitchen.cookbook.pickerTitle')}
      description={t('kitchen.cookbook.pickerLead')}
      className={styles.dialog}
      data-cy="kitchen-cookbook-picker"
    >
      <div className={styles.form}>
        <ItemPicker
          items={offered}
          mode="multi"
          selected={chosen}
          {...(disabled ? { disabled } : {})}
          onToggle={(item) => {
            setChosen((current) => {
              const next = new Set(current);
              if (next.has(item.key)) next.delete(item.key);
              else next.add(item.key);
              return next;
            });
          }}
          loading={pickables.isLoading}
          filterLabel={t('kitchen.picker.filterAll')}
          emptyText={t('kitchen.cookbook.pickerEmpty')}
          data-cy="kitchen-cookbook-picker-list"
        />
        <p className={styles.muted} data-cy="kitchen-cookbook-picker-count">
          {t('kitchen.cookbook.pickerCount', { count: chosen.size })}
        </p>
        <div className={styles.formActions}>
          <Button variant="ghost" size="lg" onClick={onClose} data-cy="kitchen-cookbook-picker-cancel">
            {t('common.cancel')}
          </Button>
          <Button variant="primary" size="lg" disabled={chosen.size === 0} loading={update.isPending} onClick={onSubmit} data-cy="kitchen-cookbook-picker-submit">
            {t('kitchen.cookbook.pickerSubmit')}
          </Button>
        </div>
      </div>
    </Modal>
  );
}
