import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ProductDto } from '../../api/generated/model/productDto';
import { useLanguage } from '../../i18n/useLanguage';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Autocomplete, type AutocompleteOption } from '../../ui/Autocomplete/Autocomplete';
import { useToast } from '../../ui/Toast/toastContext';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { fetchProducts, useProductSearch } from '../fridge/productQueries';
import styles from './ShoppingListAddProduct.module.css';
import { useAddToShoppingList, useShoppingListFailure } from './useShoppingList';

const SEARCH_LIMIT = 8;
const SEARCH_DELAY_MS = 200;

function toOption(product: ProductDto): AutocompleteOption {
  return {
    id: product.id,
    label: product.name,
    category: product.category,
    ...(product.matchedSynonym ? { hint: product.matchedSynonym } : {}),
  };
}

/**
 * "Add a product" box on the list: the same product search as My fridge. A pick (or Enter on a typed name) adds the
 * product by hand, with no recipe, and says so in a polite live region.
 */
export function ShoppingListAddProduct({ onExpandedChange }: { onExpandedChange?: (expanded: boolean) => void }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const { mutateAsync: addItems } = useAddToShoppingList();
  const fail = useShoppingListFailure();
  const [text, setText] = useState('');
  const [error, setError] = useState<string | undefined>();
  const [announcement, setAnnouncement] = useState('');
  const [busy, setBusy] = useState(false);

  const search = text.trim();
  const debounced = useDebouncedValue(search, SEARCH_DELAY_MS);
  const results = useProductSearch({ search: debounced, limit: SEARCH_LIMIT }, lang, debounced !== '');
  const products = debounced === '' ? [] : (results.data?.items ?? []);
  const options = products.map(toOption);
  const loading = search !== '' && (search !== debounced || results.isFetching);

  const add = async (product: ProductDto) => {
    if (busy) return;
    setBusy(true);
    try {
      const result = await addItems({ data: { recipeIds: [], productIds: [product.id] } });
      setText('');
      setError(undefined);
      setAnnouncement(result.added + result.updated > 0 ? t('shoppingList.addedOne', { name: product.name }) : t('shoppingList.toastNothing'));
    } catch (failure) {
      fail(failure, 'add');
    } finally {
      setBusy(false);
    }
  };

  const submitText = async (raw: string) => {
    const typed = raw.trim();
    if (typed === '') return;
    let candidates: readonly ProductDto[] = products;
    if (typed !== debounced || candidates.length === 0) {
      try {
        candidates = (await fetchProducts(queryClient, { search: typed, limit: SEARCH_LIMIT }, lang)).items;
      } catch {
        toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'shopping-list-error-toast' });
        return;
      }
    }
    const lower = typed.toLocaleLowerCase(lang);
    const match = candidates.find((product) => product.name.toLocaleLowerCase(lang) === lower) ?? candidates[0];
    if (!match) {
      setError(t('fridge.notFound', { name: typed }));
      return;
    }
    await add(match);
  };

  return (
    <div className={styles.root}>
      <Autocomplete
        label={t('shoppingList.addLabel')}
        placeholder={t('shoppingList.addPlaceholder')}
        value={text}
        onValueChange={(value) => {
          setText(value);
          setError(undefined);
        }}
        options={options}
        loading={loading}
        onSelect={(option) => {
          const product = products.find((candidate) => candidate.id === option.id);
          if (product) void add(product);
        }}
        onSubmitText={(typed) => {
          void submitText(typed);
        }}
        {...(onExpandedChange ? { onExpandedChange } : {})}
        data-cy="shopping-list-add"
      />
      {error ? (
        <p className={styles.error} role="alert" data-cy="shopping-list-add-error">
          {error}
        </p>
      ) : null}
      <VisuallyHidden role="status" aria-live="polite" data-cy="shopping-list-add-announcement">
        {announcement}
      </VisuallyHidden>
    </div>
  );
}
