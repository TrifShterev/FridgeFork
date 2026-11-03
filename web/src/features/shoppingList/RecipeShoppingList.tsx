import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import type { RecipeIngredientDto } from '../../api/generated/model/recipeIngredientDto';
import { useLanguage } from '../../i18n/useLanguage';
import { formatQuantity } from '../../lib/quantity';
import { cx } from '../../ui/cx';
import { CheckIcon } from '../../ui/Icon/icons';
import { useCapabilities } from '../auth/session';
import { AddToListButton } from './AddToListButton';
import styles from './RecipeShoppingList.module.css';
import { listedForRecipe, recipeListLines } from './shoppingListModel';
import { useRecipeListServings } from './useRecipeListServings';
import { useShoppingList } from './useShoppingList';

export interface RecipeShoppingListProps {
  recipeId: string;
  title: string;
  /** The recipe's own number of servings. */
  defaultServings: number;
  /** The servings on screen (the stepper). */
  shownServings: number;
  /** The ingredients already scaled to `shownServings` by the API. */
  ingredients: readonly RecipeIngredientDto[];
  fridgeIds: ReadonlySet<string>;
  /** A new servings amount is loading: the amounts are the previous ones for a moment. */
  busy?: boolean;
  className?: string;
}

/**
 * "Shopping list for this recipe": the missing products with the amounts for the servings on screen, which of them
 * are already on the user's list, and the add button. A parchment sheet beside the ingredients.
 */
export function RecipeShoppingList({
  recipeId,
  title,
  defaultServings,
  shownServings,
  ingredients,
  fridgeIds,
  busy = false,
  className,
}: RecipeShoppingListProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const signedIn = useIsSignedIn();
  const { canUseShoppingList } = useCapabilities();
  const query = useShoppingList(signedIn && canUseShoppingList);
  const { servings, isDefault } = useRecipeListServings(shownServings, defaultServings);

  const lines = recipeListLines(ingredients, fridgeIds);
  const listed = listedForRecipe(signedIn ? query.data : undefined, recipeId);
  const productIds = lines.map((line) => line.productId);

  return (
    <section
      className={cx(styles.root, className)}
      aria-labelledby="recipe-list-title"
      aria-busy={busy}
      data-cy="recipe-list-panel"
      data-default-servings={isDefault}
    >
      <header className={styles.head}>
        <h2 id="recipe-list-title" className={styles.title} data-cy="recipe-list-title">
          {t('recipe.listTitle')}
        </h2>
        <span className={styles.seal} data-cy="recipe-list-servings">
          {t('recipeCard.servings', { count: shownServings })}
        </span>
      </header>

      {lines.length === 0 ? (
        <p className={styles.nothing} data-cy="recipe-list-nothing">
          {t('recipe.listNothing')}
        </p>
      ) : (
        <>
          <p className={styles.lead}>{t('recipe.listLead')}</p>
          <ul className={styles.items}>
            {lines.map((line) => {
              const amount = line.amounts
                .map((quantity) => formatQuantity(t, lang, quantity))
                .filter((text) => text !== '')
                .join(' + ');
              const onList = listed.has(line.productId);
              return (
                <li key={line.productId} className={styles.item} data-cy="recipe-list-item" data-on-list={onList}>
                  <span className={styles.name} data-cy="recipe-list-item-name">
                    {line.name}
                  </span>
                  {amount !== '' ? (
                    <span className={styles.amount} data-cy="recipe-list-item-amount">
                      {amount}
                    </span>
                  ) : null}
                  {onList ? (
                    <span className={styles.onList} data-cy="recipe-list-item-on-list">
                      <CheckIcon size={14} />
                      {t('recipe.listOnList')}
                    </span>
                  ) : null}
                </li>
              );
            })}
          </ul>
          <div className={styles.action}>
            <AddToListButton
              recipeIds={[recipeId]}
              productIds={productIds}
              servings={servings}
              title={title}
              block={false}
              label="recipe"
              data-cy="recipe-add-to-list"
            />
          </div>
        </>
      )}
    </section>
  );
}
