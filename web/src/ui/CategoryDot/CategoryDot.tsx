import type { ProductCategory } from '../catalogue';
import { cx } from '../cx';
import styles from './CategoryDot.module.css';

const dotClass: Record<ProductCategory, string | undefined> = {
  DairyEggs: styles.dairyEggs,
  Vegetables: styles.vegetables,
  MeatFish: styles.meatFish,
  Pantry: styles.pantry,
};

/** Decorative category colour dot. The category name must be shown or announced elsewhere. */
export function CategoryDot({ category }: { category: ProductCategory }) {
  return <span aria-hidden="true" className={cx(styles.dot, dotClass[category])} />;
}
