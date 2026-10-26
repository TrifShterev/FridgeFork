import type { ProductCategory } from '../../api/generated/model/productCategory';
import type { ProductDto } from '../../api/generated/model/productDto';
import type { Language } from '../../i18n/languages';
import { Chip } from '../../ui/Chip/Chip';
import { Skeleton } from '../../ui/Skeleton/Skeleton';
import { useProductSearch } from './productQueries';

/** Categories offered as quick-add chips, in the order of the design. */
const QUICK_CATEGORIES: readonly ProductCategory[] = ['dairyAndEggs', 'vegetables', 'meatAndFish', 'pantry'];
/** Chips shown per category. */
const PER_CATEGORY = 3;
/** Asks for more than shown so that products already in the fridge can be skipped. */
const FETCH_LIMIT = 12;

interface CategoryChipsProps {
  category: ProductCategory;
  lang: Language;
  fridgeIds: ReadonlySet<string>;
  onPick: (product: ProductDto) => void;
}

function CategoryChips({ category, lang, fridgeIds, onPick }: CategoryChipsProps) {
  const { data, isPending } = useProductSearch({ category, limit: FETCH_LIMIT }, lang);

  if (isPending) {
    return (
      <>
        {Array.from({ length: PER_CATEGORY }, (_, index) => (
          // Static placeholders: the list never reorders.
          <li key={index} aria-hidden="true">
            <Skeleton shape="block" width="sm" />
          </li>
        ))}
      </>
    );
  }

  const suggestions = (data?.items ?? []).filter((product) => !fridgeIds.has(product.id)).slice(0, PER_CATEGORY);
  return (
    <>
      {suggestions.map((product) => (
        <li key={product.id}>
          <Chip
            variant="quickAdd"
            label={product.name}
            category={product.category}
            onAdd={() => {
              onPick(product);
            }}
            data-cy="fridge-quick-add-chip"
          />
        </li>
      ))}
    </>
  );
}

/** Quick-add chips: the most-used products per category that are not in the fridge yet. */
export function QuickAdd({ lang, fridgeIds, onPick }: Omit<CategoryChipsProps, 'category'>) {
  return (
    <>
      {QUICK_CATEGORIES.map((category) => (
        <CategoryChips key={category} category={category} lang={lang} fridgeIds={fridgeIds} onPick={onPick} />
      ))}
    </>
  );
}
