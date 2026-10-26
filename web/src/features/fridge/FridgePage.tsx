import { useTranslation } from 'react-i18next';
import { AddProductForm } from './AddProductForm';
import styles from './FridgePage.module.css';
import { FridgePanel } from './FridgePanel';

/** Screen 2 — My fridge: add products (autocomplete + quick add) and review what is in the fridge. */
export function FridgePage() {
  const { t } = useTranslation();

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
      <div className={styles.side}>
        <FridgePanel />
      </div>
    </div>
  );
}
