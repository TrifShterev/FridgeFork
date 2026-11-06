import { useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useIsSignedIn } from '../../api/authToken';
import { getListRecipeCommentsQueryKey, useListRecipeComments } from '../../api/generated/endpoints/comments/comments';

/**
 * One page of a recipe's comment threads (20 threads, newest first). Public; when signed in the answer also says what
 * the caller may edit or delete, so the key includes the sign-in state and the list reloads when it changes.
 */
export function useRecipeCommentsPage(recipeId: string, page: number) {
  const signedIn = useIsSignedIn();
  const params = { page };
  return useListRecipeComments(recipeId, params, {
    query: {
      queryKey: [...getListRecipeCommentsQueryKey(recipeId, params), signedIn],
      // Moderation (admin hide/edit/delete/restore) can change the thread while the reader is elsewhere in the app,
      // so always reload when the list is shown again.
      staleTime: 0,
      refetchOnMount: 'always',
    },
  });
}

/** Reloads every loaded page of the recipe's comments (after a post, edit or delete). */
export function useRefreshRecipeComments(recipeId: string): () => Promise<void> {
  const queryClient = useQueryClient();
  return useCallback(
    () => queryClient.invalidateQueries({ queryKey: [getListRecipeCommentsQueryKey(recipeId)[0]] }),
    [queryClient, recipeId],
  );
}
