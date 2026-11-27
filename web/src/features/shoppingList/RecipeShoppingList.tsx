import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useIsSignedIn } from "../../api/authToken";
import {
  getPreviewShoppingListMissingQueryKey,
  usePreviewShoppingListMissing,
} from "../../api/generated/endpoints/me/me";
import type { QuantityDto } from "../../api/generated/model/quantityDto";
import type { RecipeIngredientDto } from "../../api/generated/model/recipeIngredientDto";
import { useLanguage } from "../../i18n/useLanguage";
import { formatQuantity } from "../../lib/quantity";
import { Button } from "../../ui/Button/Button";
import { cx } from "../../ui/cx";
import { CheckIcon, CloseIcon, PlusIcon } from "../../ui/Icon/icons";
import { useSaveGate } from "../auth/saveGateContext";
import { useCapabilities } from "../auth/session";
import { AddToListButton } from "./AddToListButton";
import styles from "./RecipeShoppingList.module.css";
import { listedForRecipe, recipeListLines } from "./shoppingListModel";
import { useRecipeListServings } from "./useRecipeListServings";
import { useShoppingList, useShoppingListActions } from "./useShoppingList";

interface ListLine {
  productId: string;
  name: string;
  amount: string;
  inFridge: string;
  need: string;
}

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
  const { requestAddToList } = useSaveGate();
  const { remove, removeMany } = useShoppingListActions();
  const [pantryBusy, setPantryBusy] = useState<string | null>(null);
  const { canUseShoppingList } = useCapabilities();
  const query = useShoppingList(signedIn && canUseShoppingList);
  const { servings, isDefault } = useRecipeListServings(
    shownServings,
    defaultServings,
  );

  const previewOn = signedIn && canUseShoppingList;
  const preview = usePreviewShoppingListMissing(
    { recipeId, servings: shownServings },
    {
      query: {
        queryKey: [
          ...getPreviewShoppingListMissingQueryKey({
            recipeId,
            servings: shownServings,
          }),
          lang,
        ],
        enabled: previewOn,
        staleTime: 30_000,
      },
    },
  );
  const previewItems = previewOn ? preview.data?.items : undefined;

  const join = (quantities: readonly QuantityDto[]) =>
    quantities
      .map((quantity) => formatQuantity(t, lang, quantity))
      .filter((text) => text !== "")
      .join(" + ");

  // Signed in: the server's answer (the fridge amounts already taken off). Guests, and while it loads: local logic.
  let lines: ListLine[];
  let pantryLines: ListLine[] = [];
  let coveredCount = 0;
  if (previewItems) {
    lines = [];
    for (const item of previewItems) {
      if (item.coverage === "covered") {
        if (!item.isPantryStaple) coveredCount += 1;
        continue;
      }
      // Pantry staples (salt, oil) are not counted as missing, as the ingredients list says, but "add all" includes them
      // (the user removes what is already at home): they are listed below, one by one.
      if (item.isPantryStaple) {
        pantryLines.push({
          productId: item.productId,
          name: item.name,
          amount: join(item.toBuy),
          inFridge: "",
          need: "",
        });
        continue;
      }
      const partial = item.coverage === "partial" && item.inFridge !== null;
      lines.push({
        productId: item.productId,
        name: item.name,
        amount: join(partial ? item.toBuy : item.need),
        inFridge: partial ? formatQuantity(t, lang, item.inFridge) : "",
        need: partial ? join(item.need) : "",
      });
    }
  } else {
    lines = recipeListLines(ingredients, fridgeIds).map((line) => ({
      productId: line.productId,
      name: line.name,
      amount: join(line.amounts),
      inFridge: "",
      need: "",
    }));
  }
  if (!previewItems) {
    pantryLines = recipeListLines(ingredients, fridgeIds, true).map((line) => ({
      productId: line.productId,
      name: line.name,
      amount: join(line.amounts),
      inFridge: "",
      need: "",
    }));
  }
  const listed = listedForRecipe(signedIn ? query.data : undefined, recipeId);
  const productIds = lines.map((line) => line.productId);
  const pantryIds = pantryLines.map((line) => line.productId);
  const listedPantryIds = pantryIds.filter((id) => listed.has(id));

  // Missing mode: the server adds the missing products and the staples and takes the fridge amounts off. "On your
  // list" follows the real missing products, so removing a staple does not bring the button back.
  const addAll = (
    <div className={styles.action}>
      <AddToListButton
        recipeIds={[recipeId]}
        onListIds={productIds.length > 0 ? productIds : pantryIds}
        servings={servings}
        title={title}
        block={false}
        label="recipe"
        data-cy="recipe-add-to-list"
      />
      {pantryLines.length > 0 ? (
        <p className={styles.pantryNote} data-cy="recipe-add-includes-pantry">
          {t("recipe.listIncludesPantry")}
        </p>
      ) : null}
    </div>
  );

  return (
    <section
      className={cx(styles.root, className)}
      aria-labelledby="recipe-list-title"
      aria-busy={busy}
      data-cy="recipe-list-panel"
      data-default-servings={isDefault}
    >
      <header className={styles.head}>
        <h2
          id="recipe-list-title"
          className={styles.title}
          data-cy="recipe-list-title"
        >
          {t("recipe.listTitle")}
        </h2>
        <span className={styles.seal} data-cy="recipe-list-servings">
          {t("recipeCard.servings", { count: shownServings })}
        </span>
      </header>

      {lines.length === 0 ? (
        <>
          <p className={styles.nothing} data-cy="recipe-list-nothing">
            {t("recipe.listNothing")}
          </p>
          {pantryLines.length > 0 ? addAll : null}
          {coveredCount > 0 ? (
            <p className={styles.covered} data-cy="recipe-list-covered">
              {t("recipe.listCovered", { count: coveredCount })}
            </p>
          ) : null}
        </>
      ) : (
        <>
          <p className={styles.lead}>{t("recipe.listLead")}</p>
          <ul className={styles.items}>
            {lines.map((line) => {
              const amount = line.amount;
              const onList = listed.has(line.productId);
              return (
                <li
                  key={line.productId}
                  className={styles.item}
                  data-cy="recipe-list-item"
                  data-on-list={onList}
                >
                  <span className={styles.name} data-cy="recipe-list-item-name">
                    {line.name}
                  </span>
                  {amount !== "" ? (
                    <span
                      className={styles.amount}
                      data-cy="recipe-list-item-amount"
                    >
                      {amount}
                    </span>
                  ) : null}
                  {line.inFridge !== "" ? (
                    <span
                      className={styles.inFridge}
                      data-cy="recipe-list-line-in-fridge"
                    >
                      {t("recipe.listPartlyInFridge", {
                        have: line.inFridge,
                        need: line.need,
                      })}
                    </span>
                  ) : null}
                  {onList ? (
                    <span
                      className={styles.onList}
                      data-cy="recipe-list-item-on-list"
                    >
                      <CheckIcon size={14} />
                      {t("recipe.listOnList")}
                    </span>
                  ) : null}
                </li>
              );
            })}
          </ul>
          {coveredCount > 0 ? (
            <p className={styles.covered} data-cy="recipe-list-covered">
              {t("recipe.listCovered", { count: coveredCount })}
            </p>
          ) : null}
          {addAll}
        </>
      )}

      {pantryLines.length > 0 ? (
        <section className={styles.pantry} aria-labelledby="recipe-pantry-title" data-cy="recipe-pantry-staples">
          <h3 id="recipe-pantry-title" className={styles.pantryTitle}>
            {t("recipe.pantryTitle")}
          </h3>
          <p className={styles.pantryLead}>{t("recipe.pantryLead")}</p>
          <ul className={styles.items}>
            {pantryLines.map((line) => {
              const onList = listed.has(line.productId);
              return (
                <li key={line.productId} className={styles.item} data-cy="recipe-pantry-item" data-on-list={onList}>
                  <span className={styles.name}>{line.name}</span>
                  {line.amount !== "" ? <span className={styles.amount}>{line.amount}</span> : null}
                  {onList ? (
                    <>
                      <span className={cx(styles.onList, styles.pantryOnList)} data-cy={`recipe-pantry-on-list-${line.productId}`}>
                        <CheckIcon size={14} />
                        {t("recipe.listOnList")}
                      </span>
                      <Button
                        variant="ghost"
                        size="sm"
                        className={styles.pantryAdd}
                        iconStart={<CloseIcon size={14} />}
                        aria-label={t("recipe.pantryRemoveAria", { name: line.name })}
                        onClick={() => {
                          remove(line.productId);
                        }}
                        data-cy={`recipe-pantry-remove-${line.productId}`}
                      >
                        {t("recipe.pantryRemove")}
                      </Button>
                    </>
                  ) : (
                    <Button
                      variant="outline"
                      size="sm"
                      className={styles.pantryAdd}
                      iconStart={<PlusIcon size={14} />}
                      loading={pantryBusy === line.productId}
                      aria-label={t("recipe.pantryAddAria", { name: line.name })}
                      onClick={() => {
                        setPantryBusy(line.productId);
                        void requestAddToList({ recipeIds: [recipeId], productIds: [line.productId], servings }).finally(() => {
                          setPantryBusy(null);
                        });
                      }}
                      data-cy={`recipe-pantry-add-${line.productId}`}
                    >
                      {t("recipe.pantryAdd")}
                    </Button>
                  )}
                </li>
              );
            })}
          </ul>
          {listedPantryIds.length > 0 ? (
            <Button
              variant="outline"
              size="sm"
              className={styles.pantryRemoveAll}
              onClick={() => {
                removeMany(listedPantryIds);
              }}
              data-cy="recipe-pantry-remove-all"
            >
              {t("recipe.pantryRemoveAll")}
            </Button>
          ) : null}
        </section>
      ) : null}
    </section>
  );
}
