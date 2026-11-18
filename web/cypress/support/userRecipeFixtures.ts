// Fixtures for the user-recipe component specs (MyRecipeCard, ProductPicker). Owner: qa-test.
import type { MyRecipeSummaryDto } from '../../src/api/generated/model/myRecipeSummaryDto';

const BOTH_TRANSLATIONS = [
  { lang: 'en', status: 'source' },
  { lang: 'bg', status: 'machine' },
  { lang: 'fi', status: 'machine' },
] as const;

/** A pending recipe written in English with both machine translations; `overrides` changes any field. */
export function myRecipe(overrides: Partial<MyRecipeSummaryDto> = {}): MyRecipeSummaryDto {
  return {
    id: 'a1b2c3d4-0000-4000-8000-000000000001',
    slug: 'creamy-tomato-soup',
    title: 'Creamy tomato soup',
    status: 'pending',
    moderationNote: null,
    translationMissing: false,
    canEdit: true,
    sourceLang: 'en',
    languages: [...BOTH_TRANSLATIONS],
    minutes: 45,
    course: 'starter',
    createdAt: '2026-11-01T12:00:00Z',
    updatedAt: '2026-11-02T12:00:00Z',
    etag: '"v1"',
    requestedVisibility: null,
    canRequestVisibilityChange: false,
    inKitchen: false,
    ...overrides,
  };
}

export const PENDING = myRecipe();

export const REJECTED = myRecipe({
  id: 'a1b2c3d4-0000-4000-8000-000000000002',
  slug: 'lamb-stew',
  title: 'Slow lamb stew',
  status: 'rejected',
  moderationNote: 'Please add the real cooking time and a pinch of salt.',
  minutes: 150,
  course: 'main',
});

/** Approved and public: the title links to the recipe, Print and Make private are offered, the recipe is in My Kitchen. */
export const PUBLIC = myRecipe({
  id: 'a1b2c3d4-0000-4000-8000-000000000003',
  slug: 'poppy-seed-cake',
  title: 'Poppy seed cake',
  status: 'public',
  canEdit: false,
  minutes: 70,
  course: 'dessert',
  canRequestVisibilityChange: true,
  inKitchen: true,
});

/** Approved and private (the author's only): like PUBLIC, but the button offers Make public. */
export const PRIVATE = myRecipe({
  id: 'a1b2c3d4-0000-4000-8000-000000000004',
  slug: 'hidden-dish',
  title: 'A private family dish',
  status: 'private',
  canEdit: false,
  course: null,
  canRequestVisibilityChange: true,
  inKitchen: false,
});

/** Pending, and the AI translation did not finish: only the source language exists. */
export const TRANSLATION_MISSING = myRecipe({
  id: 'a1b2c3d4-0000-4000-8000-000000000005',
  slug: 'bean-stew',
  title: 'Bean stew from grandma',
  translationMissing: true,
  languages: [{ lang: 'en', status: 'source' }],
  course: 'main',
});

/** Approved and public with a visibility change waiting for a reviewer. */
export const PUBLIC_WITH_REQUEST = myRecipe({
  ...PUBLIC,
  id: 'a1b2c3d4-0000-4000-8000-000000000006',
  slug: 'pending-change',
  title: 'Waiting to go private',
  requestedVisibility: 'private',
  canRequestVisibilityChange: false,
});

export const ALL_STATUSES: readonly MyRecipeSummaryDto[] = [PENDING, REJECTED, PUBLIC, TRANSLATION_MISSING, PRIVATE];
