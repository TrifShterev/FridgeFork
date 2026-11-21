import { useTranslation } from 'react-i18next';
import type { RecipeIngredientDto } from '../../api/generated/model/recipeIngredientDto';
import type { Language } from '../../i18n/languages';
import { formatQuantity } from '../../lib/quantity';
import { CheckIcon } from '../../ui/Icon/icons';
import { Tag, type TagTone } from '../../ui/Tag/Tag';
import styles from './IngredientRow.module.css';

export interface IngredientRowProps {
  ingredient: RecipeIngredientDto;
  /** The language of the page (the amounts are formatted for it). A prop, so the row also renders on the server. */
  lang: Language;
  /** The product is in the fridge (looked up by productId). Undefined: the fridge is not known (server render), so no "Missing" chip. */
  inFridge?: boolean | undefined;
}

/** One ingredient line: amount, name (+ note) and an "In fridge" / "Pantry" / "Optional" / "Missing" tag. */
export function IngredientRow({ ingredient, lang, inFridge }: IngredientRowProps) {
  const { t } = useTranslation();
  const amount = formatQuantity(t, lang, ingredient.quantity);

  let tone: TagTone | null = inFridge === undefined ? null : 'missing';
  let label = t('tags.missing');
  let kind = 'missing';
  if (inFridge === true) {
    tone = 'success';
    label = t('recipe.inYourFridge');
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
      {tone ? (
        <Tag tone={tone} icon={kind === 'in-fridge' ? <CheckIcon size={12} /> : undefined} data-cy={`recipe-ingredient-${kind}`}>
          {label}
        </Tag>
      ) : null}
    </li>
  );
}
