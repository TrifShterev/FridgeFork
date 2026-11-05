// Fixtures for the comment component specs (CommentItem, RecipeComments). Owner: qa-test.
import type { CommentDto } from '../../src/api/generated/model/commentDto';
import type { CommentPageResponse } from '../../src/api/generated/model/commentPageResponse';
import type { CommentThreadDto } from '../../src/api/generated/model/commentThreadDto';

/** A normal, visible top-level comment by "Ann" with no actions; `overrides` changes any field. */
export function comment(overrides: Partial<CommentDto> = {}): CommentDto {
  return {
    id: 'c0000000-0000-4000-8000-000000000001',
    threadId: null,
    replyToId: null,
    replyToName: null,
    authorName: 'Ann',
    isAuthorDeleted: false,
    isRecipeAuthor: false,
    body: 'Made this last night, it was lovely.',
    createdAt: '2026-11-01T12:00:00Z',
    editedAt: null,
    isRemoved: false,
    canEdit: false,
    canDelete: false,
    ...overrides,
  };
}

export const ROOT = comment();

export const EDITED = comment({ id: 'c0000000-0000-4000-8000-000000000002', editedAt: '2026-11-01T13:30:00Z' });

export const AUTHOR = comment({
  id: 'c0000000-0000-4000-8000-000000000003',
  authorName: 'Granny',
  isRecipeAuthor: true,
  body: 'Thank you! Bake it a little longer if your oven is weak.',
});

export const REPLY = comment({
  id: 'c0000000-0000-4000-8000-000000000004',
  threadId: ROOT.id,
  replyToId: ROOT.id,
  replyToName: 'Ann',
  authorName: 'Bob',
  body: 'Did you change anything?',
  createdAt: '2026-11-01T14:00:00Z',
});

export const REMOVED = comment({
  id: 'c0000000-0000-4000-8000-000000000005',
  authorName: null,
  body: null,
  isRemoved: true,
});

export const OWN = comment({ id: 'c0000000-0000-4000-8000-000000000006', authorName: 'Cook', canEdit: true, canDelete: true });

/** A thread: the root plus replies, `replyCount` counting the replies that are not placeholders. */
export function thread(root: CommentDto, ...replies: CommentDto[]): CommentThreadDto {
  return { root, replies, replyCount: replies.filter((reply) => !reply.isRemoved).length };
}

/** A page of the public list answer. */
export function commentPage(threads: CommentThreadDto[], overrides: Partial<CommentPageResponse> = {}): CommentPageResponse {
  return { threads, page: 1, pageSize: 20, totalThreads: threads.length, hasMore: false, ...overrides };
}
