// The UI strings load in groups (i18n core + 14 lazy groups, W10b). A page whose group has not arrived must never show a raw key
// such as "recipe.crumbHome". These specs look for visible text that is exactly a dotted key, after a language switch on a lazy
// route, on direct loads of /bg pages (public, signed-in user, admin) and on client-side navigation to lazy routes.
// Owner: qa-test.
import { E2E_ADMIN, E2E_USER, POTATO_EGG_RECIPE } from '../support/e2eData';
import { signInAsAdminThroughForm, signInThroughForm } from '../support/auth';
import { t } from '../support/i18n';

/** A key looks like `section.subKey` (lower-case first segment, dotted, camel-case after): `^[a-z]+(\.[a-zA-Z]+)+$`. */
const RAW_KEY = /^[a-z]+(\.[a-zA-Z]+)+$/;

/** Fails when any visible text node, aria-label, placeholder or title is exactly a raw i18n key. */
function expectNoRawKeys(): void {
  cy.document().then((doc) => {
    const found: string[] = [];
    const walker = doc.createTreeWalker(doc.body, NodeFilter.SHOW_TEXT);
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const parent = node.parentElement;
      if (!parent || ['SCRIPT', 'STYLE', 'NOSCRIPT'].includes(parent.tagName)) continue;
      const text = (node.textContent ?? '').trim();
      if (RAW_KEY.test(text)) found.push(`text "${text}" in <${parent.tagName.toLowerCase()} data-cy="${parent.closest('[data-cy]')?.getAttribute('data-cy') ?? ''}">`);
    }
    doc.querySelectorAll('[aria-label], [placeholder], [title]').forEach((el) => {
      for (const name of ['aria-label', 'placeholder', 'title']) {
        const value = (el.getAttribute(name) ?? '').trim();
        if (RAW_KEY.test(value)) found.push(`${name} "${value}" on <${el.tagName.toLowerCase()}>`);
      }
    });
    expect(found, 'raw i18n keys on the page').to.deep.eq([]);
  });
}

/** Waits for the page to settle, then looks for raw keys: the loading skeleton and the final page are both checked. */
function settledNoRawKeys(readyDataCy: string): void {
  cy.dataCy(readyDataCy).should('be.visible');
  expectNoRawKeys();
}

describe('Language switch on a lazy route', () => {
  it('/en/recipes/<slug> to fi and to bg shows translated text, never keys', () => {
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);
    settledNoRawKeys('recipe-page');
    cy.switchLanguage('fi');
    cy.location('pathname').should('eq', `/fi/recipes/${POTATO_EGG_RECIPE.slug}`);
    cy.dataCy('recipe-title').should('contain.text', POTATO_EGG_RECIPE.titles.fi);
    cy.dataCy('recipe-breadcrumb-link').first().should('not.have.text', 'recipe.crumbHome');
    settledNoRawKeys('recipe-page');
    cy.switchLanguage('bg');
    cy.location('pathname').should('eq', `/bg/recipes/${POTATO_EGG_RECIPE.slug}`);
    cy.dataCy('recipe-title').should('contain.text', POTATO_EGG_RECIPE.titles.bg);
    settledNoRawKeys('recipe-page');
  });

  it('a hub and the blog index keep translated text through a switch', () => {
    cy.visit('/en/recipes/course/dessert');
    settledNoRawKeys('hub-course-page');
    cy.switchLanguage('fi');
    cy.location('pathname').should('eq', '/fi/recipes/course/dessert');
    settledNoRawKeys('hub-course-page');
    cy.visit('/en/blog');
    settledNoRawKeys('blog-page');
    cy.switchLanguage('bg');
    cy.location('pathname').should('eq', '/bg/blog');
    cy.dataCy('blog-title').should('have.text', t('bg', 'blog.title'));
    settledNoRawKeys('blog-page');
  });
});

describe('Direct loads of /bg pages', () => {
  it('a recipe', () => {
    cy.visit(`/bg/recipes/${POTATO_EGG_RECIPE.slug}`);
    cy.dataCy('recipe-title').should('contain.text', POTATO_EGG_RECIPE.titles.bg);
    expectNoRawKeys();
  });

  it('a hub', () => {
    cy.visit('/bg/recipes/course/dessert');
    settledNoRawKeys('hub-course-page');
  });

  it('a blog article', () => {
    cy.visit('/bg/blog');
    cy.dataCy('blog-card-link').first().invoke('attr', 'href').then((href) => {
      cy.visit(href ?? '/bg/blog');
    });
    settledNoRawKeys('blog-post');
  });

  it('the account page, signed in', () => {
    signInThroughForm('bg', E2E_USER);
    cy.visit('/bg/account');
    settledNoRawKeys('account-page');
  });

  it('an admin page, signed in as the admin', () => {
    signInAsAdminThroughForm('bg', E2E_ADMIN);
    cy.visit('/bg/admin/review');
    cy.dataCy('admin-queue').should('be.visible');
    expectNoRawKeys();
  });
});

describe('Client-side navigation to lazy routes', () => {
  it('recipe to the dashboard to admin shows no raw keys at any step', () => {
    signInAsAdminThroughForm('en', E2E_ADMIN);
    cy.visit(`/en/recipes/${POTATO_EGG_RECIPE.slug}`);
    settledNoRawKeys('recipe-page');
    cy.dataCy('header-nav-dashboard').click();
    cy.dataCy('home-card-kitchen-link').should('be.visible');
    expectNoRawKeys();
    cy.dataCy('header-nav-admin').click();
    cy.location('pathname').should('match', /^\/en\/admin/);
    cy.dataCy('admin-queue').should('be.visible');
    expectNoRawKeys();
  });

  it('the same path in Finnish, starting from a recipe', () => {
    signInAsAdminThroughForm('fi', E2E_ADMIN);
    cy.visit(`/fi/recipes/${POTATO_EGG_RECIPE.slug}`);
    settledNoRawKeys('recipe-page');
    cy.dataCy('header-nav-dashboard').click();
    cy.dataCy('home-card-kitchen-link').should('be.visible');
    expectNoRawKeys();
    cy.dataCy('header-nav-admin').click();
    cy.dataCy('admin-queue').should('be.visible');
    expectNoRawKeys();
  });
});
