/// <reference types="cypress" />
// Visual baselines of the Kitchen redesign components: RecipeTicket (spin, browse, preview), MenuTicket, the spin show's final
// state (TicketRail with three tickets), SidebarNav (full and rail), the BottomTabBar and the consent banner. Desktop and
// 390 px phone. Deterministic: reduced motion on (the show ends at once), animations frozen, fonts loaded, no photos (the
// placeholder shows), the consent store reset. Baselines live in __image_snapshots__. Create or refresh them only on purpose:
//   & web/cypress/scripts/component.ps1 -Spec 'RedesignVisual*' -UpdateImages
import { createElement } from 'react';
import { ConsentBanner } from '../../src/features/consent/ConsentBanner';
import { resetConsent } from '../../src/features/consent/consentStore';
import { TicketRail } from '../../src/features/spin/TicketRail';
import { BottomTabBar } from '../../src/ui/BottomTabBar/BottomTabBar';
import { MenuTicket, type MenuTicketCourse } from '../../src/ui/MenuTicket/MenuTicket';
import { GUEST_NAV_SESSION, type NavSession } from '../../src/ui/nav/navSession';
import { RecipeTicket } from '../../src/ui/RecipeTicket/RecipeTicket';
import { SidebarNav } from '../../src/ui/SidebarNav/SidebarNav';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import { mountApp } from '../support/mountApp';
import { setReducedMotion } from '../support/reducedMotion';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const ALL_ACCESS = { search: true, planner: true, cookbooks: true, shoppingList: true, myRecipes: true };

const MEMBER: NavSession = {
  signedIn: true,
  pending: false,
  displayName: 'Ann Cook',
  avatar: null,
  planBadge: null,
  isAdmin: false,
  canManageCompany: false,
  showPlans: true,
  canSnapFridge: true,
  access: ALL_ACCESS,
};

const COURSES: MenuTicketCourse[] = [
  { course: 'starter', title: 'Tomato soup', href: '/en/recipes/tomato-soup', minutes: 20, seed: 'tomato-soup' },
  { course: 'main', title: 'Pasta with basil', href: '/en/recipes/pasta', minutes: 35, seed: 'pasta', borrowed: true },
  { course: 'dessert', title: 'Tiramisu', href: '/en/recipes/tiramisu', minutes: 40, seed: 'tiramisu' },
];

function spinTicket(index: number, title: string, course: 'main' | 'dessert' | 'starter', missing: string[]) {
  return createElement(RecipeTicket, {
    key: index,
    variant: 'spin',
    title,
    href: `/en/recipes/${title.toLowerCase().replace(/\s+/g, '-')}`,
    course,
    difficulty: 'easy',
    totalMinutes: 25 + index * 5,
    index,
    seed: title,
    diets: ['vegan'],
    usedCount: 3,
    missing,
    rating: { average: 4.5, count: 12 },
    commentCount: 3,
    onToggleSave: () => undefined,
  });
}

function stage(width: number, ...children: ReturnType<typeof createElement>[]) {
  return createElement(
    'div',
    { 'data-cy': 'rv-stage', style: { width, padding: 16, paddingBottom: 48, boxSizing: 'border-box', background: 'var(--ff-color-surface-page)' } },
    ...children,
  );
}

function ready() {
  cy.document().its('fonts.status').should('eq', 'loaded');
  // The placeholder photos are lazy images: load every one, wait until it is complete and decoded.
  // A capture taken before that shows the flat placeholder colour instead of the picture (a different baseline every run).
  cy.document().should((doc) => {
    doc.querySelectorAll('img').forEach((img) => {
      if (img.loading === 'lazy') img.loading = 'eager';
      expect(img.complete && img.naturalWidth > 0, `image ${img.currentSrc} loaded`).to.eq(true);
    });
  });
  cy.document().then((doc) => Cypress.Promise.all(Array.from(doc.querySelectorAll('img')).map((img) => img.decode().catch(() => undefined))));
  freezeAnimations();
}

describe('Redesign visual baselines: tickets', () => {
  beforeEach(() => {
    setReducedMotion(true);
  });

  it('RecipeTicket: spin (with missing), spin (nothing missing), browse and preview on a desktop', () => {
    cy.viewport(800, 900);
    mountApp(
      'en',
      stage(
        720,
        createElement(
          'ul',
          { style: { listStyle: 'none', margin: 0, padding: 0, display: 'grid', gridTemplateColumns: 'repeat(2, 1fr)', gap: 16 } },
          spinTicket(1, 'Berry pancakes', 'dessert', ['Flour', 'Milk', 'Berries']),
          spinTicket(2, 'Garden soup', 'main', []),
          createElement(RecipeTicket, {
            variant: 'browse',
            title: 'Lemon cake',
            href: '/en/recipes/lemon-cake',
            course: 'dessert',
            totalMinutes: 50,
            seed: 'lemon-cake',
            rating: null,
          }),
          createElement(RecipeTicket, { variant: 'preview', title: 'My draft stew', course: 'main', totalMinutes: 40, seed: 'draft' }),
        ),
      ),
    );
    ready();
    dc('rv-stage').matchImage(MATCH);
  });

  it('RecipeTicket: spin on a 390 px phone', () => {
    cy.viewport(390, 700);
    mountApp(
      'en',
      stage(
        358,
        createElement('ul', { style: { listStyle: 'none', margin: 0, padding: 0, display: 'grid', gap: 16 } }, spinTicket(1, 'Berry pancakes', 'dessert', ['Flour', 'Milk', 'Berries'])),
      ),
    );
    ready();
    dc('rv-stage').matchImage(MATCH);
  });

  it('MenuTicket with its three courses', () => {
    cy.viewport(900, 700);
    mountApp(
      'en',
      stage(
        360,
        createElement('ul', { style: { listStyle: 'none', margin: 0, padding: 0 } }, createElement(MenuTicket, { index: 2, title: 'Italian menu', courses: COURSES, totalMinutes: 95, missing: ['Basil', 'Mascarpone'], cookHref: '/en/recipes/pasta' })),
      ),
    );
    // The three course photos render a moment after the mount: ready() waits only for the images it finds, so wait for all three first
    // (otherwise the capture can show the flat placeholder colour for the ones that had not mounted yet).
    dc('menu-ticket-photos').find('img').should('have.length', 3);
    ready();
    dc('rv-stage').matchImage(MATCH);
  });

  it('the spin show final state: the rail with three tickets', () => {
    cy.viewport(1100, 700);
    mountApp(
      'en',
      stage(
        1060,
        createElement(TicketRail, {
          phase: 'done',
          count: 3,
          headingId: 'rv-rail-title',
          title: 'Your tickets',
          doneTitle: 'Order up! Your 3 recipes',
          printingTitle: 'Printing your tickets…',
          headingDataCy: 'rv-rail-heading',
          gridDataCy: 'rv-rail-grid',
          'data-cy': 'rv-rail',
          children: [
            spinTicket(1, 'Berry pancakes', 'dessert', ['Flour', 'Milk']),
            spinTicket(2, 'Garden soup', 'main', []),
            spinTicket(3, 'Herb omelette', 'starter', ['Chives']),
          ],
        }),
      ),
    );
    dc('rv-rail-grid').children('li').should('have.length', 3);
    ready();
    dc('rv-stage').matchImage(MATCH);
  });
});

describe('Redesign visual baselines: navigation', () => {
  beforeEach(() => {
    setReducedMotion(true);
  });

  it('SidebarNav: full for a member (1280) and the rail (900)', () => {
    cy.viewport(1280, 1200);
    mountApp('en', createElement('div', { style: { height: 1180 } }, createElement(SidebarNav, { session: MEMBER })), { path: '/en/fridge' });
    dc('sidebar').should('be.visible');
    ready();
    dc('sidebar').matchImage(MATCH);

    cy.viewport(900, 1200);
    ready();
    dc('sidebar').matchImage(MATCH);
  });

  it('SidebarNav: a guest sees the locks', () => {
    cy.viewport(1280, 1200);
    mountApp('en', createElement('div', { style: { height: 1180 } }, createElement(SidebarNav, { session: GUEST_NAV_SESSION })), { path: '/en/fridge' });
    dc('sidebar').should('be.visible');
    ready();
    dc('sidebar').matchImage(MATCH);
  });

  it('BottomTabBar on a 390 px phone', () => {
    cy.viewport(390, 700);
    mountApp('en', createElement(BottomTabBar, { session: MEMBER, onLogout: () => undefined }), { path: '/en/fridge' });
    dc('tabbar').should('be.visible');
    ready();
    dc('tabbar').matchImage(MATCH);
  });
});

describe('Redesign visual baselines: consent banner', () => {
  beforeEach(() => {
    cy.then(() => {
      resetConsent();
    });
    setReducedMotion(true);
  });

  it('on a desktop', () => {
    cy.viewport(1100, 500);
    mountApp('en', createElement(ConsentBanner, { aboveTabBar: false }));
    dc('consent-banner').should('be.visible');
    ready();
    dc('consent-banner').matchImage(MATCH);
  });

  it('on a 390 px phone', () => {
    cy.viewport(390, 700);
    mountApp('en', createElement(ConsentBanner, { aboveTabBar: true }));
    dc('consent-banner').should('be.visible');
    ready();
    dc('consent-banner').matchImage(MATCH);
  });
});
