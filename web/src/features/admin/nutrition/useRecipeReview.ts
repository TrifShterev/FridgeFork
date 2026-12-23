import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import {
  getGetAdminRecipeNutritionQueryKey,
  getListRecipeNutritionReviewQueryKey,
  useSetRecipeNutritionReview,
} from '../../../api/generated/endpoints/admin/admin';
import { useLanguage } from '../../../i18n/useLanguage';

/** Everything that shows a recipe's nutrition: the review list, its admin section (any language) and the public pages. */
export function invalidateRecipeNutrition(queryClient: QueryClient, recipeId: string) {
  return Promise.all([
    queryClient.invalidateQueries({ queryKey: getListRecipeNutritionReviewQueryKey() }),
    queryClient.invalidateQueries({ queryKey: getGetAdminRecipeNutritionQueryKey(recipeId) }),
    queryClient.invalidateQueries({
      predicate: (query) => typeof query.queryKey[0] === 'string' && query.queryKey[0].startsWith('/api/v1/recipes'),
    }),
  ]);
}

export interface RecipeReviewOutcome {
  accepted: boolean;
  /** Undefined on success. */
  error?: unknown;
}

/**
 * Accept / undo for one recipe. `onDone` runs after the refetch, also when the caller has unmounted meanwhile (the row
 * left the list), and the mutation stays pending until then, so there is no double submit.
 */
export function useRecipeReview(recipeId: string, onDone: (outcome: RecipeReviewOutcome) => void) {
  const lang = useLanguage();
  const queryClient = useQueryClient();
  const mutation = useSetRecipeNutritionReview({
    mutation: {
      onSettled: async (_data, error, variables) => {
        // Reload after a failure too: a 409 means the values on screen are old.
        await invalidateRecipeNutrition(queryClient, recipeId);
        onDone({ accepted: variables.data.accepted === true, ...(error === null ? {} : { error }) });
      },
    },
  });
  return {
    isPending: mutation.isPending,
    /** `calculatedAt` goes back exactly as received: a re-formatted date loses decimals and never matches. */
    submit: (accepted: boolean, calculatedAt: string | null) => {
      mutation.mutate({ id: recipeId, data: { accepted, calculatedAt }, params: { lang } });
    },
  };
}
