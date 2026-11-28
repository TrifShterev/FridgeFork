import { Fragment, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatQuantity } from '../../lib/quantity';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { CheckIcon, CloseIcon } from '../../ui/Icon/icons';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { menuTitleOf } from '../kitchen/kitchenText';
import { amountLabel, isCovered } from './shoppingListModel';
import { splitAroundSlot } from './shoppingListText';
import styles from './ShoppingReceiptRow.module.css';

export interface ShoppingReceiptRowProps {
  item: ShoppingListItemDto;
  onToggle: (item: ShoppingListItemDto, checked: boolean) => void;
  onRemove: (item: ShoppingListItemDto) => void;
}

/**
 * One line of the receipt: tick box, "name · amount", where it came from, and remove. The source line names the
 * recipe ("For Carrot bake") and, when the recipe came with one of the user's menus, that menu ("From Mediterranean menu").
 */
export function ShoppingReceiptRow({ item, onToggle, onRemove }: ShoppingReceiptRowProps) {
  const { t, i18n } = useTranslation();
  const lang = useLanguage();
  const covered = isCovered(item);
  const amount = amountLabel(t, lang, item);

  // Recipes that can still be opened, the menus they came with (once each), and how many recipes are gone.
  const recipes: { id: string; slug: string; title: string }[] = [];
  const menus = new Map<string, string>();
  let gone = 0;
  for (const source of item.sources) {
    if (source.slug !== null && source.title !== null) {
      recipes.push({ id: source.recipeId, slug: source.slug, title: source.title });
    } else {
      gone += 1;
    }
    if (source.menuName !== null || source.menuTheme !== null) {
      const title = menuTitleOf(t, i18n, { name: source.menuName, theme: source.menuTheme });
      menus.set(title, title);
    }
  }

  const parts: { key: string; node: ReactNode }[] = [];
  if (recipes.length > 0) {
    const [before, after] = splitAroundSlot((slot) => t('shoppingList.forRecipes', { recipes: slot }));
    parts.push({
      key: 'recipes',
      node: (
        <>
          {before}
          {recipes.map((recipe, position) => (
            <Fragment key={recipe.id}>
              {position > 0 ? ', ' : null}
              <Link to={paths.recipe(lang, recipe.slug)} className={styles.sourceLink} data-cy="shopping-list-item-source-link">
                {recipe.title}
              </Link>
            </Fragment>
          ))}
          {after}
        </>
      ),
    });
  }
  for (const menu of menus.values()) parts.push({ key: `menu-${menu}`, node: t('shoppingList.fromMenu', { menu }) });
  if (gone > 0) parts.push({ key: 'gone', node: t('shoppingList.recipeGone') });
  if (item.isManual) parts.push({ key: 'manual', node: <span data-cy="shopping-list-item-manual">{t('shoppingList.manual')}</span> });
  if (covered) parts.push({ key: 'fridge', node: <span data-cy="shopping-list-item-in-fridge">{t('shoppingList.inFridgeSource')}</span> });
  else if (item.inFridge) {
    parts.push({
      key: 'fridge',
      node: (
        <span data-cy="shopping-list-item-in-fridge">{t('shoppingList.inFridgeNote', { amount: formatQuantity(t, lang, item.inFridge) })}</span>
      ),
    });
  }

  const scaled = item.sources.filter((source) => source.title !== null && source.servings !== source.baseServings);

  const description =
    parts.length > 0 || scaled.length > 0 ? (
      <span className={styles.meta}>
        {parts.length > 0 ? (
          <span className={styles.sources} data-cy="shopping-list-item-sources">
            {parts.map((part, position) => (
              <Fragment key={part.key}>
                {position > 0 ? ' · ' : null}
                {part.node}
              </Fragment>
            ))}
          </span>
        ) : null}
        {scaled.map((source) => (
          <span key={source.recipeId} className={styles.servings} data-cy="shopping-list-source-servings">
            {t('shoppingList.sourceServings', { recipe: source.title, servings: t('recipeCard.servings', { count: source.servings }) })}
          </span>
        ))}
      </span>
    ) : null;

  return (
    <li className={styles.row} data-cy="shopping-list-item" data-checked={item.isChecked} data-product-id={item.productId}>
      <Checkbox
        className={styles.check}
        checked={item.isChecked}
        onChange={(checked) => {
          onToggle(item, checked);
        }}
        label={
          <span className={styles.line}>
            <span className={styles.name} data-cy="shopping-list-item-name">
              {item.name}
            </span>
            {amount !== '' ? (
              <span className={styles.amount} data-cy="shopping-list-item-amount">
                {amount}
              </span>
            ) : null}
            {item.isChecked ? (
              <>
                <CheckIcon size={14} className={styles.tick} />
                <VisuallyHidden>{t('shoppingList.bought')}</VisuallyHidden>
              </>
            ) : null}
          </span>
        }
        description={description}
        data-cy="shopping-list-item-checkbox"
      />
      <button
        type="button"
        className={styles.remove}
        aria-label={t('shoppingList.remove', { name: item.name })}
        onClick={() => {
          onRemove(item);
        }}
        data-cy="shopping-list-item-remove"
      >
        <CloseIcon size={14} />
      </button>
    </li>
  );
}
