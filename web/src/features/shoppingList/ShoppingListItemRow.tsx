import type { TFunction } from 'i18next';
import { Fragment, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import type { ShoppingListItemDto } from '../../api/generated/model/shoppingListItemDto';
import type { ShoppingListSourceDto } from '../../api/generated/model/shoppingListSourceDto';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { formatQuantity } from '../../lib/quantity';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { CloseIcon } from '../../ui/Icon/icons';
import { Tag } from '../../ui/Tag/Tag';
import styles from './ShoppingListItemRow.module.css';
import { isCovered } from './shoppingListModel';
import { splitAroundSlot } from './shoppingListText';

export interface ShoppingListItemRowProps {
  item: ShoppingListItemDto;
  /** The user ticked or un-ticked the box. */
  onToggle: (item: ShoppingListItemDto, checked: boolean) => void;
  onRemove: (item: ShoppingListItemDto) => void;
  /** Someone else's list: the box is shown but cannot be changed, and there is no remove button. */
  readOnly?: boolean;
}

/** A source recipe that can still be opened: both the slug and the title are known. */
interface ListedSource {
  recipeId: string;
  slug: string;
  title: string;
  amount: string;
}

function sourceAmount(t: TFunction, lang: string, source: ShoppingListSourceDto): string {
  return source.quantities
    .map((quantity) => formatQuantity(t, lang, quantity))
    .filter((text) => text !== '')
    .join(' + ');
}

/** Joins nodes with ", ". Each node brings its own key (a recipe id), so the list stays stable as items change. */
function joinWithCommas(nodes: readonly (readonly [key: string, node: ReactNode])[]): ReactNode {
  return nodes.map(([key, node], position) => (
    <Fragment key={key}>
      {position > 0 ? ', ' : null}
      {node}
    </Fragment>
  ));
}

/** One product on the list: tick box, name, amount, the recipes it is for, "Added by you" and remove. */
export function ShoppingListItemRow({ item, onToggle, onRemove, readOnly = false }: ShoppingListItemRowProps) {
  const { t } = useTranslation();
  const lang = useLanguage();

  const listed: ListedSource[] = [];
  let gone = 0;
  for (const source of item.sources) {
    if (source.slug !== null && source.title !== null) {
      listed.push({ recipeId: source.recipeId, slug: source.slug, title: source.title, amount: sourceAmount(t, lang, source) });
    } else {
      gone += 1;
    }
  }

  const covered = isCovered(item);
  const total = item.total && !covered ? formatQuantity(t, lang, item.total) : '';
  let fridgeNote = '';
  if (covered) fridgeNote = t('shoppingList.coveredByFridge');
  else if (item.inFridge) fridgeNote = `(${t('shoppingList.inFridgeNote', { amount: formatQuantity(t, lang, item.inFridge) })})`;
  // Mixed units have no single total: say what each recipe needs instead ("200 g for Moussaka").
  const perRecipe = item.total === null && listed.some((source) => source.amount !== '');
  const linkFor = (source: ListedSource) => (
    <Link to={paths.recipe(lang, source.slug)} className={styles.sourceLink} data-cy="shopping-list-item-source-link">
      {source.title}
    </Link>
  );

  const entries: (readonly [string, ReactNode])[] = listed.map((source) => {
    if (!perRecipe || source.amount === '') return [source.recipeId, linkFor(source)] as const;
    const [before, after] = splitAroundSlot((slot) => t('shoppingList.amountFor', { amount: source.amount, recipe: slot }));
    return [
      source.recipeId,
      <>
        {before}
        {linkFor(source)}
        {after}
      </>,
    ] as const;
  });
  if (gone > 0) entries.push(['gone', t('shoppingList.recipeGone')]);

  let sources: ReactNode = null;
  if (entries.length > 0) {
    if (perRecipe) {
      sources = joinWithCommas(entries);
    } else {
      const [before, after] = splitAroundSlot((slot) => t('shoppingList.forRecipes', { recipes: slot }));
      sources = (
        <>
          {before}
          {joinWithCommas(entries)}
          {after}
        </>
      );
    }
  }

  // Only recipes bought for other portions than they are written for get a note ("Moussaka · 6 servings").
  const scaled = item.sources.filter((source) => source.title !== null && source.servings !== source.baseServings);

  const description =
    sources !== null || item.isManual ? (
      <span className={styles.meta}>
        {sources !== null ? (
          <span className={styles.sources} data-cy="shopping-list-item-sources">
            {sources}
          </span>
        ) : null}
        {scaled.map((source) => (
          <span key={source.recipeId} className={styles.servingsNote} data-cy="shopping-list-source-servings">
            {t('shoppingList.sourceServings', {
              recipe: source.title,
              servings: t('recipeCard.servings', { count: source.servings }),
            })}
          </span>
        ))}
        {item.isManual ? (
          <Tag tone="neutral" data-cy="shopping-list-item-manual">
            {t('shoppingList.manual')}
          </Tag>
        ) : null}
      </span>
    ) : null;

  return (
    <li className={styles.row} data-cy="shopping-list-item" data-checked={item.isChecked} data-product-id={item.productId}>
      <Checkbox
        className={styles.check}
        checked={item.isChecked}
        disabled={readOnly}
        onChange={(checked) => {
          onToggle(item, checked);
        }}
        label={
          <span className={styles.line}>
            <span className={styles.name} data-cy="shopping-list-item-name">
              {item.name}
            </span>
            {total !== '' ? (
              <span className={styles.amount} data-cy="shopping-list-item-amount">
                {total}
              </span>
            ) : null}
            {fridgeNote !== '' ? (
              <span className={styles.fridgeNote} data-cy="shopping-list-item-in-fridge">
                {fridgeNote}
              </span>
            ) : null}
          </span>
        }
        description={description}
        data-cy="shopping-list-item-checkbox"
      />
      {readOnly ? null : (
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
      )}
    </li>
  );
}
