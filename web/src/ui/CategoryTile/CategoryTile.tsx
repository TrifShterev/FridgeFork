import type { ReactNode } from 'react';
import type { ProductCategory } from '../catalogue';
import { cx } from '../cx';
import { BasketIcon, DairyIcon, MeatIcon, PantryIcon, VegetablesIcon } from '../Icon/icons';
import styles from './CategoryTile.module.css';

export type CategoryTileSize = 'sm' | 'md' | 'lg' | 'fill';

const ICON_SIZE: Record<CategoryTileSize, number> = { sm: 18, md: 24, lg: 36, fill: 40 };

function iconFor(category: ProductCategory, size: number): ReactNode {
  switch (category) {
    case 'dairyAndEggs':
      return <DairyIcon size={size} />;
    case 'vegetables':
      return <VegetablesIcon size={size} />;
    case 'meatAndFish':
      return <MeatIcon size={size} />;
    case 'pantry':
      return <PantryIcon size={size} />;
    case 'unclassified':
      return <BasketIcon size={size} />;
  }
}

export interface CategoryTileProps {
  category: ProductCategory;
  size?: CategoryTileSize;
  className?: string;
  'data-cy'?: string;
}

/** Decorative product "photo": category colour plus icon. Product images are always this tile. The product name is shown next to it. */
export function CategoryTile({ category, size = 'md', className, 'data-cy': dataCy }: CategoryTileProps) {
  return (
    <span aria-hidden="true" className={cx(styles.tile, styles[size], styles[category], className)} data-cy={dataCy}>
      {iconFor(category, ICON_SIZE[size])}
    </span>
  );
}
