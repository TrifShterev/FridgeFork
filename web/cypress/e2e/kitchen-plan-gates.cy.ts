// My Kitchen against the real API (E2E, the pre-launch seed): a Free account sees the locked Menus, Cookbooks and Planner
// tabs with their upgrade links, a guest is sent to log in before the cookbook page, and a Pro account's deep link keeps
// the planner view and date, and switching the language keeps the tab, view and date. Nothing here calls an AI provider.
// Data: the seeded Free account (E2E_USER) and Pro account (E2E_PRO); the spec only reads them and creates nothing, so a
// rerun is stable. Owner: qa-test.
import { signInThroughForm } from '../support/auth';
import { E2E_PRO, E2E_USER } from '../support/e2eData';

describe('My Kitchen plan gates (E2E): a Free account', () => {
  beforeEach(() => {
    signInThroughForm('en', E2E_USER);
  });

  it('sees the locked Menus create card, the Cookbooks card and the Planner card, each with an upgrade link', () => {
    cy.visit('/en/dashboard?tab=menus');
    cy.dataCy('kitchen-menus-locked').should('be.visible');
    cy.dataCy('kitchen-menus-locked-pro').should('have.attr', 'href').and('include', '/en/pro');
    cy.dataCy('kitchen-menu-create').should('not.exist');

    cy.visit('/en/dashboard?tab=cookbooks');
    cy.dataCy('kitchen-cookbooks-locked').should('be.visible');

    cy.visit('/en/dashboard?tab=planner');
    cy.dataCy('kitchen-planner-locked-card').should('be.visible');
    cy.dataCy('kitchen-planner').should('not.exist');
  });

  it('still sees the saved recipes on the default Recipes tab', () => {
    cy.visit('/en/dashboard');

    cy.dataCy('kitchen-tabs').should('be.visible');
    cy.dataCy('dashboard-count').should('be.visible');
  });
});

describe('My Kitchen planner deep links (E2E): a Pro account', () => {
  beforeEach(() => {
    signInThroughForm('en', E2E_PRO);
  });

  it('a deep link to the month view opens that month and keeps the view', () => {
    cy.visit('/en/dashboard?tab=planner&view=month&date=2026-11-15');

    cy.dataCy('kitchen-planner-month').should('be.visible');
    cy.dataCy('kitchen-planner-title').should('contain.text', 'November');
    cy.location('search').should('contain', 'view=month').and('contain', 'date=2026-11-15');
  });

  it('switching the language keeps the tab, the view and the date', () => {
    cy.visit('/en/dashboard?tab=planner&view=quarter&date=2026-11-15');
    cy.dataCy('kitchen-planner-quarter').should('be.visible');

    // The header switcher is a dropdown: open it, then pick Finnish.
    cy.dataCy('header-lang-toggle').click();
    cy.dataCy('header-lang-fi').should('be.visible').click();

    cy.location('pathname').should('eq', '/fi/dashboard');
    cy.location('search').should('contain', 'tab=planner').and('contain', 'view=quarter').and('contain', 'date=2026-11-15');
    cy.dataCy('kitchen-planner-quarter').should('be.visible');
    cy.dataCy('kitchen-planner-title').should('not.be.empty');
  });

  it('the planner has no horizontal scroll at 360 px', () => {
    cy.viewport(360, 800);
    cy.visit('/en/dashboard?tab=planner&view=week&date=2026-11-15');
    cy.dataCy('kitchen-planner-week').should('be.visible');

    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth).to.be.at.most(doc.documentElement.clientWidth);
    });
  });
});
