/// <reference types="cypress" />
// Stubs for recipe photos (no network, owner: qa-test). The API serves a photo at `/api/v1/media/recipes/<32 hex>.webp`;
// the browser asks for that file, so a spec answers with a small SVG picture (a real image the browser decodes, so its
// `naturalWidth` is known) or with a failure (the card and the page must then fall back to the tinted placeholder).
// The SVG is text, which is why it is served as image/svg+xml: a body of binary WebP cannot be written as a string.

/** The 32-hex key of the stub photo. */
export const PHOTO_KEY = '0123456789abcdef0123456789abcdef';

/** The path the API returns as `imageUrl` for the stub photo. */
export const PHOTO_PATH = `/api/v1/media/recipes/${PHOTO_KEY}.webp`;

/** Matches any recipe photo request of the page. */
const PHOTO_REQUEST = { method: 'GET', pathname: '/api/v1/media/recipes/*' } as const;

/** A 640 x 480 picture: an orange dish on a plate, drawn as shapes so the decoded image has real colour and size. */
const PHOTO_SVG =
  '<svg xmlns="http://www.w3.org/2000/svg" width="640" height="480" viewBox="0 0 640 480">' +
  '<rect width="640" height="480" fill="#d9c7a6"/>' +
  '<circle cx="320" cy="240" r="190" fill="#f4f1ea"/>' +
  '<circle cx="320" cy="240" r="150" fill="#c8793a"/>' +
  '<circle cx="290" cy="215" r="34" fill="#7a3b12"/>' +
  '<circle cx="356" cy="262" r="26" fill="#2f6b2f"/>' +
  '</svg>';

// `no-store`: the browser keeps the picture in its memory cache for the whole spec, and a later test that mounts the same
// URL would then never send a request, so its `cy.wait('@alias')` would wait forever.

/** Every recipe photo request is answered with the stub picture. Wait for it with `cy.wait('@' + alias)`. */
export function stubPhotoLoads(alias = 'photo'): void {
  cy.intercept(PHOTO_REQUEST, {
    statusCode: 200,
    headers: { 'content-type': 'image/svg+xml', 'cache-control': 'no-store' },
    body: PHOTO_SVG,
  }).as(alias);
}

/** Every recipe photo request fails with a 404, so the `<img>` fires its error event. */
export function stubPhotoFails(alias = 'photo'): void {
  cy.intercept(PHOTO_REQUEST, { statusCode: 404, headers: { 'cache-control': 'no-store' }, body: '' }).as(alias);
}
