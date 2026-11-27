// Page-level visual baselines of the blog: the index (page 1) and one article, at desktop 1280 and phone 390, in the real app
// (static content, real article photos: nothing here depends on the seed except the layout shell). The first screen is captured
// (viewport, shell included). Determinism as in visual-redesign.cy.ts: fonts loaded, every first-screen image decoded, animations
// frozen, the consent banner seeded closed by the global visit overwrite, scrollbars hidden.
//
// Baselines live in cypress/e2e/__image_snapshots__ and depend on OS font rendering: create or refresh them only on purpose:
//   $env:FRIDGEFORK_UPDATE_IMAGES='1'; & web/cypress/scripts/e2e-local.ps1 -Configuration QA -ApiPort 5190 -Spec cypress/e2e/visual-blog.cy.ts
// Owner: qa-test.
import { freezeAnimations } from '../support/freezeAnimations';
import { guardVisualRetries } from '../support/visualRetryGuard';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const SIZES = [
  { name: 'desktop', width: 1280, height: 900 },
  { name: '390', width: 390, height: 844 },
] as const;

/** A pillar article of the English blog (its slug is the file name; the page is static content). */
const ARTICLE = '/en/blog/how-to-stop-wasting-food';

function settleAndSnap(readyCy: string): void {
  cy.dataCy(readyCy).should('be.visible');
  cy.get('[data-cy$="-loading"], [data-cy$="-skeleton"]', { timeout: 20000 }).should('not.exist');
  cy.document().its('fonts.status').should('eq', 'loaded');
  cy.get('img').should(($images) => {
    $images.each((_, image) => {
      const img = image as HTMLImageElement;
      if (img.getBoundingClientRect().top < window.innerHeight) {
        expect(img.complete, `image ${img.currentSrc} complete`).to.eq(true);
        expect(img.naturalWidth, `image ${img.currentSrc} has pixels`).to.be.greaterThan(0);
      }
    });
  });
  cy.document().then((doc) => {
    const visible = Array.from(doc.querySelectorAll('img')).filter((image) => image.getBoundingClientRect().top < window.innerHeight);
    return Cypress.Promise.all(visible.map((image) => image.decode().catch(() => undefined)));
  });
  cy.document().then((doc) => {
    if (doc.getElementById('qa-visual-hide')) return;
    const style = doc.createElement('style');
    style.id = 'qa-visual-hide';
    style.textContent = '[data-cy="toast-region"], [data-cy="nav-progress"] { visibility: hidden !important; } html { scrollbar-width: none !important; } ::-webkit-scrollbar { display: none !important; }';
    doc.head.appendChild(style);
  });
  freezeAnimations();
  cy.scrollTo('top', { ensureScrollable: false });
  cy.window().then(
    (win) =>
      new Cypress.Promise<void>((resolve) => {
        let frames = 0;
        const tick = () => {
          frames += 1;
          if (frames >= 6) resolve();
          else win.requestAnimationFrame(tick);
        };
        win.requestAnimationFrame(tick);
      }),
  );
  cy.matchImage({ ...MATCH, screenshotConfig: { capture: 'viewport' } });
}

SIZES.forEach(({ name, width, height }) => {
  describe(`Blog visual baselines (${name})`, { responseTimeout: 60000, retries: { runMode: 2, openMode: 0 } }, () => {
    guardVisualRetries();
    beforeEach(() => {
      cy.viewport(width, height);
    });

    it('the blog index', () => {
      cy.visit('/en/blog');
      settleAndSnap('blog-page');
    });

    it('an article', () => {
      cy.visit(ARTICLE);
      settleAndSnap('blog-post');
    });
  });
});
