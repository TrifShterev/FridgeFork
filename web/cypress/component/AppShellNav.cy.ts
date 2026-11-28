// The app shell navigation: SidebarNav (full, rail and hidden; guest locks), TopBar with its AvatarMenu keyboard, and the
// BottomTabBar More sheet (focus trap, Escape, return focus). Replaces the old Header/BottomTabBar spec. Owner: qa-test.
import { createElement } from 'react';
import { BottomTabBar } from '../../src/ui/BottomTabBar/BottomTabBar';
import { GUEST_NAV_SESSION, type NavSession } from '../../src/ui/nav/navSession';
import { SidebarNav } from '../../src/ui/SidebarNav/SidebarNav';
import { TopBar } from '../../src/ui/TopBar/TopBar';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const ALL_ACCESS = { search: true, planner: true, cookbooks: true, shoppingList: true, myRecipes: true };

function member(overrides: Partial<NavSession> = {}): NavSession {
  return {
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
    ...overrides,
  };
}

describe('SidebarNav', () => {
  it('full at 1280px: labels visible, the groups, and the footer links', () => {
    cy.viewport(1280, 900);
    mountApp('en', createElement(SidebarNav, { session: member() }), { path: '/en/fridge' });

    dc('sidebar').should('be.visible').invoke('outerWidth').should('be.greaterThan', 200);
    dc('header-nav').should('have.attr', 'aria-label', t('en', 'nav.main'));
    ['dashboard', 'fridge', 'recipes', 'search', 'planner', 'cookbooks', 'shopping-list', 'my-recipes', 'diets'].forEach((key) => {
      dc(`header-nav-${key}`).should('be.visible');
    });
    dc('header-nav-fridge').should('contain.text', t('en', 'nav.fridge')).and('have.attr', 'aria-current', 'page');
    dc('header-nav-recipes').should('not.have.attr', 'aria-current');
    dc('sidebar-footer-pro').should('be.visible');
    dc('sidebar-footer-account').should('be.visible');
    dc('sidebar-snap').should('be.visible');
    dc('sidebar-quote').should('be.visible');
  });

  it('the destinations point at the localized paths', () => {
    mountApp('fi', createElement(SidebarNav, { session: member() }));

    dc('header-nav-dashboard').should('have.attr', 'href', '/fi');
    dc('header-nav-fridge').should('have.attr', 'href', '/fi/fridge');
    dc('header-nav-search').should('have.attr', 'href', '/fi/search');
    dc('header-nav-shopping-list').should('have.attr', 'href', '/fi/shopping-list');
  });

  it('the staff group appears only for company admins and admins', () => {
    mountApp('en', createElement(SidebarNav, { session: member() }));
    dc('header-nav-company').should('not.exist');
    dc('header-nav-admin').should('not.exist');

    mountApp('en', createElement(SidebarNav, { session: member({ canManageCompany: true, isAdmin: true }) }));
    dc('header-nav-company').should('have.attr', 'href', '/en/company');
    dc('header-nav-admin').should('have.attr', 'href', '/en/admin');
  });

  it('the plans link follows showPlans, and the account link needs a signed-in user', () => {
    mountApp('en', createElement(SidebarNav, { session: member({ showPlans: false }) }));
    dc('sidebar-footer-pro').should('not.exist');
    dc('sidebar-footer-account').should('exist');

    mountApp('en', createElement(SidebarNav, { session: GUEST_NAV_SESSION }));
    dc('sidebar-footer-pro').should('exist');
    dc('sidebar-footer-account').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: a guest sees locks on the signed-in destinations, named and gated with next`, () => {
      mountApp(lang, createElement(SidebarNav, { session: GUEST_NAV_SESSION }));

      ['planner', 'cookbooks', 'shopping-list', 'my-recipes'].forEach((key) => {
        dc(`header-nav-${key}`)
          .should('have.attr', 'aria-label')
          .and('contain', t(lang, 'nav.lockedGuest'));
        dc(`header-nav-${key}`)
          .should('have.attr', 'href')
          .and('match', new RegExp(`^/${lang}/pro\\?gate=save&next=`));
        dc(`header-nav-${key}`).find('svg').should('have.length', 2);
      });
      dc('header-nav-fridge').should('have.attr', 'href', `/${lang}/fridge`).and('have.attr', 'aria-label', t(lang, 'nav.fridge'));
    });
  });

  it('the guest gate remembers where to come back to', () => {
    mountApp('en', createElement(SidebarNav, { session: GUEST_NAV_SESSION }));

    dc('header-nav-planner').invoke('attr', 'href').then((href) => {
      const url = new URL(href ?? '', 'http://x.test');
      expect(url.pathname).to.equal('/en/pro');
      expect(url.searchParams.get('gate')).to.equal('save');
      expect(url.searchParams.get('next')).to.match(/^\/en\/dashboard/);
    });
  });

  it('Search keeps its own gate: a guest still links to the search page', () => {
    mountApp('en', createElement(SidebarNav, { session: GUEST_NAV_SESSION }));

    dc('header-nav-search').should('have.attr', 'href', '/en/search');
  });

  it('a signed-in user whose plan lacks a feature sees the plan lock and a link to the destination', () => {
    mountApp('en', createElement(SidebarNav, { session: member({ access: { ...ALL_ACCESS, planner: false } }) }));

    dc('header-nav-planner').should('have.attr', 'aria-label').and('contain', t('en', 'nav.lockedPlan'));
    dc('header-nav-planner').should('have.attr', 'href').and('match', /\/en\/dashboard/).and('not.match', /gate=/);
  });

  it('while /me is loading nothing shows a lock', () => {
    mountApp('en', createElement(SidebarNav, { session: member({ access: null }) }));

    dc('header-nav-planner').should('have.attr', 'aria-label', t('en', 'nav.planner'));
  });

  it('the SnapMyFridge teaser is hidden on the snap page itself', () => {
    mountApp('en', createElement(SidebarNav, { session: member() }), { path: '/en/fridge/snap' });

    dc('sidebar-snap').should('not.exist');
  });

  it('a rail at 900px: icon-only items with accessible names, no quote, no footer links', () => {
    cy.viewport(900, 900);
    mountApp('en', createElement(SidebarNav, { session: GUEST_NAV_SESSION }));

    dc('sidebar').should('be.visible').invoke('outerWidth').should('be.lessThan', 100);
    dc('header-nav-fridge').should('have.attr', 'aria-label', t('en', 'nav.fridge')).and('have.attr', 'data-label', t('en', 'nav.fridge'));
    dc('header-nav-fridge').find('span').last().should(($label) => {
      expect($label[0]!.getBoundingClientRect().width, 'label is visually hidden').to.be.at.most(1);
    });
    dc('header-nav-planner').should('have.attr', 'aria-label').and('contain', t('en', 'nav.lockedGuest'));
    dc('sidebar-quote').should('not.be.visible');
    dc('sidebar-footer').should('not.be.visible');
    dc('sidebar-snap').should('not.be.visible');
  });

  it('hidden at 390px: the tab bar takes over', () => {
    cy.viewport(390, 844);
    mountApp('en', createElement(SidebarNav, { session: member() }));

    dc('sidebar').should('not.be.visible');
  });
});

describe('TopBar', () => {
  it('a guest sees Log in and Sign up, and no avatar', () => {
    mountApp('en', createElement(TopBar, { session: GUEST_NAV_SESSION, onLogout: () => undefined }));

    dc('header-login').should('have.attr', 'href', '/en/login');
    dc('header-signup').should('have.attr', 'href', '/en/signup');
    dc('header-avatar').should('not.exist');
  });

  it('while the session is pending it shows a placeholder, not Log in or the avatar', () => {
    mountApp('en', createElement(TopBar, { session: { ...GUEST_NAV_SESSION, pending: true }, onLogout: () => undefined }));

    dc('header-pending').should('exist');
    dc('header-login').should('not.exist');
    dc('header-avatar').should('not.exist');
  });

  it('the search pill is a labelled search form', () => {
    cy.viewport(1280, 800);
    mountApp('en', createElement(TopBar, { session: member(), onLogout: () => undefined }));

    dc('header-search').should('have.attr', 'role', 'search');
    dc('header-search-input').should('have.attr', 'placeholder', t('en', 'nav.searchPlaceholder')).type('soup{enter}');
  });

  it('the avatar button is a collapsed menu button; the plan badge shows on Pro', () => {
    mountApp('en', createElement(TopBar, { session: member({ planBadge: 'pro' }), onLogout: () => undefined }));

    // WCAG 2.5.3 (Label in Name): the accessible name starts with what the button shows: the initial of "Ann Cook" (no photo), then the plan badge.
    dc('header-avatar')
      .should('have.attr', 'aria-haspopup', 'menu')
      .and('have.attr', 'aria-expanded', 'false')
      .and('have.attr', 'aria-label', `A ${t('en', 'nav.planPro')} ${t('en', 'nav.accountMenu')}`);
    dc('header-menu').should('not.exist');
    dc('header-avatar-image-plan').should('have.text', t('en', 'nav.planPro'));
  });

  it('without a plan badge the name is the initial and "Account menu"; the opened menu itself is labelled "Account menu"', () => {
    mountApp('en', createElement(TopBar, { session: member(), onLogout: () => undefined }));

    dc('header-avatar').should('have.attr', 'aria-label', `A ${t('en', 'nav.accountMenu')}`);
    dc('header-avatar-image-plan').should('not.exist');
    dc('header-avatar').click();
    dc('header-menu').should('have.attr', 'role', 'menu').and('have.attr', 'aria-label', t('en', 'nav.accountMenu'));
  });

  it('Space on the avatar opens the menu and focuses the first item', () => {
    mountApp('en', createElement(TopBar, { session: member(), onLogout: () => undefined }));

    // Space on a focused button clicks it natively (Enter does the same in a real browser, but a simulated Enter does not).
    dc('header-avatar').focus();
    cy.press(Cypress.Keyboard.Keys.SPACE);

    dc('header-menu').should('have.attr', 'role', 'menu');
    dc('header-menu-account').should('have.focus');
    dc('header-avatar').should('have.attr', 'aria-expanded', 'true');
  });

  it('the down arrow opens the menu from the button', () => {
    mountApp('en', createElement(TopBar, { session: member(), onLogout: () => undefined }));

    dc('header-avatar').focus();
    cy.press(Cypress.Keyboard.Keys.DOWN);

    dc('header-menu-account').should('have.focus');
  });

  it('arrows, Home and End move between Account, Plans and Log out, wrapping', () => {
    mountApp('en', createElement(TopBar, { session: member(), onLogout: () => undefined }));

    dc('header-avatar').click();
    dc('header-menu-account').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.DOWN);
    dc('header-menu-pro').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.DOWN);
    dc('header-logout').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.DOWN);
    dc('header-menu-account').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.UP);
    dc('header-logout').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.HOME);
    dc('header-menu-account').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.END);
    dc('header-logout').should('have.focus');
  });

  it('Escape closes the menu and returns focus to the avatar', () => {
    mountApp('en', createElement(TopBar, { session: member(), onLogout: () => undefined }));

    dc('header-avatar').click();
    dc('header-menu-account').should('have.focus');
    cy.press(Cypress.Keyboard.Keys.ESC);

    dc('header-menu').should('not.exist');
    dc('header-avatar').should('have.focus').and('have.attr', 'aria-expanded', 'false');
  });

  it('Tab and a click outside close the menu', () => {
    mountApp('en', createElement(TopBar, { session: member(), onLogout: () => undefined }));

    dc('header-avatar').click();
    cy.press(Cypress.Keyboard.Keys.TAB);
    dc('header-menu').should('not.exist');

    dc('header-avatar').click();
    dc('header-menu').should('exist');
    cy.get('body').click(0, 0);
    dc('header-menu').should('not.exist');
  });

  it('Log out closes the menu and calls onLogout; Plans is missing when showPlans is off', () => {
    const onLogout = cy.stub().as('logout');
    mountApp('en', createElement(TopBar, { session: member({ showPlans: false }), onLogout }));

    dc('header-avatar').click();
    dc('header-menu-pro').should('not.exist');
    dc('header-logout').click();

    cy.get('@logout').should('have.been.calledOnce');
    dc('header-menu').should('not.exist');
  });
});

describe('BottomTabBar More sheet', () => {
  beforeEach(() => {
    cy.viewport(390, 844);
  });

  function mountBar(session: NavSession, onLogout: () => void = () => undefined, path = '/en') {
    mountApp('en', createElement('div', null, createElement(BottomTabBar, { session, onLogout })), { path });
  }

  it('the bar has the five tabs', () => {
    mountBar(member());

    ['home', 'fridge', 'recipes', 'search', 'more'].forEach((tab) => {
      dc(`tabbar-${tab}`).should('be.visible');
    });
    dc('tabbar-more').should('have.attr', 'aria-haspopup', 'dialog').and('have.attr', 'aria-expanded', 'false');
  });

  it('a guest sees sign up, log in, plans, diets, about and the blog, and no kitchen links', () => {
    mountBar(GUEST_NAV_SESSION);

    dc('tabbar-more').click();

    dc('more-list')
      .find('a')
      .then(($links) => {
        expect([...$links].map((link) => link.getAttribute('data-cy'))).to.deep.equal(['more-signup', 'more-login', 'more-pro', 'more-diets', 'more-about', 'more-blog']);
      });
    dc('more-planner').should('not.exist');
    dc('more-logout').should('not.exist');
  });

  it('a signed-in user gets the kitchen links, a plan-locked link is announced, and Log out', () => {
    mountBar(member({ access: { ...ALL_ACCESS, planner: false } }));

    dc('tabbar-more').click();

    dc('more-dashboard').should('have.attr', 'href', '/en/dashboard');
    dc('more-cookbooks').should('exist');
    dc('more-shopping-list').should('exist');
    dc('more-planner').should('contain.text', t('en', 'nav.lockedPlan'));
    dc('more-snap-history').should('exist');
    dc('more-logout').should('be.visible');
  });

  it('staff links show for company admins and admins only', () => {
    mountBar(member());
    dc('tabbar-more').click();
    dc('more-company').should('not.exist');
    dc('more-admin').should('not.exist');

    mountBar(member({ canManageCompany: true, isAdmin: true }));
    dc('tabbar-more').click();
    dc('more-company').should('exist');
    dc('more-admin').should('exist');
  });

  it('Log out closes the sheet and calls onLogout', () => {
    const onLogout = cy.stub().as('logout');
    mountBar(member(), onLogout);

    dc('tabbar-more').click();
    dc('more-logout').click();

    cy.get('@logout').should('have.been.calledOnce');
    dc('more-sheet').should('not.be.visible');
  });

  it('the More tab is current on pages only the sheet links to', () => {
    mountBar(member(), undefined, '/en/dashboard');
    dc('tabbar-more').should('have.attr', 'aria-current', 'page');

    mountBar(member(), undefined, '/en/fridge');
    dc('tabbar-more').should('not.have.attr', 'aria-current');
  });

  it('the sheet is a modal dialog: Tab never reaches the page behind it', () => {
    mountBar(member());

    dc('tabbar-more').click();
    dc('more-sheet').should('be.visible');

    const reached = new Set<string>();
    for (let step = 0; step < 24; step += 1) {
      cy.press(Cypress.Keyboard.Keys.TAB);
      cy.document().then((doc) => {
        const active = doc.activeElement;
        const inside = active !== null && active.closest('[data-cy="more-sheet"]') !== null;
        expect(inside || active === doc.body, `step ${step}: focus is in the sheet (or on nothing), not on the page behind`).to.equal(true);
        if (inside) reached.add(active.getAttribute('data-cy') ?? active.tagName);
      });
    }
    cy.then(() => {
      expect(reached.has('more-sheet-close'), 'the close button is reachable').to.equal(true);
      expect(reached.has('more-account'), 'the links are reachable').to.equal(true);
      expect(reached.has('tabbar-home'), 'the tab bar behind is not').to.equal(false);
    });
  });

  it('the cancel request (Escape) closes the sheet and returns focus to the More tab', () => {
    mountBar(member());

    dc('tabbar-more').click();
    dc('more-sheet').should('be.visible');
    // The browser turns Escape into a "cancel" event on the dialog, but only for a trusted key press after a trusted click;
    // Cypress's simulated click is neither, so the cancel event is sent directly.
    dc('more-sheet').then(($dialog) => {
      $dialog[0]!.dispatchEvent(new Event('cancel', { cancelable: true }));
    });

    dc('more-sheet').should('not.be.visible');
    dc('tabbar-more').should('have.focus');
  });

  it('the close button closes it, and choosing a link closes it', () => {
    mountBar(member());

    dc('tabbar-more').click();
    dc('more-sheet-close').click();
    dc('more-sheet').should('not.be.visible');

    dc('tabbar-more').click();
    dc('more-account').click();
    dc('more-sheet').should('not.be.visible');
  });
});
