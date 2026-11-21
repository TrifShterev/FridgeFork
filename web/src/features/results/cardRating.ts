import type { RecipeCardDto } from '../../api/generated/model/recipeCardDto';

/** The `rating` prop of RecipeCard from a card DTO; empty (no badge) until the recipe has at least one vote. */
export function cardRating(recipe: Pick<RecipeCardDto, 'ratingAverage' | 'ratingCount'>): { rating?: { average: number; count: number } } {
  const { ratingAverage, ratingCount } = recipe;
  if (ratingAverage === null || ratingAverage === undefined || ratingCount === undefined || ratingCount < 1) return {};
  return { rating: { average: ratingAverage, count: ratingCount } };
}
