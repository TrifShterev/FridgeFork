import { useTranslation } from 'react-i18next';
import { useIsBootstrapping, useIsSignedIn } from '../../api/authToken';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CameraIcon } from '../../ui/Icon/icons';
import { ShoppingList } from '../shoppingList/ShoppingList';
import { ShoppingListTeaser } from '../shoppingList/ShoppingListTeaser';
import { AddProductForm } from './AddProductForm';
import styles from './FridgePage.module.css';
import { FridgePanel } from './FridgePanel';
import { FridgeSwitcher } from './FridgeSwitcher';
import { NewFridgeButton } from './NewFridgeButton';
import { ReadyPanel } from './ReadyPanel';
import { UseFirstPanel } from './UseFirstPanel';

/**
 * Screen 2 - My fridge: add products (autocomplete + quick add), review what is in the fridge, the "Ready to cook" and
 * "Use these first" panels, and the shopping list. The time and diet filters live on Suggestions.
 */
export function FridgePage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const bootstrapping = useIsBootstrapping();

  return (
    <div className={styles.frame}>
    <div className={styles.page} data-cy="fridge-page">
      <header className={styles.head}>
        <div className={styles.intro}>
          <h1 className={styles.title} data-cy="fridge-title">
            {t('fridge.title')}
          </h1>
          <p className={styles.lead}>{t('fridge.subtitle')}</p>
        </div>
        <div className={styles.actions} data-cy="fridge-actions">
          <FridgeSwitcher />
          <NewFridgeButton />
          <ButtonLink to={paths.snap(lang)} variant="ghost" size="md" iconStart={<CameraIcon size={18} />} data-cy="fridge-snap">
            {t('fridge.snapCta')}
          </ButtonLink>
        </div>
      </header>

      <div className={styles.main}>
        <AddProductForm />
        <FridgePanel />
      </div>

      <div className={styles.side} data-cy="fridge-side">
        <ReadyPanel />
        <UseFirstPanel />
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
    </div>
  );
}
