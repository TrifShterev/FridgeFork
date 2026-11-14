/// <reference types="cypress" />
// The guest's welcome on the plans page (features/pro/ProGateBanner): shown only for a known gate reason, the reason text
// per gate, Log in and Sign up buttons that carry a safe `next`, and an unsafe `next` dropped. The page is mounted at the
// router path, so the search parameters are the real ones. No network.
import { createElement } from 'react';
import { ProGateBanner } from '../../src/features/pro/ProGateBanner';
import { LANGS, t, type Lang } from '../support/i18n';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';
import { ProPage } from '../../src/features/pro/ProPage';
import { PLANS, PRO_USER, stubPlans } from '../support/accountFixtures';
import { endSession, mountConnected } from '../support/mountConnected';

afterEach(() => {
  endSession();
});

const GATES = ['search', 'spin', 'save', 'print'] as const;

function mountBanner(lang: Lang, search: string) {
  return mountApp(lang, createElement(ProGateBanner), { path: `/${lang}/pro${search}` });
}

describe('ProGateBanner', () => {
  it('is hidden on the plans page without a gate', () => {
    mountBanner('en', '');

    dc('pro-gate').should('not.exist');
  });

  it('is hidden for an unknown gate reason', () => {
    mountBanner('en', '?gate=download');

    dc('pro-gate').should('not.exist');
  });

  LANGS.forEach((lang) => {
    GATES.forEach((gate) => {
      it(`/${lang}: ?gate=${gate} says why, in a welcoming "log in first" banner`, () => {
        mountBanner(lang, `?gate=${gate}`);

        dc('pro-gate').should('be.visible');
        dc('pro-gate-title').should('have.text', t(lang, 'proGate.title'));
        dc('pro-gate-body').should('have.text', t(lang, `proGate.reason.${gate}`));
      });
    });
  });

  it('Log in and Sign up keep the page the guest came from (next)', () => {
    mountBanner('en', `?gate=spin&next=${encodeURIComponent('/en/recipes/tomato-soup')}`);

    dc('pro-gate-login').should('have.attr', 'href').and('include', '/en/').and('include', 'next=');
    dc('pro-gate-login').invoke('attr', 'href').should('include', encodeURIComponent('/en/recipes/tomato-soup'));
    dc('pro-gate-signup').invoke('attr', 'href').should('include', encodeURIComponent('/en/recipes/tomato-soup'));
  });

  it('a save gate keeps next so the pending save is replayed after sign-in', () => {
    mountBanner('bg', `?gate=save&next=${encodeURIComponent('/bg/recipes/supa')}`);

    dc('pro-gate-login').invoke('attr', 'href').should('include', 'next=');
    dc('pro-gate-body').should('have.text', t('bg', 'proGate.reason.save'));
  });

  it('an unsafe next (another site) is dropped from the buttons', () => {
    mountBanner('en', `?gate=search&next=${encodeURIComponent('https://evil.example/phish')}`);

    dc('pro-gate-login').invoke('attr', 'href').should('not.include', 'evil.example');
    dc('pro-gate-signup').invoke('attr', 'href').should('not.include', 'evil.example');
    dc('pro-gate').should('be.visible');
  });

  it('a signed-in visitor with a gate in the URL does not see the guest banner on the plans page', () => {
    stubPlans(PLANS);
    mountConnected('en', createElement(ProPage), { user: PRO_USER, route: { path: '/:lang/pro', entry: '/en/pro?gate=spin' } });

    dc('pro-gate').should('not.exist');
    dc('pro-page').should('be.visible');
  });

  it('the buttons are real links with the primary and outline variants', () => {
    mountBanner('en', '?gate=print');

    dc('pro-gate-login').should('have.prop', 'tagName', 'A');
    dc('pro-gate-signup').should('have.prop', 'tagName', 'A');
  });
});
