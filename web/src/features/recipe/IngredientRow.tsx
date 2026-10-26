import { useTranslation } from 'react-i18next';
import type { RecipeIngredientDto } from '../../api/generated/model/recipeIngredientDto';
import { useLanguage } from '../../i18n/useLanguage';
import { formatQuantity } from '../../lib/quantity';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import styles from './IngredientRow.module.css';

export interface IngredientRowProps {
  ingredient: RecipeIngredientDto;
  /** The product is in the guest's fridge (looked up by productId). */
  inFridge: boolean;
}

/** One ingredient line: amount, name (+ note) and an "In fridge" / "Pantry" / "Optional" / "Missing" tag. */
export function IngredientRow({ ingredient, inFridge }: IngredientRowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const amount = formatQuantity(t, lang, ingredient.quantity);

  let tone: TagTone = 'missing';
  let label = t('tags.missing');
  let kind = 'missing';
  if (inFridge) {
    tone = 'success';
    label = t('tags.inFridge');
    kind = 'in-fridge';
  } else if (ingredient.isPantryStaple) {
    tone = 'pantry';
    label = t('tags.pantry');
    kind = 'pantry';
  } else if (ingredient.isOptional) {
    tone = 'neutral';
    label = t('tags.optional');
    kind = 'optional';
  }

  return (
    <li className={styles.row} data-cy="recipe-ingredient">
      <span className={styles.amount} data-cy="recipe-ingredient-amount">
        {amount}
      </span>
      <span className={styles.name}>
        <span data-cy="recipe-ingredient-name">{ingredient.name}</span>
        {ingredient.note ? <span className={styles.note}>{ingredient.note}</span> : null}
      </span>
      <Tag tone={tone} data-cy={`recipe-ingredient-${kind}`}>
        {label}
      </Tag>
    </li>
  );
}
