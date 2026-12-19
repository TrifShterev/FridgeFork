import type { RecipeCardDto } from '../../api/generated/model/recipeCardDto';
import { toCardNutrition, type CardNutrition } from '../../ui/nutritionFormat';

/** The `nutrition` prop of RecipeCard / RecipeTicket from a card DTO; empty (no badge) when the API sends no value (feature off, Low, Unavailable). */
export function cardNutrition(recipe: Pick<RecipeCardDto, 'energyKcalPerServing' | 'nutritionStatus'>): { nutrition?: CardNutrition } {
  const nutrition = toCardNutrition(recipe.energyKcalPerServing, recipe.nutritionStatus);
  return nutrition ? { nutrition } : {};
}
