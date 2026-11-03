import type { ProductCategory } from '../catalogue';
import { cx } from '../cx';
import styles from './CategoryDot.module.css';

const dotClass: Record<ProductCategory, string | undefined> = {
  dairyAndEggs: styles.dairyEggs,
  vegetables: styles.vegetables,
  meatAndFish: styles.meatFish,
  pantry: styles.pantry,
  unclassified: styles.unclassified,
};

/** Decorative category colour dot. The category name must be shown or announced elsewhere. */
export function CategoryDot({ category }: { category: ProductCategory }) {
  return <span aria-hidden="true" className={cx(styles.dot, dotClass[category])} />;
}
