// The admin "Cooking time" filter on the recipe list and the review queue, the bounds it sends (also on the bulk
// "approve all matching" preview and approval), the ?time= URL parameter, and the full-width "Search by title" row.
//
// Real app, API and seeded database. One admin login (each authenticator code is accepted once), so the flow is one
// ordered story: `testIsolation: false` keeps the page and the in-memory access token between the tests. The queue
// counts are read relative to the state at the start, and the bulk approval is undone before the end.
import { E2E_ADMIN } from '../support/e2eData';
import { t } from '../support/i18n';

interface ListBody {
  items: { minutes: number }[];
  totalCount: number;
}

type Bucket = 'any' | '15' | '30' | '60' | '120' | 'over120';

function enterAdminCredentials() {
  cy.dataCy('auth-login-email').type(E2E_ADMIN.email);
  cy.dataCy('auth-login-password').type(E2E_ADMIN.password);
  cy.dataCy('auth-login-submit').click();
  cy.dataCy('auth-code-step').should('be.visible');
  cy.task<string>('totp', E2E_ADMIN.totpKey).then((code) => {
    cy.dataCy('auth-code-code').type(code);
  });
  cy.dataCy('auth-code-submit').click();
}

/** The query string of an intercepted request as a URLSearchParams. */
function paramsOf(url: string): URLSearchParams {
  return new URL(url).searchParams;
}

function expectBounds(params: URLSearchParams, bounds: { minMinutes?: string; maxMinutes?: string }) {
  expect(params.get('minMinutes'), 'minMinutes').to.equal(bounds.minMinutes ?? null);
  expect(params.get('maxMinutes'), 'maxMinutes').to.equal(bounds.maxMinutes ?? null);
}

/** Selects a bucket in an admin filter bar (the select sits on `data-cy`). */
function chooseTime(select: string, bucket: Bucket) {
  cy.dataCy(select).select(bucket);
}

/**
 * The search field is the first control of the filter card, sits above every other control, and spans the card's
 * inner width. `selector` is the card, `search` the search input.
 */
function expectSearchRowFullWidth(card: string, search: string, viewportWidth: number) {
  cy.dataCy(card).then(($card) => {
    const cardEl = $card[0] as HTMLElement;
    const style = getComputedStyle(cardEl);
    const inner = cardEl.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);

    cy.dataCy(search).then(($input) => {
      const input = $input[0] as HTMLInputElement;
      const field = input.closest('div') as HTMLElement;
      const cardRect = cardEl.getBoundingClientRect();
      const fieldRect = field.getBoundingClientRect();
      const inputRect = input.getBoundingClientRect();

      expect(Math.abs(fieldRect.width - inner), `search row ${fieldRect.width}px vs card inner width ${inner}px at ${viewportWidth}px`).to.be.at.most(2);
      expect(inputRect.width, 'the input fills its row').to.be.at.least(inner - 2);
      expect(fieldRect.left, 'starts at the card content edge').to.be.closeTo(cardRect.left + parseFloat(style.paddingLeft), 2);

      const controls = Array.from(cardEl.querySelectorAll('input, select, button, textarea'));
      expect(controls[0], 'first control in the card').to.equal(input);
      controls.slice(1).forEach((control) => {
        expect(control.getBoundingClientRect().top, 'every other control is below the search').to.be.at.least(inputRect.bottom - 1);
      });
    });
  });
}

describe('Admin cooking-time filter (one admin login, ordered)', { testIsolation: false, retries: 0 }, () => {
  let unfilteredQueueTotal = 0;

  before(() => {
    cy.visit('/en/admin/recipes');
    cy.location('pathname').should('eq', '/en/login');
    enterAdminCredentials();
    cy.location('pathname').should('eq', '/en/admin/recipes');
    cy.dataCy('admin-recipes').should('be.visible');
  });

  // ---------------------------------------------------------------- recipe list

  it('recipe list: the time select lists the six buckets and starts on any time', () => {
    cy.dataCy('admin-recipes-filter-time').should('have.value', 'any');
    cy.dataCy('admin-recipes-filter-time').find('option').should('have.length', 6);
    cy.dataCy('admin-recipes-filter-time')
      .parent()
      .find('label')
      .should('have.text', t('en', 'cookingTime.label'));
    cy.dataCy('admin-recipes-row').should('have.length.greaterThan', 0);
    cy.location('search').should('not.contain', 'time=');
  });

  it('recipe list: "up to 30 min" writes ?time=30 and sends maxMinutes=30 only, with in-range rows', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/recipes' }).as('list');

    chooseTime('admin-recipes-filter-time', '30');

    cy.location('search').should('contain', 'time=30');
    cy.wait<unknown, ListBody>('@list').then(({ request, response }) => {
      expectBounds(paramsOf(request.url), { maxMinutes: '30' });
      expect(response?.statusCode).to.equal(200);
      expect(response?.body.items.length, 'recipes up to 30 min').to.be.greaterThan(0);
      response?.body.items.forEach((item) => {
        expect(item.minutes).to.be.within(1, 30);
      });
    });
    cy.dataCy('admin-recipes-row').should('have.length.greaterThan', 0);
  });

  it('recipe list: "more than 2 hours" sends minMinutes=121 only', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/recipes' }).as('list');

    chooseTime('admin-recipes-filter-time', 'over120');

    cy.location('search').should('contain', 'time=over120');
    cy.wait('@list').then(({ request }) => {
      expectBounds(paramsOf(request.url), { minMinutes: '121' });
    });
  });

  it('recipe list: the time is restored from the URL after a reload', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/recipes' }).as('list');
    chooseTime('admin-recipes-filter-time', '60');
    cy.wait('@list');

    cy.reload();

    cy.location('search').should('contain', 'time=60');
    cy.dataCy('admin-recipes-filter-time').should('have.value', '60');
    cy.wait('@list').then(({ request }) => {
      expectBounds(paramsOf(request.url), { maxMinutes: '60' });
    });
  });

  it('recipe list: the time combines with the text search and goes back to no bound with "any"', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/recipes' }).as('list');
    cy.dataCy('admin-recipes-filter-search').type('a');
    cy.location('search').should('contain', 'q=a');

    cy.wait('@list').then(({ request }) => {
      const params = paramsOf(request.url);
      expect(params.get('q')).to.equal('a');
      expect(params.get('maxMinutes')).to.equal('60');
    });

    chooseTime('admin-recipes-filter-time', 'any');

    cy.location('search').should('not.contain', 'time=');
    cy.wait('@list').then(({ request }) => {
      expectBounds(paramsOf(request.url), {});
    });
    cy.dataCy('admin-recipes-filter-search').clear();
    cy.location('search').should('not.contain', 'q=');
  });

  it('recipe list: changing the time returns to page 1', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/recipes' }).as('list');
    cy.dataCy('admin-recipes-next').click();
    cy.location('search').should('contain', 'page=2');

    chooseTime('admin-recipes-filter-time', '120');

    cy.location('search').should('contain', 'time=120').and('not.contain', 'page=');
  });

  it('recipe list: the search is the first, full-width row of the filter card (desktop and phone)', () => {
    chooseTime('admin-recipes-filter-time', 'any');
    cy.viewport(1280, 800);
    expectSearchRowFullWidth('admin-recipes-filters', 'admin-recipes-filter-search', 1280);

    cy.viewport(390, 844);
    expectSearchRowFullWidth('admin-recipes-filters', 'admin-recipes-filter-search', 390);
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(390);
    });
    cy.viewport(1280, 800);
  });

  // ---------------------------------------------------------------- review queue

  it('review queue: starts on any time with no bounds', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/review-queue' }).as('queue');
    cy.dataCy('admin-nav-review').click();

    cy.dataCy('admin-queue').should('be.visible');
    cy.dataCy('admin-queue-filter-time').should('have.value', 'any');
    cy.wait<unknown, ListBody>('@queue').then(({ request, response }) => {
      expectBounds(paramsOf(request.url), {});
      unfilteredQueueTotal = response?.body.totalCount ?? 0;
      expect(unfilteredQueueTotal, 'catalogue recipes in the queue').to.be.greaterThan(2);
    });
  });

  it('review queue: "up to 30 min" writes ?time=30, sends maxMinutes=30 and narrows the total', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/review-queue' }).as('queue');

    chooseTime('admin-queue-filter-time', '30');

    cy.location('search').should('contain', 'time=30');
    cy.wait<unknown, ListBody>('@queue').then(({ request, response }) => {
      expectBounds(paramsOf(request.url), { maxMinutes: '30' });
      expect(response?.body.totalCount, 'filtered total').to.be.lessThan(unfilteredQueueTotal);
      expect(response?.body.totalCount, 'filtered total').to.be.greaterThan(0);
    });
  });

  it('review queue: the time is restored from the URL after a reload', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/review-queue' }).as('queue');

    cy.reload();

    cy.dataCy('admin-queue-filter-time').should('have.value', '30');
    cy.wait('@queue').then(({ request }) => {
      expectBounds(paramsOf(request.url), { maxMinutes: '30' });
    });
  });

  it('review queue: the search is the first, full-width row of the filter card (desktop and phone)', () => {
    cy.dataCy('admin-queue-filters').should('be.visible');
    cy.viewport(1280, 800);
    expectSearchRowFullWidth('admin-queue-filters', 'admin-queue-filter-search', 1280);

    cy.viewport(390, 844);
    expectSearchRowFullWidth('admin-queue-filters', 'admin-queue-filter-search', 390);
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(390);
    });
    cy.viewport(1280, 800);
  });

  it('review queue: "approve all matching" previews and approves with the time bounds, and undo reverts the batch', () => {
    cy.intercept('POST', '/api/v1/admin/translations/preview').as('preview');
    cy.intercept('POST', '/api/v1/admin/translations/approve').as('approve');
    cy.intercept('POST', '/api/v1/admin/approval-batches/*/undo').as('undo');
    cy.dataCy('admin-queue-filter-time').should('have.value', '30');
    cy.dataCy('admin-queue-row').should('have.length.greaterThan', 0);

    cy.dataCy('admin-bulk-approve-filter').click();

    cy.wait('@preview').then(({ request, response }) => {
      expect(request.body.scope).to.equal('filter');
      expect(request.body.filter.maxMinutes, 'filter.maxMinutes').to.equal(30);
      expect(request.body.filter.minMinutes ?? null, 'filter.minMinutes').to.equal(null);
      expect(response?.statusCode).to.equal(200);
      const previewCount = (response?.body as { count: number }).count;
      expect(previewCount, 'drafts in range').to.be.greaterThan(0);
      cy.wrap(previewCount).as('previewCount');
    });
    cy.dataCy('admin-bulk-confirm').should('be.visible');
    cy.get<number>('@previewCount').then((count) => {
      cy.dataCy('admin-bulk-confirm-count').should('contain.text', String(count));
    });

    cy.dataCy('admin-bulk-confirm-submit').click();

    cy.wait('@approve').then(({ request, response }) => {
      expect(request.body.scope).to.equal('filter');
      expect(request.body.filter.maxMinutes, 'filter.maxMinutes').to.equal(30);
      expect(request.body.filter.minMinutes ?? null, 'filter.minMinutes').to.equal(null);
      expect(response?.statusCode).to.equal(200);
      cy.get<number>('@previewCount').then((count) => {
        expect(request.body.expectedCount, 'the confirmed count').to.equal(count);
        expect((response?.body as { count: number }).count, 'translations approved').to.equal(count);
      });
    });
    cy.dataCy('admin-bulk-result').should('be.visible');

    cy.dataCy('admin-bulk-undo').click();

    cy.wait('@undo').its('response.statusCode').should('eq', 200);
    cy.dataCy('admin-bulk-result').should('not.exist');
  });

  it('review queue: a bulk approval with the time set to "more than 2 hours" has nothing to approve', () => {
    cy.intercept('POST', '/api/v1/admin/translations/preview').as('preview');
    chooseTime('admin-queue-filter-time', 'over120');
    cy.location('search').should('contain', 'time=over120');

    cy.dataCy('admin-bulk-approve-filter').click();

    cy.wait('@preview').then(({ request, response }) => {
      expect(request.body.filter.minMinutes, 'filter.minMinutes').to.equal(121);
      expect(request.body.filter.maxMinutes ?? null, 'filter.maxMinutes').to.equal(null);
      expect((response?.body as { count: number }).count).to.equal(0);
    });
    cy.dataCy('admin-bulk-notice').should('contain.text', t('en', 'admin.bulk.nothingToApprove'));
    cy.dataCy('admin-bulk-confirm').should('not.be.visible');
  });

  it('review queue: back to any time clears ?time= and the bounds', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/admin/review-queue' }).as('queue');

    chooseTime('admin-queue-filter-time', 'any');

    cy.location('search').should('not.contain', 'time=');
    cy.wait('@queue').then(({ request }) => {
      expectBounds(paramsOf(request.url), {});
    });
  });
});
