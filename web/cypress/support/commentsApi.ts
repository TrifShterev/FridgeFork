// API helpers for the comment specs. Owner: qa-test.
//
// The same caution as userRecipesApi.ts: `cy.request` to /auth/login leaves the account's refresh cookie in the browser, so
// call these only before a UI sign-in (and clear the cookies after), or at the very end of a story.
import { ADMIN_RECIPES, ADMIN_SUBMISSIONS, bearer } from './userRecipesApi';

export interface ApiComment {
  id: string;
  threadId: string | null;
  replyToId: string | null;
  replyToName: string | null;
  authorName: string | null;
  isRecipeAuthor: boolean;
  body: string | null;
  isRemoved: boolean;
  canEdit: boolean;
  canDelete: boolean;
}

export interface ApiThread {
  root: ApiComment;
  replies: ApiComment[];
  replyCount: number;
}

export interface ApiCommentPage {
  threads: ApiThread[];
  totalThreads: number;
  hasMore: boolean;
}

/** GET /recipes/{recipeId}/comments (page 1). Pass a token to get `canEdit` / `canDelete` for that account. */
export function listComments(recipeId: string, token?: string): Cypress.Chainable<ApiCommentPage> {
  return cy
    .request<ApiCommentPage>({ url: `/api/v1/recipes/${recipeId}/comments`, ...(token === undefined ? {} : { headers: bearer(token) }) })
    .then((response) => response.body);
}

/** POST /recipes/{recipeId}/comments; yields the whole response so a spec can assert any status. */
export function postComment(token: string, recipeId: string, body: string, replyToId: string | null = null): Cypress.Chainable<Cypress.Response<ApiComment>> {
  return cy.request<ApiComment>({
    method: 'POST',
    url: `/api/v1/recipes/${recipeId}/comments`,
    headers: bearer(token),
    body: { body, replyToId },
    failOnStatusCode: false,
  });
}

/** Every comment of a thread list, roots and replies flattened. */
export function flatten(page: ApiCommentPage): ApiComment[] {
  return page.threads.flatMap((thread) => [thread.root, ...thread.replies]);
}

/** Deletes (DELETE /me/comments/{id}) every comment of the recipe the account may delete. Clean-up at the end of a story. */
export function deleteOwnComments(token: string, recipeId: string): Cypress.Chainable<number> {
  return listComments(recipeId, token).then((page) => {
    const mine = flatten(page).filter((item) => item.canDelete);
    mine.forEach((item) => {
      cy.request({ method: 'DELETE', url: `/api/v1/me/comments/${item.id}`, headers: bearer(token), failOnStatusCode: false });
    });
    return cy.wrap(mine.length, { log: false });
  });
}

/** Approves a pending user recipe as an admin (GET the etag, then POST /admin/submissions/{id}/approve). */
export function approveSubmission(adminToken: string, recipeId: string): Cypress.Chainable<Cypress.Response<unknown>> {
  return cy.request<{ etag: string }>({ url: `${ADMIN_RECIPES}/${recipeId}`, headers: bearer(adminToken) }).then((recipe) =>
    cy.request({
      method: 'POST',
      url: `${ADMIN_SUBMISSIONS}/${recipeId}/approve`,
      headers: { ...bearer(adminToken), 'If-Match': recipe.body.etag },
    }),
  );
}
