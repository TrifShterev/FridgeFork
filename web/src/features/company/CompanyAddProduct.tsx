import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ProductDto } from '../../api/generated/model/productDto';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import { useLanguage } from '../../i18n/useLanguage';
import { parseQuantity } from '../../lib/quantity';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Autocomplete, type AutocompleteOption } from '../../ui/Autocomplete/Autocomplete';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { useToast } from '../../ui/Toast/toastContext';
import { fetchProducts, useProductSearch } from '../fridge/productQueries';
import styles from './Company.module.css';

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

export interface CompanyAddProductProps {
  /** Adds the product to the fridge being edited. Resolves `'full'` when the fridge is at its limit; rejects on any other failure. */
  onAdd: (product: ProductDto, quantity: QuantityDto | undefined) => Promise<'added' | 'full'>;
  /** The limit shown in the "fridge is full" message. */
  maxItems: number;
}

/**
 * "Add a product" for a fridge that belongs to someone else: product search, amount and Add. The same controls
 * as the member's own fridge page, without the quick-add chips (they depend on the browser fridge).
 */
export function CompanyAddProduct({ onAdd, maxItems }: CompanyAddProductProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const [text, setText] = useState('');
  const [amount, setAmount] = useState('');
  const [amountError, setAmountError] = useState<string | undefined>();
  const [textError, setTextError] = useState<string | undefined>();
  const [selected, setSelected] = useState<ProductDto | null>(null);
  const [busy, setBusy] = useState(false);
  const productInputRef = useRef<HTMLInputElement>(null);
  const amountInputRef = useRef<HTMLInputElement>(null);

  const search = text.trim();
  const debounced = useDebouncedValue(search, SEARCH_DELAY_MS);
  const results = useProductSearch({ search: debounced, limit: SEARCH_LIMIT }, lang, debounced !== '');
  const products = debounced === '' ? [] : (results.data?.items ?? []);
  const loading = search !== '' && (search !== debounced || results.isFetching);

  const addWithAmount = async (product: ProductDto) => {
    const quantity = parseQuantity(amount);
    if (quantity === null) {
      setAmountError(t('fridge.amountInvalid'));
      return;
    }
    setBusy(true);
    try {
      if ((await onAdd(product, quantity)) === 'full') {
        toast.show({ message: t('fridge.full', { max: maxItems }), tone: 'error', 'data-cy': 'company-fridge-full' });
        return;
      }
    } catch {
      toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'company-fridge-add-error' });
      return;
    } finally {
      setBusy(false);
    }
    setText('');
    setAmount('');
    setAmountError(undefined);
    setTextError(undefined);
    setSelected(null);
    productInputRef.current?.focus({ preventScroll: true });
  };

  const submit = async (raw: string) => {
    const typed = raw.trim();
    if (typed === '') return;
    if (selected !== null && selected.name.toLocaleLowerCase(lang) === typed.toLocaleLowerCase(lang)) {
      await addWithAmount(selected);
      return;
    }
    let candidates: readonly ProductDto[] = products;
    if (typed !== debounced || candidates.length === 0) {
      try {
        candidates = (await fetchProducts(queryClient, { search: typed, limit: SEARCH_LIMIT }, lang)).items;
      } catch {
        toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'company-fridge-search-error' });
        return;
      }
    }
    const lower = typed.toLocaleLowerCase(lang);
    // Only an exact name is added; a near match is never added silently, the user picks it from the list.
    const match = candidates.find((p) => p.name.toLocaleLowerCase(lang) === lower);
    if (!match) {
      setTextError(
        candidates.length === 0 ? t('fridge.notFound', { name: typed }) : t('fridge.pickSuggestion', { count: candidates.length }),
      );
      return;
    }
    await addWithAmount(match);
  };

  return (
    <form
      className={styles.addRow}
      onSubmit={(event) => {
        event.preventDefault();
        void submit(text);
      }}
      noValidate
      data-cy="company-fridge-add"
    >
      <Autocomplete
        label={t('fridge.productLabel')}
        placeholder={t('fridge.productPlaceholder')}
        value={text}
        onValueChange={(value) => {
          setText(value);
          setSelected(null);
          setTextError(undefined);
        }}
        inputRef={productInputRef}
        {...(textError ? { error: textError } : {})}
        errorDataCy="company-fridge-product-error"
        options={products.map(toOption)}
        loading={loading}
        onSelect={(option) => {
          const product = products.find((p) => p.id === option.id);
          if (!product) return;
          setSelected(product);
          setText(product.name);
          setTextError(undefined);
          window.requestAnimationFrame(() => {
            amountInputRef.current?.focus({ preventScroll: true });
          });
        }}
        onSubmitText={(typed) => {
          void submit(typed);
        }}
        data-cy="company-fridge-product"
      />
      <Input
        ref={amountInputRef}
        label={t('fridge.amountLabel')}
        placeholder={t('fridge.amountPlaceholder')}
        value={amount}
        inputMode="text"
        autoComplete="off"
        onChange={(event) => {
          setAmount(event.target.value);
          setAmountError(undefined);
        }}
        {...(amountError ? { error: amountError } : {})}
        data-cy="company-fridge-amount"
      />
      <Button type="submit" variant="dark" size="lg" loading={busy} disabled={search === ''} data-cy="company-fridge-add-product">
        {t('fridge.add')}
      </Button>
    </form>
  );
}
