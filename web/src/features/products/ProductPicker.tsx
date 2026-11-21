import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ProductDto } from '../../api/generated/model/productDto';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Autocomplete, type AutocompleteOption } from '../../ui/Autocomplete/Autocomplete';
import { Button } from '../../ui/Button/Button';
import { useProductSearch } from '../fridge/productQueries';
import styles from './ProductPicker.module.css';

const SEARCH_LIMIT = 8;

function toOption(product: ProductDto): AutocompleteOption {
  return {
    id: product.id,
    label: product.name,
    category: product.category,
    ...(product.matchedSynonym ? { hint: product.matchedSynonym } : {}),
  };
}

export interface ProductPickerProps {
  /** Position of the ingredient line (1-based), used in the field label. */
  position: number;
  /** The chosen product's name, or '' when none is chosen yet. */
  productName: string;
  onPick: (product: { id: string; name: string }) => void;
  /**
   * Base selector, e.g. `admin-form-ingredient-2`. Chosen name: `${prefix}-product`, Change button:
   * `${prefix}-change-product`, search field: `${prefix}-picker`.
   */
  dataCyPrefix: string;
  /** Id of the search field and an error text for it (an error summary links to the id). */
  id?: string;
  error?: string;
}

/** Picks one catalogue product through GET /products. A chosen product shows its name with a Change button. */
export function ProductPicker({ position, productName, onPick, dataCyPrefix, id, error }: ProductPickerProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const [changing, setChanging] = useState(false);
  const [text, setText] = useState('');
  const debounced = useDebouncedValue(text.trim(), 200);
  const results = useProductSearch({ search: debounced, limit: SEARCH_LIMIT }, lang, debounced !== '');
  const options = debounced === '' ? [] : (results.data?.items ?? []).map(toOption);
  const loading = text.trim() !== '' && (text.trim() !== debounced || results.isFetching);

  if (productName !== '' && !changing) {
    return (
      <div className={styles.chosen}>
        <span className={styles.name} data-cy={`${dataCyPrefix}-product`}>
          {productName}
        </span>
        <Button
          variant="ghost"
          size="sm"
          onClick={() => {
            setChanging(true);
          }}
          data-cy={`${dataCyPrefix}-change-product`}
        >
          {t('productPicker.change')}
        </Button>
      </div>
    );
  }

  return (
    <Autocomplete
      label={t('productPicker.search', { position })}
      value={text}
      {...(id ? { id } : {})}
      {...(error ? { error } : {})}
      onValueChange={setText}
      options={options}
      loading={loading}
      onSelect={(option) => {
        onPick({ id: option.id, name: option.label });
        setText('');
        setChanging(false);
      }}
      data-cy={`${dataCyPrefix}-picker`}
    />
  );
}
