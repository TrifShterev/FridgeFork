import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { ListIcon } from '../../ui/Icon/icons';
import styles from './ShoppingListTeaser.module.css';

/** What a guest sees on My Fridge instead of the list: a locked card whose button sends them to the plans page. */
export function ShoppingListTeaser() {
  const { t } = useTranslation();
  const lang = useLanguage();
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
      <div className={styles.actions}>
        {/* The buttons go where they say: the login page and the sign-up page. */}
        <ButtonLink to={paths.login(lang)} variant="outline" size="lg" data-cy="fridge-shopping-list-teaser-login">
          {t('shoppingList.teaserCta')}
        </ButtonLink>
        <ButtonLink to={paths.signup(lang)} variant="primary" size="lg" data-cy="fridge-shopping-list-teaser-signup">
          {t('shoppingList.teaserSignup')}
        </ButtonLink>
      </div>
    </aside>
  );
}
