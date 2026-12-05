import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import type { ShopRetailersResponse } from '../../api/generated/model/shopRetailersResponse';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { RadioCard, RadioCardGroup } from '../../ui/RadioCard/RadioCard';
import { Select } from '../../ui/Select/Select';
import { Tag } from '../../ui/Tag/Tag';
import styles from './ShoppingBasket.module.css';

export interface ChooseShopProps {
  data: ShopRetailersResponse;
  /** The retailer code picked in the list (already resolved against the remembered one). */
  chosen: string | null;
  remember: boolean;
  busy: boolean;
  onCountry: (country: string) => void;
  onChoose: (code: string) => void;
  onRemember: (remember: boolean) => void;
  onContinue: () => void;
}

/** Step 1: the country (only countries that have shops for this user) and one shop to hand the list to. */
export function ChooseShop({ data, chosen, remember, busy, onCountry, onChoose, onRemember, onContinue }: ChooseShopProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const names = useMemo(() => new Intl.DisplayNames([lang], { type: 'region' }), [lang]);
  const countryName = (code: string) => names.of(code) ?? code;
  const options = useMemo(
    () => data.countries.map((code) => ({ value: code, label: names.of(code) ?? code })).sort((a, b) => a.label.localeCompare(b.label, lang)),
    [data.countries, names, lang],
  );

  return (
    <section className={styles.panel} aria-labelledby="shopping-basket-choose-title" data-cy="shopping-basket-choose">
      <h2 id="shopping-basket-choose-title" className={styles.sectionTitle}>
        {t('shoppingBasket.choose.title')}
      </h2>
      {data.countries.length > 0 ? (
        <Select
          className={styles.countryField}
          label={t('shoppingBasket.choose.country')}
          value={data.country ?? ''}
          options={data.country === null ? [{ value: '', label: t('shoppingBasket.choose.countryPlaceholder'), disabled: true }, ...options] : options}
          onChange={(event) => {
            onCountry(event.target.value);
          }}
          data-cy="shopping-basket-country"
        />
      ) : null}

      {data.countries.length === 0 ? (
        <p className={styles.empty} data-cy="shopping-basket-no-shops">
          {t('shoppingBasket.choose.emptyNoCountry')}
        </p>
      ) : data.country === null ? null : data.retailers.length === 0 ? (
        <p className={styles.empty} data-cy="shopping-basket-no-shops">
          {t('shoppingBasket.choose.empty', { country: countryName(data.country) })}
        </p>
      ) : (
        <>
          <RadioCardGroup
            className={styles.shops}
            legend={t('shoppingBasket.choose.legend')}
            name="shopping-basket-shop"
            value={chosen}
            onChange={onChoose}
            data-cy="shopping-basket-shops"
          >
            {data.retailers.map((retailer) => (
              <RadioCard
                key={retailer.code}
                value={retailer.code}
                title={retailer.name}
                description={
                  <Tag tone="pantry" data-cy={`shopping-basket-shop-kind-${retailer.code.toLowerCase()}`}>
                    {t(retailer.kind === 'wholesale' ? 'shoppingBasket.kind.wholesale' : 'shoppingBasket.kind.consumer')}
                  </Tag>
                }
                data-cy={`shopping-basket-shop-${retailer.code.toLowerCase()}`}
              />
            ))}
          </RadioCardGroup>
          <Checkbox
            checked={remember}
            onChange={onRemember}
            label={t('shoppingBasket.choose.remember')}
            data-cy="shopping-basket-remember"
          />
          <p className={styles.hint}>{t('shoppingBasket.choose.neverOrder')}</p>
          <div className={styles.actions}>
            <Button variant="primary" size="lg" disabled={chosen === null || busy} onClick={onContinue} data-cy="shopping-basket-continue">
              {t('shoppingBasket.choose.continue')}
            </Button>
          </div>
        </>
      )}
    </section>
  );
}
