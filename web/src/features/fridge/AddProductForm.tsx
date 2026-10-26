import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ProductDto } from '../../api/generated/model/productDto';
import { useLanguage } from '../../i18n/useLanguage';
import { parseQuantity } from '../../lib/quantity';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Autocomplete, type AutocompleteOption } from '../../ui/Autocomplete/Autocomplete';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { useToast } from '../../ui/Toast/toastContext';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import styles from './AddProductForm.module.css';
import { addProduct, useFridge } from './fridgeStore';
import { fetchProducts, useProductSearch } from './productQueries';
import { QuickAdd } from './QuickAdd';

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

/** "Add a product" card: autocomplete + amount + Add button + quick-add chips. */
export function AddProductForm() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const { items } = useFridge();
  const [text, setText] = useState('');
  const [amount, setAmount] = useState('');
  const [amountError, setAmountError] = useState<string | undefined>();
  const [textError, setTextError] = useState<string | undefined>();
  const [announcement, setAnnouncement] = useState('');

  const search = text.trim();
  const debounced = useDebouncedValue(search, SEARCH_DELAY_MS);
  const results = useProductSearch({ search: debounced, limit: SEARCH_LIMIT }, lang, debounced !== '');
  const products = debounced === '' ? [] : (results.data?.items ?? []);
  const options = products.map(toOption);
  const loading = search !== '' && (search !== debounced || results.isFetching);

  /** Adds with the amount currently typed; returns whether it worked (the form then resets). */
  const addWithAmount = (product: ProductDto): boolean => {
    const quantity = parseQuantity(amount);
    if (quantity === null) {
      setAmountError(t('fridge.amountInvalid'));
      return false;
    }
    if (!addProduct(product, quantity)) {
      toast.show({ message: t('fridge.full'), tone: 'error', 'data-cy': 'fridge-full' });
      return false;
    }
    setText('');
    setAmount('');
    setAmountError(undefined);
    setTextError(undefined);
    setAnnouncement(t('fridge.added', { name: product.name }));
    return true;
  };

  const submitText = async (raw: string) => {
    const typed = raw.trim();
    if (typed === '') return;
    let candidates: readonly ProductDto[] = products;
    if (typed !== debounced || candidates.length === 0) {
      try {
        candidates = (await fetchProducts(queryClient, { search: typed, limit: SEARCH_LIMIT }, lang)).items;
      } catch {
        toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'fridge-search-error' });
        return;
      }
    }
    const lower = typed.toLocaleLowerCase(lang);
    const match = candidates.find((p) => p.name.toLocaleLowerCase(lang) === lower) ?? candidates[0];
    if (!match) {
      setTextError(t('fridge.notFound', { name: typed }));
      return;
    }
    addWithAmount(match);
  };

  return (
    <section className={styles.card} aria-labelledby="fridge-add-heading" data-cy="fridge-add">
      <h2 id="fridge-add-heading">
        <VisuallyHidden>{t('fridge.addHeading')}</VisuallyHidden>
      </h2>
      <form
        className={styles.row}
        onSubmit={(event) => {
          event.preventDefault();
          void submitText(text);
        }}
        noValidate
      >
        <Autocomplete
          className={styles.product}
          label={t('fridge.productLabel')}
          placeholder={t('fridge.productPlaceholder')}
          value={text}
          onValueChange={(value) => {
            setText(value);
            setTextError(undefined);
          }}
          options={options}
          loading={loading}
          onSelect={(option) => {
            const product = products.find((p) => p.id === option.id);
            if (product) addWithAmount(product);
          }}
          onSubmitText={(typed) => {
            void submitText(typed);
          }}
          data-cy="fridge-product"
        />
        <Input
          className={styles.amount}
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
          data-cy="fridge-amount"
        />
        <Button type="submit" variant="dark" size="lg" className={styles.add} disabled={search === ''} data-cy="fridge-add-product">
          {t('fridge.add')}
        </Button>
      </form>
      {textError ? (
        <p className={styles.error} role="alert" data-cy="fridge-product-error">
          {textError}
        </p>
      ) : null}

      <div className={styles.quick}>
        <p className={styles.quickLabel} id="fridge-quick-label">
          {t('fridge.quickAdd')}
        </p>
        <ul className={styles.chips} aria-labelledby="fridge-quick-label" data-cy="fridge-quick-add">
          <QuickAdd
            lang={lang}
            fridgeIds={new Set(items.map((item) => item.productId))}
            onPick={(product) => {
              addWithAmount(product);
            }}
          />
        </ul>
      </div>
      <VisuallyHidden role="status" aria-live="polite" data-cy="fridge-announcement">
        {announcement}
      </VisuallyHidden>
    </section>
  );
}
