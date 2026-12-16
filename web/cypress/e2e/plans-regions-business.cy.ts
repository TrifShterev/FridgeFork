// Price regions and the Business plan against the real API (plans + pricing update, plan 3.3 and 3.4):
// a guest follows the language (Bulgarian -> the Bulgarian price list), a signed-in account always follows its own price region
// (set at sign-up, whatever the page language), and the company admin of a Business organization sees the Business card.
// Seeds: bguser@ (a Bulgarian account), businessadmin@ (company admin of the seeded Business organization), kitchen1@ (a member).
import { apiLogin, signInThroughForm } from '../support/auth';
import { E2E_BG_USER as BG_USER, E2E_BUSINESS_ADMIN as BUSINESS_ADMIN, E2E_KITCHEN1 as KITCHEN1 } from '../support/e2eData';

describe('Plans: the price region', () => {
  it('a guest on /bg sees the Bulgarian prices (Pro 2.99 a month)', () => {
    cy.visit('/bg/pro');
    cy.dataCy('pro-prices').should('be.visible');
    cy.dataCy('pro-price-monthly').invoke('text').should('match', /2[.,]99/);
  });

  it('a guest on /en sees the Europe prices (Pro 4.99 a month)', () => {
    cy.visit('/en/pro');
    cy.dataCy('pro-prices').should('be.visible');
    cy.dataCy('pro-price-monthly').invoke('text').should('match', /4[.,]99/);
  });

  it('the Bulgarian account keeps the Bulgarian prices when it browses in English', () => {
    signInThroughForm('en', BG_USER);
    cy.visit('/en/pro');
    cy.dataCy('pro-prices').should('be.visible');
    cy.dataCy('pro-price-monthly').invoke('text').should('match', /2[.,]99/);
  });

  it('the public /plans answers the region of the request', () => {
    cy.request('/api/v1/plans?lang=bg').its('body.region').should('eq', 'bulgaria');
    cy.request('/api/v1/plans?lang=en').its('body.region').should('eq', 'europe');
    cy.request('/api/v1/plans?country=BG&lang=en').its('body.region').should('eq', 'bulgaria');
    cy.request({ url: '/api/v1/plans?country=BGR', failOnStatusCode: false }).its('status').should('eq', 400);
  });
});

describe('Business: the company page', () => {
  it('the company admin of the Business organization sees the Business card with the paid kitchens', () => {
    signInThroughForm('en', BUSINESS_ADMIN);
    cy.visit('/en/company');
    cy.dataCy('company-business').should('be.visible');
    cy.dataCy('company-business-kitchens').should('contain.text', '3');
  });

  it('a kitchen member of the Business organization has no saved-recipe cap and a 366-day planner', () => {
    apiLogin(KITCHEN1).then((token) => {
      cy.request({ url: '/api/v1/me', headers: { Authorization: `Bearer ${token}` } })
        .its('body.capabilities')
        .should((caps) => {
          expect(caps.savedRecipeLimit).to.equal(null);
          expect(caps.recipeSpinLimit).to.equal(null);
          expect(caps.plannerDaysAhead).to.equal(366);
          expect(caps.hasBusinessPlan).to.equal(true);
        });
    });
  });
});
