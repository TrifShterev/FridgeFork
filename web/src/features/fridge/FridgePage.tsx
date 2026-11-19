import { useTranslation } from 'react-i18next';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { SnapFridgeCard } from '../snapFridge/SnapFridgeCard';
import { ShoppingList } from '../shoppingList/ShoppingList';
import { ShoppingListTeaser } from '../shoppingList/ShoppingListTeaser';
import { AddProductForm } from './AddProductForm';
import styles from './FridgePage.module.css';
import { FridgePanel } from './FridgePanel';

/** Screen 2 — My fridge: add products (autocomplete + quick add), review what is in the fridge, and the shopping list. */
export function FridgePage() {
  const { t } = useTranslation();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();

  return (
    <div className={styles.page} data-cy="fridge-page">
      <div className={styles.main}>
        <header className={styles.intro}>
          <h1 className={styles.title} data-cy="fridge-title">
            {t('fridge.title')}
          </h1>
          <p className={styles.lead}>{t('fridge.subtitle')}</p>
        </header>
        <AddProductForm />
      </div>
      {/* On a phone the fridge comes first and this card after it, so the list is not pushed below a promotion. */}
      <div className={styles.snap}>
        <SnapFridgeCard />
      </div>
      <div className={styles.side} data-cy="fridge-side">
        <FridgePanel />
      </div>
      {/* Nothing until the silent refresh settles, so a signed-in user never sees the guest teaser flash by. */}
      {bootstrapping ? null : (
        <div className={styles.list} data-cy="fridge-list-column">
          {signedIn ? (
            <div data-cy="fridge-shopping-list">
              <ShoppingList variant="card" />
            </div>
          ) : (
            <ShoppingListTeaser />
          )}
        </div>
      )}
    </div>
  );
}
