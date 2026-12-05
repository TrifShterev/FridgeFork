import { useTranslation } from 'react-i18next';
import { CartIcon } from '../../ui/Icon/icons';
import { LockedFeature } from '../../ui/LockedFeature/LockedFeature';
import { UpsellCta } from '../pro/UpsellPrompt';

/** The "Shop missing products" invitation for a signed-in plan below Pro (the SnapFridgeCard pattern). */
export function ShopMissingLocked() {
  const { t } = useTranslation();
  return (
    <LockedFeature
      icon={<CartIcon size={26} />}
      title={t('shoppingBasket.locked.title')}
      body={t('shoppingBasket.locked.body')}
      actions={<UpsellCta plan="pro" showPrice data-cy="shopping-basket-locked-pro" />}
      data-cy="shopping-basket-locked"
    />
  );
}
