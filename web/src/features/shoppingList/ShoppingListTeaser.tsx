import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { ListIcon } from '../../ui/Icon/icons';
import { useSaveGate } from '../auth/saveGateContext';
import styles from './ShoppingListTeaser.module.css';

/** What a guest sees on My Fridge instead of the list: a locked card whose button sends them to the plans page. */
export function ShoppingListTeaser() {
  const { t } = useTranslation();
  const { requestLogin } = useSaveGate();
  const titleId = useId();

  return (
    <aside className={styles.teaser} aria-labelledby={titleId} data-cy="fridge-shopping-list-teaser">
      <div className={styles.head}>
        <ListIcon size={24} />
        <h2 id={titleId} className={styles.title}>
          {t('shoppingList.teaserTitle')}
        </h2>
      </div>
      <p className={styles.body}>{t('shoppingList.teaserBody')}</p>
      <Button
        variant="outline"
        size="lg"
        onClick={() => {
          requestLogin('save');
        }}
        data-cy="fridge-shopping-list-teaser-login"
      >
        {t('shoppingList.teaserCta')}
      </Button>
    </aside>
  );
}
