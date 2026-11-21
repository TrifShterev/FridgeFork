import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { Card } from '../../ui/Card/Card';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import styles from './FridgePanel.module.css';
import { useAddedSignal } from './addedSignal';
import { FridgeItemsView } from './FridgeItemsView';
import { useFridge } from './useFridge';

/** "In your fridge": the products by category with amounts, expiry dates and remove, and "Clear all" with undo. */
export function FridgePanel() {
  const { t } = useTranslation();
  const { items, loading, isAccount, add, remove, clear, restore, setExpiry } = useFridge();
  const [confirmingClear, setConfirmingClear] = useState(false);
  const cancelRef = useRef<HTMLButtonElement>(null);
  const toast = useToast();
  const added = useAddedSignal();
  const count = items.length;
  const showError = () => {
    toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'fridge-error' });
  };

  /** After clearing, focus goes to the product field (the next thing to do), else the panel title. */
  const focusAfterClear = () => {
    window.requestAnimationFrame(() => {
      const field = document.querySelector<HTMLElement>('[data-cy="fridge-product"]');
      const title = document.getElementById('fridge-panel-title');
      if (field) field.focus({ preventScroll: true });
      else if (title) {
        title.setAttribute('tabindex', '-1');
        title.focus({ preventScroll: true });
      }
    });
  };

  const confirmClear = () => {
    const previous = items;
    setConfirmingClear(false);
    clear()
      .then(() => {
        toast.show({
          message: t('fridge.cleared', { count: previous.length }),
          tone: 'success',
          'data-cy': 'fridge-cleared',
          action: {
            label: t('common.undo'),
            onClick: () => {
              restore(previous).catch(showError);
            },
          },
        });
        focusAfterClear();
      })
      .catch(showError);
  };

  return (
    <Card as="section" className={styles.panel} aria-labelledby="fridge-panel-title" data-cy="fridge-panel">
      <div className={styles.head}>
        <h2 id="fridge-panel-title" className={styles.title}>
          {t('fridge.panelTitle')}
        </h2>
        <span className={styles.count} data-cy="fridge-count">
          {t('common.productCount', { count })}
        </span>
        <Button
          variant="link"
          size="sm"
          className={styles.clear}
          disabled={count === 0}
          onClick={() => {
            setConfirmingClear(true);
          }}
          data-cy="fridge-clear"
        >
          {t('fridge.clear')}
        </Button>
      </div>

      <FridgeItemsView
        items={items}
        loading={loading}
        editExpiry={isAccount}
        added={added}
        capOnPhone
        onRemove={(productId) => {
          remove(productId).catch(showError);
        }}
        onSetExpiry={setExpiry}
        onStepQuantity={async (item, quantity) => {
          // The add replaces the amount of a product that is already in the fridge.
          try {
            await add(
              { id: item.productId, name: item.name, category: item.category, isPantryStaple: item.isPantryStaple, matchedSynonym: null },
              quantity,
            );
          } catch (error) {
            showError();
            throw error;
          }
        }}
      />

      <Modal
        open={confirmingClear}
        onClose={() => {
          setConfirmingClear(false);
        }}
        title={t('fridge.clearConfirm.title')}
        description={t('fridge.clearConfirm.body', { count })}
        initialFocusRef={cancelRef}
        data-cy="fridge-clear-dialog"
      >
        <div className={styles.confirmActions}>
          <Button
            ref={cancelRef}
            variant="outline"
            onClick={() => {
              setConfirmingClear(false);
            }}
            data-cy="fridge-clear-cancel"
          >
            {t('common.cancel')}
          </Button>
          <Button variant="danger" onClick={confirmClear} data-cy="fridge-clear-confirm">
            {t('fridge.clearConfirm.confirm')}
          </Button>
        </div>
      </Modal>
    </Card>
  );
}
