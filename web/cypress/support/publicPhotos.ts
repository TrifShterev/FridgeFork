/// <reference types="cypress" />
// Serves the site's own photos (web/public/images/...) to a component spec. In component mode the Cypress dev server
// serves `public/` under its own base (/__cypress/src/), so a root-relative `/images/...` request is a 404 there and the
// <img> never decodes. The spec answers those requests with the real file instead: the bytes are read once, before the
// test mounts, and the intercept replies with them (binary body, correct content-type). Owner: qa-test.

/** The content-type of a site photo, by its extension. */
const CONTENT_TYPES: Record<string, string> = {
  webp: 'image/webp',
  png: 'image/png',
  jpg: 'image/jpeg',
  jpeg: 'image/jpeg',
};

/** The bytes of each photo already read from disk, by its root-relative URL (for example `/images/about/x.webp`). */
const photoBytes = new Map<string, ArrayBuffer>();

/** The content-type for a photo URL, from its extension. */
function contentTypeOf(url: string): string {
  const extension = url.slice(url.lastIndexOf('.') + 1).toLowerCase();
  const type = CONTENT_TYPES[extension];
  if (!type) throw new Error(`publicPhotos: no content-type for ${url}`);
  return type;
}

/**
 * Reads the given root-relative photo URLs from `web/public` into memory. Call it in a `beforeEach`, before the mount.
 * A missing file fails the test right here, with its name, instead of as an empty image later.
 */
export function loadPublicPhotos(urls: ReadonlyArray<string>): void {
  urls.forEach((url) => {
    cy.readFile(`public${url}`, 'base64').then((base64: string) => {
      const bytes = Cypress.Buffer.from(base64, 'base64');
      // Copy the bytes into a standalone ArrayBuffer (a Buffer may share a larger pooled one).
      photoBytes.set(url, bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength));
    });
  });
}

/**
 * Answers every GET of `/images/**` with the photo read by `loadPublicPhotos`. A photo that was not loaded is passed
 * through untouched. `no-store` keeps the browser from reusing a stub across tests of the same spec.
 */
export function stubPublicPhotos(alias = 'publicPhoto'): void {
  cy.intercept({ method: 'GET', pathname: '/images/**' }, (req) => {
    const url = new URL(req.url).pathname;
    const body = photoBytes.get(url);
    if (!body) {
      req.continue();
      return;
    }
    req.reply({
      statusCode: 200,
      headers: { 'content-type': contentTypeOf(url), 'cache-control': 'no-store' },
      body,
    });
  }).as(alias);
}
