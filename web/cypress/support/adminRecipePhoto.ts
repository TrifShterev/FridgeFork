/// <reference types="cypress" />
// Fixtures for the admin recipe photo section (component specs): a recipe as GET /admin/recipes/{id} returns it, the three
// photo states, and small generated pictures to choose. Owner: qa-test.
import type { AdminRecipeResponse } from '../../src/api/generated/model/adminRecipeResponse';
import { pngPhoto } from './testImages';

export const PHOTO_RECIPE_ID = '00000000-0000-0000-0000-0000000000b1';
export const PHOTO_ADMIN_PATH = `/api/v1/admin/recipes/${PHOTO_RECIPE_ID}/photo`;
export const ETAG_BEFORE = '"etag-before"';
export const ETAG_AFTER = '"etag-after"';

/** The photo URL of a stored upload. */
export const UPLOADED_PATH = '/api/v1/media/recipes/fedcba9876543210fedcba9876543210.webp';

/** A recipe without a photo, as the admin page loads it. */
export function photoRecipe(patch: Partial<AdminRecipeResponse> = {}): AdminRecipeResponse {
  return {
    id: PHOTO_RECIPE_ID,
    slug: 'photo-soup',
    origin: 'catalogue',
    sourceLang: 'bg',
    visibility: 'public',
    requestedVisibility: null,
    authorId: null,
    externalId: null,
    course: 'main',
    cuisine: 'bulgarian',
    classification: 'confirmed',
    difficulty: 'easy',
    sourceCategory: null,
    sourceUrl: null,
    minutes: 30,
    prepMinutes: null,
    cookMinutes: null,
    baseServings: 4,
    finalWeightGrams: null,
    hasImage: false,
    imageUrl: null,
    imageCredit: null,
    imageCreditUrl: null,
    imageSource: 'none',
    moderationNote: null,
    createdAt: '2026-11-01T10:00:00Z',
    updatedAt: '2026-11-01T10:00:00Z',
    adminEditedAt: null,
    deletedAt: null,
    etag: ETAG_BEFORE,
    translations: [],
    ingredients: [],
    steps: [],
    ...patch,
  };
}

/** A recipe with a stock photo (credited to its source). */
export function stockPhotoRecipe(patch: Partial<AdminRecipeResponse> = {}): AdminRecipeResponse {
  return photoRecipe({
    hasImage: true,
    imageUrl: '/api/v1/media/recipes/0123456789abcdef0123456789abcdef.webp',
    imageSource: 'stock',
    imageCredit: 'FoodiesFeed',
    imageCreditUrl: 'https://www.foodiesfeed.com/free-food-photo/pizza',
    ...patch,
  });
}

/** A recipe with an admin-uploaded photo and a credit. */
export function uploadedPhotoRecipe(patch: Partial<AdminRecipeResponse> = {}): AdminRecipeResponse {
  return photoRecipe({
    hasImage: true,
    imageUrl: UPLOADED_PATH,
    imageSource: 'uploaded',
    imageCredit: 'Ana Petrova',
    imageCreditUrl: 'https://example.test/ana',
    etag: ETAG_AFTER,
    ...patch,
  });
}

/** A valid PNG to choose in the picker (the browser decodes it for the preview). */
export function chosenPng(name = 'dish.png', seed = 1) {
  return { contents: Cypress.Buffer.from(pngPhoto(48, 48, seed)), fileName: name, mimeType: 'image/png' };
}

/** The text of a recorded multipart request body, enough to look for the form field names. */
export function multipartText(body: unknown): string {
  if (typeof body === 'string') return body;
  if (Object.prototype.toString.call(body) === '[object ArrayBuffer]') {
    return new TextDecoder('latin1').decode(body as ArrayBuffer);
  }
  return String(body);
}

export {};
