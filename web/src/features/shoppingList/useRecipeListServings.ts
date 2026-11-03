/**
 * The servings to send when the recipe page adds its missing products: the ones on screen when they differ from the
 * recipe's own, otherwise undefined (a recipe added at its default portions keeps the default amounts).
 */
export function useRecipeListServings(shown: number, recipeDefault: number): { servings: number | undefined; isDefault: boolean } {
  const isDefault = shown === recipeDefault;
  return { servings: isDefault ? undefined : shown, isDefault };
}
