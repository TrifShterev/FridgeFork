// B2: the screenshots of the photo-tips article ("How to take a fridge photo the AI reads correctly", en fridge-photo-tips,
// bg kak-da-snimash-hladilnika-za-ai, fi hyva-jaakaappikuva-tekoalylle), taken from the real UI at 1280 px wide in each language.
// Not a regression test: it produces images. Run it on demand; the files land in
//   .local/redesign/b2-screenshots/{bg,en,fi}/ (copied by the after:screenshot hook in cypress.config.ts)
// and the frontend places them in the articles. The scan result is deterministic: the E2E API runs with the fake vision client,
// the "photo" is a generated 320 x 240 PNG (no people, no real photo), and the products are the seeded catalogue items.
// Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { LANGS, type Lang } from '../support/i18n';
import { memberWithPlan, resetMember, superAdminToken, tokenOf, type Member } from '../support/snapE2e';
import { pngPhoto } from '../support/testImages';

let pro: Member;

const shot = (lang: Lang, name: string): void => {
  // The screenshots show the feature, not the chrome around it: the "confirm your e-mail" banner (it carries the throw-away
  // test address) and the sticky confirm bar are hidden, and so are the scrollbars.
  cy.document().then((doc) => {
    if (!doc.getElementById('qa-b2-hide')) {
      const style = doc.createElement('style');
      style.id = 'qa-b2-hide';
      style.textContent =
        '[data-cy="email-banner"], [data-cy="snap-review-bar"] { display: none !important; } html { scrollbar-width: none !important; } ::-webkit-scrollbar { display: none !important; }';
      doc.head.appendChild(style);
    }
    const root = doc.documentElement;
    cy.task('log', `b2 ${lang} ${name}: scrollWidth ${String(root.scrollWidth)} clientWidth ${String(root.clientWidth)}`);
  });
  cy.screenshot(`b2/${lang}/${name}`, { capture: 'viewport', overwrite: true });
  cy.document().then((doc) => {
    doc.getElementById('qa-b2-hide')?.remove();
  });
};

describe('B2 screenshots for the photo-tips article', () => {
  before(() => {
    superAdminToken().then((token) => {
      memberWithPlan(token, 'pro', 'b2-shots').then((account) => {
        pro = account;
      });
    });
  });

  beforeEach(() => {
    cy.viewport(1280, 1100);
    cy.then(() => {
      tokenOf(pro).then((token) => resetMember(token));
    });
  });

  LANGS.forEach((lang) => {
    describe(lang, () => {
      it('1: the drop zone with the photo tips open; 2: a "Check these" row; 3: a "Ready to add" row; 4: the scan history', () => {
        signInThroughForm(lang, pro);
        cy.visit(`/${lang}/fridge/snap`);
        cy.dataCy('snap-card').should('be.visible');
        cy.get('body').then(($body) => {
          if ($body.find('[data-cy="snap-privacy-accept"]').length > 0) cy.dataCy('snap-privacy-accept').click();
        });
        cy.dataCy('snap-drop-zone').should('be.visible');
        cy.dataCy('snap-tips').should('be.visible');
        cy.dataCy('snap-tips').scrollIntoView();
        shot(lang, '1-drop-zone-with-tips');

        cy.intercept({ method: 'POST', pathname: '/api/v1/me/fridge/scans' }).as('scan');
        cy.dataCy('snap-gallery-input').selectFile(
          { contents: Cypress.Buffer.from(pngPhoto(320, 240, 1)), fileName: 'staged-food.png', mimeType: 'image/png' },
          { force: true },
        );
        cy.wait('@scan').its('response.statusCode').should('eq', 200);
        cy.dataCy('snap-review').should('be.visible');

        // 2: the "Check these" group with its first row (why to check, alternatives).
        cy.dataCy('snap-group-check').find('[data-cy="snap-row"]').first().should('be.visible');
        cy.dataCy('snap-group-check').find('[data-cy="snap-row-why"]').first().should('be.visible');
        // Below the sticky header, above the sticky confirm bar.
        cy.dataCy('snap-group-check').find('[data-cy="snap-row"]').first().scrollIntoView({ offset: { top: -140, left: 0 } });
        shot(lang, '2-check-these-row');

        // 3: the "Ready to add" group with the count suggestion and the best-before field.
        cy.dataCy('snap-group-ready').find('[data-cy="snap-row"]').first().should('exist');
        // The row with the count suggestion ("N pieces?") and the best-before field.
        cy.dataCy('snap-group-ready').find('[data-cy="snap-row-count"]').first().should('exist');
        cy.dataCy('snap-group-ready').find('[data-cy="snap-row-expiry"]').first().should('exist');
        cy.dataCy('snap-group-ready').find('[data-cy="snap-row-count"]').first().closest('[data-cy="snap-row"]').scrollIntoView({ offset: { top: -140, left: 0 } });
        shot(lang, '3-ready-to-add-row');

        // 4 (optional): the history with the scan just made.
        cy.dataCy('snap-confirm').click();
        cy.dataCy('snap-done-text').should('be.visible');
        cy.visit(`/${lang}/fridge/scans`);
        cy.dataCy('snap-history-row').should('have.length.at.least', 1);
        cy.dataCy('snap-history-open').first().click();
        cy.dataCy('snap-history-detection').should('have.length.at.least', 1);
        shot(lang, '4-scan-history');
      });
    });
  });
});
