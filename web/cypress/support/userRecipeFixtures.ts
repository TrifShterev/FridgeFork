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

export const APPROVED = myRecipe({
  id: 'a1b2c3d4-0000-4000-8000-000000000003',
  slug: 'poppy-seed-cake',
  title: 'Poppy seed cake',
  status: 'approved',
  canEdit: false,
  minutes: 70,
  course: 'dessert',
});

export const HIDDEN = myRecipe({
  id: 'a1b2c3d4-0000-4000-8000-000000000004',
  slug: 'hidden-dish',
  title: 'A dish an admin took down',
  status: 'hidden',
  canEdit: false,
  course: null,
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

export const ALL_STATUSES: readonly MyRecipeSummaryDto[] = [PENDING, REJECTED, APPROVED, TRANSLATION_MISSING, HIDDEN];
