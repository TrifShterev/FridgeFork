// Page-level visual baselines of the Kitchen redesign, taken in the real app (the E2E seed, the fake AI): the landing hero, a
// recipe page, a cuisine hub, the SnapMyFridge landing, the login (auth shell), the plans page and, signed in as Pro, Kitchen
// Home, the planner matrix, the shopping receipt and the cookbooks. Desktop 1280 and phone 390 each.
//
// Deterministic by construction: Date is pinned on Kitchen Home and the planner (cy.clock, Date only), fonts are loaded, animations are frozen, the consent
// banner is seeded closed (the global visit overwrite), the transient chrome (toasts, the route progress bar) is hidden with `visibility`, the scrollbars of the capture are hidden, and the one stored timestamp on a
// page ("Updated ...") and the hub and related recipe lists (real seed data, whose order and photos change with every reseed) are hidden. Each snapshot is the first screen (the viewport, shell included). Kitchen Home's rail photos are shown: stub slugs are fixed (the placeholder variant is a hash of the slug), the rail images are forced eager, awaited (complete, naturalWidth > 0, decode) and a few frames are painted before the capture.
//
// Baselines live in cypress/e2e/__image_snapshots__ and depend on OS font rendering: create or refresh them only on purpose:
//   $env:FRIDGEFORK_UPDATE_IMAGES='1'; & web/cypress/scripts/e2e-local.ps1 -Configuration QA -ApiPort 5190 -Spec cypress/e2e/visual-redesign.cy.ts
// Owner: qa-test.
import { apiLogin, signInThroughForm } from '../support/auth';
import { E2E_PRO, POTATO_EGG_RECIPE, PRODUCTS, THREE_PRODUCTS } from '../support/e2eData';
import { freezeAnimations } from '../support/freezeAnimations';
import { stubQuickAddProducts } from '../support/quickAddStub';
import { guardVisualRetries } from '../support/visualRetryGuard';
import { fillList, freshAccount } from '../support/shoppingListApi';

// The comparison skips anti-aliased pixels, so changed text counts for little: a new text on every plan card was only 0.63 % and
// passed the default limit of 1 %. Identical pages differ by less than 0.1 %.
const MATCH = {
  maxDiffThreshold: 0.002,
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const SIZES = [
  { name: 'desktop', width: 1280, height: 900 },
  { name: '390', width: 390, height: 844 },
] as const;

/** A fixed "today" (the planner week, the greeting and "member since" never move). */
/** Local 10:00 on that day in any time zone (the greeting reads the local hour: "Good morning"). */
const NOW = new Date(2026, 10, 18, 10, 0, 0).getTime();

/** Waits for the web fonts and the page, hides what is transient or overlapping, and stops every animation. */
function settle(readyCy: string): void {
  cy.dataCy(readyCy).should('be.visible');
  // Nothing half-loaded: every skeleton (data-cy ending in -loading or -skeleton) is gone.
  cy.get('[data-cy$="-loading"], [data-cy$="-skeleton"]', { timeout: 20000 }).should('not.exist');
  cy.document().its('fonts.status').should('eq', 'loaded');
  // Lazy photos (the placeholder photos on the rail) may be deferred by the browser: load them all now.
  // The rail may re-render its tickets (new lazy images), so this retries until every rail photo is loaded.
  cy.document().should((doc) => {
    const rail = Array.from(doc.querySelectorAll<HTMLImageElement>('[data-cy="home-rail"] img'));
    rail.forEach((img) => {
      if (img.loading === 'lazy') img.loading = 'eager';
    });
    rail.forEach((img) => {
      expect(img.complete && img.naturalWidth > 0, `rail photo ${img.currentSrc} loaded`).to.eq(true);
    });
  });
  // Every image in the first screen is decoded (a half-loaded photo is a different picture).
  cy.get('img').should(($images) => {
    $images.each((_, image) => {
      const img = image;
      if (img.getBoundingClientRect().top < window.innerHeight) {
        expect(img.complete, `image ${img.currentSrc} complete`).to.eq(true);
        expect(img.naturalWidth, `image ${img.currentSrc} has pixels`).to.be.greaterThan(0);
      }
    });
  });
  // Decoded (async decoding), not just fetched.
  cy.document().then((doc) => {
    const visible = Array.from(doc.querySelectorAll('img')).filter((image) => image.getBoundingClientRect().top < window.innerHeight);
    return Cypress.Promise.all(visible.map((image) => image.decode().catch(() => undefined)));
  });
  cy.document().then((doc) => {
    if (doc.getElementById('qa-visual-hide')) return;
    const style = doc.createElement('style');
    style.id = 'qa-visual-hide';
    style.textContent =
      '[data-cy="toast-region"], [data-cy="nav-progress"], [data-cy="recipe-updated"], [data-cy="hub-cuisine-grid"], [data-cy="recipe-related"] { visibility: hidden !important; } html { scrollbar-width: none !important; } ::-webkit-scrollbar { display: none !important; }';
    doc.head.appendChild(style);
  });
  freezeAnimations();
}

/** The first screen of the page (the viewport, scrolled to the top), shell included: tall element captures hang in Electron. */
function snapshotScreen(readyCy: string): void {
  settle(readyCy);
  cy.scrollTo('top', { ensureScrollable: false });
  paintFrames();
  cy.matchImage({ ...MATCH, screenshotConfig: { capture: 'viewport' } });
}

/** Lets the browser paint: a decoded photo can still be missing from the first frames after a scroll or a style change. */
function paintFrames(): void {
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
}

SIZES.forEach(({ name, width, height }) => {
  describe(`Redesign visual baselines: public pages (${name})`, { responseTimeout: 60000, retries: { runMode: 2, openMode: 0 } }, () => {
    guardVisualRetries();
    beforeEach(() => {
      cy.viewport(width, height);
    });

    it('the landing hero', () => {
      // The chips are fixed: the real category lists follow usage counts that other specs change.
      stubQuickAddProducts();
      cy.visit('/en');
      // The quick-add chips come from the catalogue: wait for them.
      cy.dataCy('landing-quick-add').find('li').should('have.length.greaterThan', 2);
      // All four category queries answered: no chip skeleton (an aria-hidden li) is left, and the chips are the real ones.
      cy.dataCy('landing-quick-add').find('li[aria-hidden="true"]').should('not.exist');
      cy.dataCy('landing-quick-add').find('[data-cy="fridge-quick-add-chip"]').should('have.length.greaterThan', 6);
      settle('landing-hero');
      cy.scrollTo('top', { ensureScrollable: false });
      cy.matchImage({ ...MATCH, screenshotConfig: { capture: 'viewport' } });
    });

    it('a recipe page', () => {
      cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);
      cy.dataCy('recipe-topbar').should('exist');
      snapshotScreen('recipe-breadcrumb');
    });

    it('a cuisine hub page', () => {
      cy.visit('/en/recipes/cuisine/bulgarian');
      snapshotScreen('hub-cuisine-page');
    });

    it('the SnapMyFridge landing', () => {
      cy.visit('/en/snap-my-fridge');
      snapshotScreen('snap-landing-page');
    });

    it('the login page in the auth shell', () => {
      cy.visit('/en/login');
      snapshotScreen('auth-tabs');
    });

    it('the plans page', () => {
      cy.visit('/en/pro');
      snapshotScreen('pro-title');
    });
  });

  describe(`Redesign visual baselines: signed in as Pro (${name})`, { testIsolation: true, responseTimeout: 60000, retries: { runMode: 2, openMode: 0 } }, () => {
    guardVisualRetries();
    let bookId = '';

    before(() => {
      freshAccount(E2E_PRO).then((token) => {
        fillList(token);
        // Three products in the server fridge: Kitchen Home then shows the spin hero and the first rail of tickets.
        // (An EMPTY fridge leaves the desktop Home on a skeleton for ever: reported to frontend, see the QA-1d handoff.)
        THREE_PRODUCTS.forEach((key) => {
          const name = PRODUCTS[key].en;
          cy.request<{ items: { id: string; name: string }[] }>({ url: '/api/v1/products', qs: { search: name, lang: 'en', limit: 8 } }).then(({ body }) => {
            const exact = body.items.find((item) => item.name.toLowerCase() === name.toLowerCase());
            expect(exact, `seeded product "${name}"`).to.exist;
            cy.request({ method: 'POST', url: '/api/v1/me/fridge/items', headers: { Authorization: `Bearer ${token}` }, body: { items: [{ productId: (exact as { id: string }).id }] } })
              .its('status')
              .should('eq', 200);
          });
        });
        // A cookbook needs at least one saved recipe: save one, then file it.
        const headers = { Authorization: `Bearer ${token}` };
        cy.request<{ id: string }>({ url: `/api/v1/recipes/${POTATO_EGG_RECIPE.slug}`, qs: { lang: 'en' } }).then(({ body: recipe }) => {
          cy.request({ method: 'PUT', url: `/api/v1/me/saved-recipes/${recipe.id}`, headers }).its('status').should('eq', 204);
          cy.request<{ id: string }>({
            method: 'POST',
            url: '/api/v1/me/cookbooks',
            headers,
            body: { name: 'Weeknight dinners', description: null, entries: [{ kind: 'recipe', id: recipe.id }] },
          }).then(({ body }) => {
            bookId = body.id;
          });
        });
      });
    });

    after(() => {
      if (bookId === '') return;
      apiLogin(E2E_PRO).then((token) => {
        cy.request({ method: 'DELETE', url: `/api/v1/me/cookbooks/${bookId}`, headers: { Authorization: `Bearer ${token}` }, failOnStatusCode: false });
      });
    });

    beforeEach(() => {
      cy.viewport(width, height);
      signInThroughForm('en', E2E_PRO);
    });

    it('Kitchen Home', () => {
      // The suggestions are stubbed: the real engine's picks (and their photos) are not part of this snapshot.
      const recipe = (n: number, title: string, course: string) => ({
        recipeId: `00000000-0000-0000-0000-00000000000${n}`,
        slug: `stub-${n}`,
        title,
        language: 'en',
        origin: 'catalogue',
        course,
        cuisine: 'bulgarian',
        minutes: 20 + n * 5,
        difficulty: 'easy',
        coverage: 1,
        requiredCount: 3,
        matchedCount: 3,
        usedProductIds: [],
        missing: [],
        diets: [],
      });
      cy.intercept('POST', '/api/v1/suggestions', {
        statusCode: 200,
        body: {
          gate: 'recipes',
          productCount: 3,
          source: 'local',
          recipes: [recipe(1, 'Stub soup', 'starter'), recipe(2, 'Stub stew', 'main'), recipe(3, 'Stub cake', 'dessert')],
          menus: [],
          ignoredProductIds: [],
          hasMoreRecipes: false,
        },
      });
      cy.clock(NOW, ['Date']);
      cy.visit('/en');
      cy.dataCy('home-page').should('be.visible');
      // The data has arrived: the tablet and desktop rail (or invite), or the phone's stat tiles and tonight card.
      cy.get('[data-cy="home-rail"], [data-cy="home-invite"], [data-cy="home-stat-fridge"]').should('exist');
      cy.get('body').then(($body) => {
        if ($body.find('[data-cy="home-mobile"]').length > 0) {
          cy.dataCy('home-stat-fridge').should('not.contain.text', '·');
          cy.dataCy('home-stat-saved').should('not.contain.text', '·');
          cy.get('[data-cy="home-tonight-plan"], [data-cy="home-tonight-recipe"]').should('exist');
        }
      });
      snapshotScreen('home-page');
    });

    it('the planner matrix', () => {
      // Today is pinned so the week and the highlighted day never move.
      cy.clock(NOW, ['Date']);
      cy.visit('/en/dashboard?tab=planner');
      snapshotScreen('kitchen-planner');
    });

    it('the shopping receipt', () => {
      cy.visit('/en/shopping-list');
      snapshotScreen('shopping-list-page');
    });

    it('the cookbooks', () => {
      cy.visit('/en/dashboard?tab=cookbooks');
      snapshotScreen('kitchen-cookbooks');
    });
  });
});
