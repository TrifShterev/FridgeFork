// SnapMyFridge (S3) in the browser: the locked card and the history for guests and free users; for Pro and Premium the
// photo flow (privacy notice, capture, review, confirm), the poor-photo tips, the daily quota (429), repeated photos, the
// 503 "did not count" path with its retry, the confirm conflicts (409), the history, and the 390 px review. The real app
// and API run with the fake vision client (zero AI calls). Accounts are registered and granted their plan through the
// API; the scan history and the fridge are reset before every test. Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { E2E_USER, PRODUCTS } from '../support/e2eData';
import { LANGS, t, type Lang } from '../support/i18n';
import {
  addToFridge,
  confirmScan,
  fridgeOf,
  memberWithPlan,
  PROBLEM_HEADERS,
  postScan,
  problemBody,
  quotaOf,
  QUOTA_PATH,
  resetMember,
  SCAN_PATH,
  superAdminToken,
  tokenOf,
  type Member,
} from '../support/snapE2e';
import { productIdOf } from '../support/userRecipesApi';
import { pngPhoto } from '../support/testImages';

/** The Pro photo allowance per rolling 24 hours (the locked card quotes it: GET /plans, limits.pro.snapPhotos). */
const FRIDGE_PATH = '/api/v1/me/fridge';
const CONFIRM_GLOB = '**/api/v1/me/fridge/scans/*/confirm';

let pro: Member;
let premium: Member;

/** Signs in through the form and opens the fridge page (the photo flow loads for a Pro or Premium account). */
function openFridge(member: Member, lang: Lang = 'en'): void {
  signInThroughForm(lang, member);
  cy.visit(`/${lang}/fridge/snap`);
  cy.dataCy('snap-card').should('be.visible');
}

/** The first-use privacy notice is accepted (it is shown once per account and browser; each test starts a new browser). */
function openScanner(member: Member, lang: Lang = 'en'): void {
  openFridge(member, lang);
  cy.dataCy('snap-privacy-accept').click();
  cy.dataCy('snap-drop-zone').should('be.visible');
}

/** Chooses a photo through the gallery input, as the user does (the input is visually hidden: force). */
function choosePhoto(photo: Uint8Array, fileName: string): void {
  cy.dataCy('snap-gallery-input').selectFile({ contents: Cypress.Buffer.from(photo), fileName, mimeType: 'image/png' }, { force: true });
}

/** Spends daily photos through the API (set-up): one distinct photo per seed. */
function spendPhotos(token: string, seeds: readonly number[]): void {
  seeds.forEach((seed) => {
    postScan(token, pngPhoto(320, 240, seed), crypto.randomUUID()).its('status').should('eq', 200);
  });
}

/** Fails the first scan call with the given response, then lets the calls through to the server. */
function interceptScans(first?: { statusCode: number; body: unknown }): { keys: string[] } {
  const seen = { keys: [] as string[] };
  let calls = 0;
  cy.intercept({ method: 'POST', pathname: SCAN_PATH }, (req) => {
    calls += 1;
    seen.keys.push(String(req.headers['idempotency-key'] ?? ''));
    if (first && calls === 1) {
      req.reply({ statusCode: first.statusCode, headers: PROBLEM_HEADERS, body: first.body });
    } else {
      req.continue();
    }
  }).as('scan');
  return seen;
}

/** The element's centre is hit by the element itself: nothing (the tab bar, for one) covers it. */
function expectNotCovered(dataCy: string): void {
  cy.dataCy(dataCy)
    .scrollIntoView()
    .then(($el) => {
      const el = $el[0] as HTMLElement;
      const rect = el.getBoundingClientRect();
      const hit = el.ownerDocument.elementFromPoint(rect.left + rect.width / 2, rect.top + rect.height / 2);
      const covered = hit === null || !(el === hit || el.contains(hit));
      expect(covered, `${dataCy} is covered by ${hit?.getAttribute('data-cy') ?? hit?.tagName ?? 'nothing'}`).to.be.false;
    });
}

describe('SnapMyFridge access: the locked card and the history page', () => {
  LANGS.forEach((lang) => {
    it(`/${lang}: a guest sees the locked card with Pro, Premium and Log in, and no scan request is made`, () => {
      cy.intercept({ method: 'POST', pathname: SCAN_PATH }).as('guestScan');
      cy.intercept({ method: 'GET', pathname: QUOTA_PATH }).as('guestQuota');

      cy.visit(`/${lang}/fridge/snap`);
      cy.dataCy('snap-locked').should('be.visible');
      cy.dataCy('snap-locked-title').should('contain.text', t(lang, 'snap.locked.title'));
      cy.dataCy('snap-locked-pro').should('contain.text', t(lang, 'upsell.getPro'));
      cy.dataCy('snap-locked-premium').should('contain.text', t(lang, 'upsell.goPremium'));
      cy.dataCy('snap-locked-login').should('contain.text', t(lang, 'nav.login'));
      cy.dataCy('snap-file-input').should('not.exist');
      cy.dataCy('snap-gallery-input').should('not.exist');
      cy.get('@guestScan.all').should('have.length', 0);
      cy.get('@guestQuota.all').should('have.length', 0);

      cy.dataCy('snap-locked-pro').click();
      cy.location('pathname').should('eq', `/${lang}/pro`);
    });
  });

  it('a guest opening /en/fridge/scans sees the locked history page', () => {
    cy.visit('/en/fridge/scans');
    cy.dataCy('snap-history-locked').should('be.visible');
    cy.dataCy('snap-history-list').should('not.exist');
  });

  it('a free User sees the card locked (no Log in button) and /fridge/scans shows the locked page', () => {
    cy.intercept({ method: 'POST', pathname: SCAN_PATH }).as('userScan');
    tokenOf(E2E_USER).then((token) => {
      cy.request({ url: '/api/v1/me', headers: { Authorization: `Bearer ${token}` } })
        .its('body.roleLevel')
        .should('eq', 'user');
    });

    signInThroughForm('en', E2E_USER);
    cy.visit('/en/fridge/snap');
    cy.dataCy('snap-locked').should('be.visible');
    cy.dataCy('snap-locked-pro').should('be.visible');
    cy.dataCy('snap-locked-login').should('not.exist');
    cy.dataCy('snap-file-input').should('not.exist');

    cy.visit('/en/fridge/scans');
    cy.dataCy('snap-history-locked').should('be.visible');
    cy.get('@userScan.all').should('have.length', 0);
  });
});

describe('SnapMyFridge scanning: Pro and Premium accounts', () => {
  before(() => {
    superAdminToken().then((token) => {
      memberWithPlan(token, 'pro', 'snap-pro').then((account) => {
        pro = account;
      });
      memberWithPlan(token, 'premium', 'snap-premium').then((account) => {
        premium = account;
      });
    });
  });

  beforeEach(() => {
    // Every test starts with no scans (no quota used, no duplicate photos) and an empty fridge.
    cy.then(() => {
      tokenOf(pro).then((token) => resetMember(token));
      tokenOf(premium).then((token) => resetMember(token));
    });
  });

  it('accepts the privacy notice once, uploads a photo, and confirms only the ticked items', () => {
    interceptScans();
    cy.intercept({ method: 'POST', url: CONFIRM_GLOB }).as('confirm');

    signInThroughForm('en', pro);
    cy.visit('/en/fridge/snap');
    cy.dataCy('snap-privacy').should('be.visible');
    cy.dataCy('snap-privacy-accept').click();
    cy.dataCy('snap-drop-zone').should('be.visible');
    // Accepted once: a reload goes straight to the drop zone.
    cy.reload();
    cy.dataCy('snap-drop-zone').should('be.visible');
    cy.dataCy('snap-privacy').should('not.exist');

    choosePhoto(pngPhoto(320, 240, 1), 'fridge-1.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-review').should('be.visible');
    cy.dataCy('snap-group-ready').find('[data-cy="snap-row"]').should('have.length', 2);
    // Server rule: Ready = High confidence + exact or synonym match + not packaging-only; other matches need a check;
    // no match is unmatched. The fake's cherry tomato and one of the two low or misspelled labels need a check.
    cy.dataCy('snap-group-check').find('[data-cy="snap-row"]').should('have.length', 2);
    cy.dataCy('snap-group-unmatched').find('[data-cy="snap-row"]').should('have.length', 1);
    // Ready rows are ticked, "Check this" rows are not.
    cy.dataCy('snap-selected-count').should('have.text', t('en', 'snap.review.selected', { count: 2 }));

    // The "Check this" row is ticked and then unticked again: it must not reach the fridge.
    cy.dataCy('snap-group-check').find('[data-cy="snap-row-tick"]').first().check({ force: true });
    cy.dataCy('snap-selected-count').should('have.text', t('en', 'snap.review.selected', { count: 3 }));
    cy.dataCy('snap-group-check').find('[data-cy="snap-row-tick"]').first().uncheck({ force: true });
    cy.dataCy('snap-selected-count').should('have.text', t('en', 'snap.review.selected', { count: 2 }));

    cy.dataCy('snap-confirm').should('contain.text', t('en', 'snap.review.confirm', { count: 2 })).click();
    cy.wait('@confirm').its('response.statusCode').should('eq', 200);

    // The toast and the summary count what was added; the fridge on the same page shows the same two products.
    cy.dataCy('snap-done-toast').should('contain.text', t('en', 'snap.done.toast', { added: 2, updated: 0 }));
    // The snap page no longer lists the fridge; the done card links to it.
    cy.dataCy('snap-done-text').should('contain.text', t('en', 'snap.done.summary', { added: 2, updated: 0, total: 2 }));
    // The snap page no longer lists the fridge: the done card links to it.
    cy.dataCy('snap-done-fridge').click();
    cy.dataCy('fridge-item-name').should('have.length', 2);
    cy.dataCy('fridge-item-name').should(($names) => {
      expect($names.toArray().map((el) => el.textContent?.trim())).to.have.members([PRODUCTS.milk.en, PRODUCTS.egg.en]);
    });
    tokenOf(pro).then((token) => {
      fridgeOf(token).should((items) => {
        expect(items.map((item) => item.name)).to.have.members([PRODUCTS.milk.en, PRODUCTS.egg.en]);
      });
    });
  });

  it('a poor photo (1 x 1) shows the photo tips again and no review', () => {
    interceptScans();
    openScanner(pro);
    choosePhoto(pngPhoto(1, 1, 2), 'tiny.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-tips').should('be.visible');
    cy.dataCy('snap-tips-poor').should('be.visible');
    cy.dataCy('snap-info').should('contain.text', t('en', 'snap.nothingFound'));
    cy.dataCy('snap-review').should('not.exist');
  });

  it('the 10th photo of the day is refused with 429: the quota message and the Go Premium link', () => {
    interceptScans();
    openScanner(pro);
    cy.dataCy('snap-quota').should('have.attr', 'data-state', 'left');

    // Nine photos (the Pro limit) are used up from another device after this page loaded, so the fourth one is the server's to refuse.
    tokenOf(pro).then((token) => spendPhotos(token, [31, 32, 33, 34, 35, 36, 37, 38, 39]));
    choosePhoto(pngPhoto(320, 240, 40), 'fridge-10.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 429);

    cy.dataCy('snap-error').should('have.attr', 'data-kind', 'quota');
    cy.dataCy('snap-error-message').should('contain.text', '9');
    cy.dataCy('snap-upgrade').first().should('have.attr', 'href', `/en/pro?plan=premium`);
    cy.dataCy('snap-quota-upgrade').should('have.attr', 'href', '/en/pro?plan=premium');
    cy.dataCy('snap-quota-timer').should('be.visible');
    cy.dataCy('snap-review').should('not.exist');
  });

  it('a Premium user sees "Unlimited" and is not limited: a fifth photo of the day goes through', () => {
    interceptScans();
    tokenOf(premium).then((token) => spendPhotos(token, [41, 42, 43, 44]));
    openScanner(premium);
    cy.dataCy('snap-quota').should('have.attr', 'data-state', 'unlimited').and('contain.text', t('en', 'snap.quota.unlimited'));
    choosePhoto(pngPhoto(320, 240, 45), 'fridge-45.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-review').should('be.visible');
    cy.dataCy('snap-error').should('not.exist');
    tokenOf(premium).then((token) => {
      quotaOf(token).should((quota) => {
        expect(quota.dailyLimit).to.be.null;
        expect(quota.usedToday).to.equal(5);
      });
    });
  });

  it('the same photo again shows the "repeated" notice and uses no quota; the retry reuses the Idempotency-Key', () => {
    const photo = pngPhoto(320, 240, 51);
    // Call 1: the first scan. Call 2: a 503 (the connection failed). Call 3: the manual retry reaches the server.
    let calls = 0;
    const keys: string[] = [];
    cy.intercept({ method: 'POST', pathname: SCAN_PATH }, (req) => {
      calls += 1;
      keys.push(String(req.headers['idempotency-key'] ?? ''));
      if (calls === 2) {
        req.reply({
          statusCode: 503,
          headers: PROBLEM_HEADERS,
          body: problemBody(503, 'scan-unavailable', t('en', 'snap.errors.unavailable')),
        });
      } else {
        req.continue();
      }
    }).as('scan');

    openScanner(pro);
    choosePhoto(photo, 'fridge-51.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-cancel').click();
    cy.dataCy('snap-drop-zone').should('be.visible');

    let before = -1;
    tokenOf(pro).then((token) => {
      quotaOf(token).then((quota) => {
        before = quota.usedToday;
      });
    });

    // The same photo again.
    choosePhoto(photo, 'fridge-51.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 503);
    cy.dataCy('snap-error').should('be.visible');
    cy.dataCy('snap-retry').click();
    cy.wait('@scan').its('response.statusCode').should('eq', 200);

    cy.dataCy('snap-repeated').should('contain.text', t('en', 'snap.repeated'));
    cy.dataCy('snap-review').should('be.visible');
    cy.then(() => {
      expect(keys[2], 'the retry sends the key of the failed attempt').to.equal(keys[1]);
      expect(keys[1], 'a different photo has its own key').to.not.equal(keys[0]);
    });
    tokenOf(pro).then((token) => {
      quotaOf(token).its('usedToday').should('eq', before);
    });
  });

  it('a 503 shows "did not count", the quota is unchanged, and the retry sends the same Idempotency-Key', () => {
    const seen = interceptScans({
      statusCode: 503,
      body: problemBody(503, 'scan-unavailable', t('en', 'snap.errors.unavailable')),
    });
    openScanner(pro);
    choosePhoto(pngPhoto(320, 240, 61), 'fridge-61.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 503);
    cy.dataCy('snap-error').should('have.attr', 'data-kind', 'unavailable');
    cy.dataCy('snap-error-message').should('contain.text', t('en', 'snap.errors.unavailable'));
    cy.dataCy('snap-error-message').should('contain.text', 'did not count');
    tokenOf(pro).then((token) => {
      quotaOf(token).its('usedToday').should('eq', 0);
    });

    cy.dataCy('snap-retry').click();
    cy.wait('@scan').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-review').should('be.visible');
    cy.then(() => {
      expect(seen.keys).to.have.length(2);
      expect(seen.keys[1], 'retry key').to.equal(seen.keys[0]);
    });
    tokenOf(pro).then((token) => {
      quotaOf(token).its('usedToday').should('eq', 1);
    });
  });

  it('unmatched rows take a product; a missed product is added; a row already in the fridge stays unticked', () => {
    interceptScans();
    cy.intercept({ method: 'POST', url: CONFIRM_GLOB }).as('confirm');
    tokenOf(pro).then((token) => addToFridge(token, ['milk']));

    openScanner(pro);
    choosePhoto(pngPhoto(320, 240, 62), 'fridge-62.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 200);

    // Milk is already in the fridge: listed as such and not ticked.
    cy.dataCy('snap-row-in-fridge').should('have.length', 1);
    cy.dataCy('snap-row')
      .filter(':has([data-cy="snap-row-in-fridge"])')
      .find('[data-cy="snap-row-tick"]')
      .should('not.be.checked');

    // An unmatched row: pick a product, which ticks it; then the tick is toggled off and on by hand.
    cy.dataCy('snap-group-unmatched')
      .find('[data-cy="snap-row"]')
      .first()
      .within(() => {
        cy.dataCy('snap-row-product-picker-input').type(PRODUCTS.rice.en);
        cy.dataCy('snap-row-product-picker-option').contains(PRODUCTS.rice.en).click();
        cy.dataCy('snap-row-tick').should('be.checked');
        cy.dataCy('snap-row-tick').uncheck({ force: true });
        cy.dataCy('snap-row-tick').should('not.be.checked');
        cy.dataCy('snap-row-tick').check({ force: true });
        cy.dataCy('snap-row-tick').should('be.checked');
      });

    // A product the AI missed.
    cy.dataCy('snap-add-missed-picker-input').type(PRODUCTS.salmon.en);
    cy.dataCy('snap-add-missed-picker-option').contains(PRODUCTS.salmon.en).click();
    cy.dataCy('snap-row-added-tag').should('have.length', 1);

    // Egg (ready), Rice (picked) and Salmon (added) are ticked; Milk (in the fridge) and the rest are not.
    cy.dataCy('snap-selected-count').should('have.text', t('en', 'snap.review.selected', { count: 3 }));
    cy.dataCy('snap-confirm').click();
    cy.wait('@confirm').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-done-toast').should('contain.text', t('en', 'snap.done.toast', { added: 3, updated: 0 }));
    // The snap page no longer lists the fridge: the done card links to it.
    cy.dataCy('snap-done-fridge').click();
    cy.dataCy('fridge-item-name').should('have.length', 4);
    tokenOf(pro).then((token) => {
      fridgeOf(token).should((items) => {
        expect(items.map((item) => item.name)).to.have.members([
          PRODUCTS.milk.en,
          PRODUCTS.egg.en,
          PRODUCTS.rice.en,
          PRODUCTS.salmon.en,
        ]);
      });
    });
  });

  it('confirming a photo another device already added answers 409: the message shows and the fridge is refreshed', () => {
    interceptScans();
    cy.intercept({ method: 'POST', url: CONFIRM_GLOB }).as('confirm');

    openScanner(pro);
    choosePhoto(pngPhoto(320, 240, 71), 'fridge-71.png');
    cy.wait('@scan').then((interception) => {
      const body = interception.response?.body as { id: string; detections: { id: string; label: string }[] };
      const milkDetection = body.detections.find((detection) => detection.label === 'milk')?.id ?? '';
      expect(milkDetection, 'the milk detection').to.not.equal('');
      // The other device confirms the same photo first, with Milk only.
      productIdOf('milk').then((milkId) =>
        tokenOf(pro).then((token) =>
          confirmScan(token, body.id, [{ detectionId: milkDetection, productId: milkId }]).its('status').should('eq', 200),
        ),
      );
    });
    cy.dataCy('snap-review').should('be.visible');

    // This device still shows the review (Milk and Egg ticked): Confirm is refused with 409 and the fridge is re-read.
    cy.dataCy('snap-confirm').click();
    cy.wait('@confirm').its('response.statusCode').should('eq', 409);
    cy.dataCy('snap-done-toast').should('contain.text', t('en', 'snap.alreadyConfirmed'));
    // The snap page no longer lists the fridge: the done card links to it.
    cy.dataCy('snap-done-fridge').click();
    cy.dataCy('fridge-item-name').should('have.length', 1).and('contain.text', PRODUCTS.milk.en);
  });

  it('a 409 fridge-full keeps the review open and shows the message', () => {
    // The e2e catalogue has 40 products, below the 100-item limit, so the full fridge is stubbed here (the API answer).
    cy.intercept({ method: 'POST', url: CONFIRM_GLOB }, {
      statusCode: 409,
      headers: PROBLEM_HEADERS,
      body: problemBody(409, 'fridge-full', t('en', 'snap.errors.fridgeFull')),
    }).as('confirm');
    interceptScans();

    openScanner(pro);
    choosePhoto(pngPhoto(320, 240, 81), 'fridge-81.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-confirm').click();
    cy.wait('@confirm').its('response.statusCode').should('eq', 409);

    cy.dataCy('snap-review').should('be.visible');
    cy.dataCy('snap-confirm-error').should('have.attr', 'data-kind', 'fridgeFull').and('contain.text', t('en', 'snap.errors.fridgeFull'));
    cy.dataCy('snap-confirm').should('not.be.disabled');
    cy.dataCy('snap-done').should('not.exist');
  });

  it('history: a scan is listed, its detections open, and a delete removes it without touching the fridge', () => {
    tokenOf(pro).then((token) => {
      addToFridge(token, ['egg']);
      postScan(token, pngPhoto(320, 240, 91), crypto.randomUUID()).its('status').should('eq', 200);
    });

    signInThroughForm('en', pro);
    cy.visit('/en/fridge/scans');
    cy.dataCy('snap-history-title').should('be.visible');
    cy.dataCy('snap-history-row').should('have.length', 1);

    cy.dataCy('snap-history-open').click();
    cy.dataCy('snap-history-detection').should('have.length.greaterThan', 0);

    cy.dataCy('snap-history-delete').click();
    cy.dataCy('snap-history-delete-prompt').should('be.visible');
    cy.dataCy('snap-history-delete-confirm').click();
    cy.dataCy('snap-history-deleted').should('be.visible');
    cy.dataCy('snap-history-row').should('not.exist');
    cy.dataCy('snap-history-empty').should('be.visible');

    tokenOf(pro).then((token) => {
      fridgeOf(token).should((items) => {
        expect(items.map((item) => item.name)).to.deep.equal([PRODUCTS.egg.en]);
      });
    });
  });

  it('on a 390 px phone the review and its confirm button sit above the tab bar, and the page passes axe', () => {
    cy.viewport(390, 844);
    interceptScans();

    openScanner(pro);
    choosePhoto(pngPhoto(320, 240, 101), 'fridge-101.png');
    cy.wait('@scan').its('response.statusCode').should('eq', 200);
    cy.dataCy('snap-review').should('be.visible');
    cy.dataCy('tabbar').should('be.visible');

    expectNotCovered('snap-review-bar');
    expectNotCovered('snap-confirm');
    cy.injectAxe();
    cy.checkA11y(undefined, { includedImpacts: ['serious', 'critical'] });
  });
});

describe('SnapMyFridge scan API guards (the UI never reaches these)', () => {
  // A real multipart photo (the endpoint reads the upload before the plan check, so an empty JSON body would be 415).
  it('a guest gets 401 on the scan endpoint; a free User gets 403', () => {
    postScan('', pngPhoto(320, 240, 111), crypto.randomUUID()).its('status').should('eq', 401);
    tokenOf(E2E_USER).then((token) => {
      postScan(token, pngPhoto(320, 240, 112), crypto.randomUUID()).its('status').should('eq', 403);
    });
  });

  it('the quota endpoint is not reachable by a guest', () => {
    cy.request({ url: FRIDGE_PATH + '/scans/quota', failOnStatusCode: false }).its('status').should('eq', 401);
  });
});

describe('SnapMyFridge: the photo-flow chunk fails to load (a stale deploy)', () => {
  let chunkPro: Member;

  before(() => {
    superAdminToken().then((token) => {
      memberWithPlan(token, 'pro', 'snap-chunk').then((account) => {
        chunkPro = account;
      });
    });
  });

  it('the first failure reloads the page once; the second shows the load-error card with a retry button', () => {
    // The lazy SnapFlow chunk of the production build (assets/SnapFlow-<hash>.js) answers with a network error on
    // every request, so the import rejects. The first rejection reloads the page (main.tsx), the second is shown.
    cy.intercept({ method: 'GET', pathname: '/assets/SnapFlow-*.js' }, { forceNetworkError: true }).as('snapFlowChunk');

    signInThroughForm('en', chunkPro);
    cy.visit('/en/fridge/snap');
    cy.wait('@snapFlowChunk');

    cy.dataCy('snap-fridge-load-error').should('be.visible').and('have.attr', 'role', 'alert');
    cy.dataCy('snap-fridge-load-error').should('contain.text', t('en', 'snap.loadError.title'));
    cy.dataCy('snap-fridge-load-retry').should('be.visible').and('have.text', t('en', 'snap.loadError.retry'));
    cy.dataCy('snap-card').should('not.exist');
  });
});

export {};
