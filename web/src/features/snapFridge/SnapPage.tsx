import { useTranslation } from 'react-i18next';
import { Tag } from '../../ui/Tag/Tag';
import styles from './SnapPage.module.css';
import { SnapFridgeCard } from './SnapFridgeCard';

/** `/:lang/fridge/snap`: the SnapMyFridge photo flow as its own page. The steps are Snap my fridge, Check what we found, Add to my fridge. */
export function SnapPage() {
  const { t } = useTranslation();
  return (
    <div className={styles.page} data-cy="snap-page">
      <h1 className={styles.title} data-cy="snap-page-title">
        {t('snapPage.title')}
        <Tag tone="neutral" data-cy="snap-page-beta">
          {t('snapPage.beta')}
        </Tag>
      </h1>
      <SnapFridgeCard />
    </div>
  );
}
