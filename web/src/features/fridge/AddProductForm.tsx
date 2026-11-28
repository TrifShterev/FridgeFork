import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { ProductDto } from '../../api/generated/model/productDto';
import { useLanguage } from '../../i18n/useLanguage';
import { EXPIRY_MIN, expiryMaxIso, isValidExpiry } from '../../lib/dates';
import { parseQuantity } from '../../lib/quantity';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { Autocomplete, type AutocompleteOption } from '../../ui/Autocomplete/Autocomplete';
import { Button } from '../../ui/Button/Button';
import { Card } from '../../ui/Card/Card';
import { DateInput } from '../../ui/DateInput/DateInput';
import { Input } from '../../ui/Input/Input';
import { useToast } from '../../ui/Toast/toastContext';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { markAdded } from './addedSignal';
import styles from './AddProductForm.module.css';
import { fetchProducts, useProductSearch } from './productQueries';
import { QuickAdd } from './QuickAdd';
import { useFridge } from './useFridge';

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
  const { items, add, maxItems, isAccount, setExpiry } = useFridge();
  const [text, setText] = useState('');
  const [amount, setAmount] = useState('');
  const [amountError, setAmountError] = useState<string | undefined>();
  // The optional best-before date: accounts only, because the guest fridge has no expiry dates.
  const [expiry, setExpiryDraft] = useState('');
  const [expiryError, setExpiryError] = useState<string | undefined>();
  const [textError, setTextError] = useState<string | undefined>();
  // The product picked from the list: it fills the field, and the user can still set an amount before adding it.
  const [selected, setSelected] = useState<ProductDto | null>(null);
  const [lastAdded, setLastAdded] = useState('');
  // Each message is a new node in the live region, so the same text (the same product twice) is announced again.
  const [announcement, setAnnouncement] = useState({ text: '', n: 0 });
  const announce = (text: string) => {
    setAnnouncement((current) => ({ text, n: current.n + 1 }));
  };
  const productInputRef = useRef<HTMLInputElement>(null);
  const amountInputRef = useRef<HTMLInputElement>(null);

  const search = text.trim();
  const debounced = useDebouncedValue(search, SEARCH_DELAY_MS);
  const results = useProductSearch({ search: debounced, limit: SEARCH_LIMIT }, lang, debounced !== '');
  const products = debounced === '' ? [] : (results.data?.items ?? []);
  const options = products.map(toOption);
  const loading = search !== '' && (search !== debounced || results.isFetching);

  /** Adds with the amount currently typed; returns whether it worked (the form then resets). */
  const addWithAmount = async (product: ProductDto): Promise<boolean> => {
    const quantity = parseQuantity(amount);
    if (quantity === null) {
      setAmountError(t('fridge.amountInvalid'));
      return false;
    }
    if (isAccount && expiry !== '' && !isValidExpiry(expiry)) {
      setExpiryError(t('fridge.expiry.invalid'));
      return false;
    }
    try {
      if ((await add(product, quantity)) === 'full') {
        toast.show({ message: t('fridge.full', { max: maxItems }), tone: 'error', 'data-cy': 'fridge-full' });
        return false;
      }
    } catch {
      toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'fridge-add-error' });
      return false;
    }
    if (isAccount && expiry !== '') {
      setExpiry(product.id, expiry).catch(() => {
        toast.show({ message: t('fridge.expiry.error'), tone: 'error', 'data-cy': 'fridge-expiry-error' });
      });
    }
    setText('');
    setAmount('');
    setExpiryDraft('');
    setExpiryError(undefined);
    setAmountError(undefined);
    setTextError(undefined);
    setSelected(null);
    setLastAdded(product.name);
    markAdded(product.id);
    announce(t('fridge.added', { name: product.name }));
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
    // Only an exact name is added. A near match is never added silently: the user picks it from the list.
    const match = candidates.find((p) => p.name.toLocaleLowerCase(lang) === lower);
    if (!match) {
      const message =
        candidates.length === 0
          ? t('fridge.notFound', { name: typed })
          : t('fridge.pickSuggestion', { count: candidates.length });
      setTextError(message);
      announce(message);
      return;
    }
    await addWithAmount(match);
  };

  const submit = async (raw: string) => {
    const typed = raw.trim();
    if (selected !== null && selected.name.toLocaleLowerCase(lang) === typed.toLocaleLowerCase(lang)) {
      if (await addWithAmount(selected)) productInputRef.current?.focus({ preventScroll: true });
      return;
    }
    await submitText(raw);
  };

  return (
    <Card className={styles.card} data-cy="fridge-add">
      <form
        className={styles.row}
        onSubmit={(event) => {
          event.preventDefault();
          void submit(text);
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
            setSelected(null);
            setTextError(undefined);
          }}
          inputRef={productInputRef}
          {...(textError ? { error: textError } : {})}
          errorDataCy="fridge-product-error"
          options={options}
          loading={loading}
          onSelect={(option) => {
            // Picking fills the field and moves to Amount: the user can set it, then press Add (or Enter).
            const product = products.find((p) => p.id === option.id);
            if (!product) return;
            setSelected(product);
            setText(product.name);
            setTextError(undefined);
            announce(t('fridge.selected', { name: product.name }));
            window.requestAnimationFrame(() => {
              amountInputRef.current?.focus({ preventScroll: true });
            });
          }}
          onSubmitText={(typed) => {
            void submit(typed);
          }}
          data-cy="fridge-product"
        />
        <Input
          ref={amountInputRef}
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
        {isAccount ? (
          <DateInput
            className={styles.expiry}
            label={t('fridge.expiryField')}
            value={expiry}
            min={EXPIRY_MIN}
            max={expiryMaxIso()}
            onValueChange={(value) => {
              setExpiryDraft(value);
              setExpiryError(undefined);
            }}
            {...(expiryError ? { error: expiryError } : {})}
            data-cy="fridge-add-expiry"
          />
        ) : null}
        <Button type="submit" variant="dark" size="lg" className={styles.add} disabled={search === ''} data-cy="fridge-add-product">
          {t('fridge.add')}
        </Button>
      </form>

      <div className={styles.quick}>
        <p className={styles.quickLabel} id="fridge-quick-label">
          {t('fridge.quickAdd')}
        </p>
        <ul className={styles.chips} aria-labelledby="fridge-quick-label" data-cy="fridge-quick-add">
          <QuickAdd
            lang={lang}
            fridgeIds={new Set(items.map((item) => item.productId))}
            onPick={(product) => {
              // The chip that was pressed leaves the list: focus moves to the product field, ready for the next one.
              void addWithAmount(product).then((added) => {
                if (added) productInputRef.current?.focus({ preventScroll: true });
              });
            }}
          />
        </ul>
      </div>
      {lastAdded !== '' && items.length > 0 ? (
        <p className={styles.summary} aria-hidden="true" data-cy="fridge-added-summary">
          {t('fridge.addedSummary', { name: lastAdded, count: items.length })}
        </p>
      ) : null}
      <VisuallyHidden role="status" aria-live="polite" data-cy="fridge-announcement">
        <span key={announcement.n}>{announcement.text}</span>
      </VisuallyHidden>
    </Card>
  );
}
