import { useState } from 'react';
import type { ProductDto } from '../../api/generated/model/productDto';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Autocomplete, type AutocompleteOption } from '../../ui/Autocomplete/Autocomplete';
import { useProductSearch } from '../fridge/productQueries';

const SEARCH_LIMIT = 8;

function toOption(product: ProductDto): AutocompleteOption {
  return {
    id: product.id,
    label: product.name,
    category: product.category,
    ...(product.matchedSynonym ? { hint: product.matchedSynonym } : {}),
  };
}

export interface SnapProductSearchProps {
  label: string;
  placeholder?: string;
  onPick: (product: ProductDto) => void;
  /** Base selector; the field is `${data-cy}-input`, the suggestions `${data-cy}-option`. */
  'data-cy': string;
  className?: string;
}

/** Catalogue product search (GET /products) for the review screen: pick one product, then the field clears. */
export function SnapProductSearch({ label, placeholder, onPick, 'data-cy': dataCy, className }: SnapProductSearchProps) {
  const lang = useLanguage();
  const [text, setText] = useState('');
  const trimmed = text.trim();
  const debounced = useDebouncedValue(trimmed, 200);
  const results = useProductSearch({ search: debounced, limit: SEARCH_LIMIT }, lang, debounced !== '');
  const products = debounced === '' ? [] : (results.data?.items ?? []);
  const loading = trimmed !== '' && (trimmed !== debounced || results.isFetching);

  return (
    <Autocomplete
      className={className}
      label={label}
      {...(placeholder ? { placeholder } : {})}
      value={text}
      onValueChange={setText}
      options={products.map(toOption)}
      loading={loading}
      onSelect={(option) => {
        const product = products.find((p) => p.id === option.id);
        if (!product) return;
        onPick(product);
        setText('');
      }}
      data-cy={dataCy}
    />
  );
}
