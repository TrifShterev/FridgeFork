/// <reference types="cypress" />
// Bulgarian and Finnish are the longest languages of My Kitchen: at 360 px the planner toolbar (the nav buttons, the view
// buttons) and the menu editor, with a long name and dishes in its rows, must fit. Each language gets a pixel snapshot of the
// two surfaces and DOM checks on the toolbar buttons (no button overflows itself, a view label stays on one line, the page
// does not scroll sideways). Baselines live in __image_snapshots__; refresh them on purpose with
//   npm --prefix web exec cypress -- run --component --spec cypress/component/KitchenTextFit.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
// Owner: qa-test.
import { createElement } from 'react';
import { DashboardPage } from '../../src/features/dashboard/DashboardPage';
import { MenuEditorModal } from '../../src/features/kitchen/menus/MenuEditorModal';
import { PRO_USER, stubPlans } from '../support/accountFixtures';
import { cookbooksResponse, customMenu, dashboardWith, menusResponse, planResponse, recipeCard } from '../support/kitchenFixtures';
import { assertNoPageScroll, lineBoxCount } from '../support/layout';
import { endSession, mountConnected } from '../support/mountConnected';
import type { Lang } from '../support/i18n';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  maxDiffThreshold: 0.002,
  diffConfig: { includeAA: false },
} as const;

/** A long name (under the 80-character limit) in each language, so the editor's title field and rows are stressed. */
const LONG_NAME: Record<'bg' | 'fi', string> = {
  bg: 'Празнична вечеря за приятели и семейство през целия уикенд',
  fi: 'Juhlaillallinen ystävien ja perheen kanssa koko viikonlopuksi',
};

const SOUP = recipeCard('r-soup', 'Доматена супа с билки и печени чушки', 'starter', 25);
const PASTA = recipeCard('r-pasta', 'Паста с пресни домати, босилек и пармезан', 'main', 20);

function stubReads() {
  stubPlans();
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/menus' }, { body: menusResponse() });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/cookbooks' }, { body: cookbooksResponse([]) });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/recipes' }, { body: { items: [], submissionsLast24h: 0, dailyLimit: 5 } });
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/meal-plan' }, (req) => {
    req.reply(planResponse(String(req.query.from), String(req.query.to), [], 14, '2026-11-29'));
  });
}

function mountPlannerToolbar(lang: Lang) {
  cy.clock(Date.parse('2026-11-15T10:00:00Z'), ['Date']);
  cy.viewport(360, 800);
  stubReads();
  return mountConnected(lang, createElement(DashboardPage), {
    user: PRO_USER,
    dashboard: dashboardWith([SOUP, PASTA]),
    route: { path: '/:lang/dashboard', entry: `/${lang}/dashboard?tab=planner&view=week&date=2026-11-16` },
  });
}

function mountEditor(lang: 'bg' | 'fi') {
  cy.viewport(360, 800);
  stubReads();
  const menu = customMenu('m-long', LONG_NAME[lang], [
    { recipe: SOUP, course: 'starter' },
    { recipe: PASTA, course: 'main' },
  ]);
  return mountConnected(lang, createElement(MenuEditorModal, { menu, onClose: () => undefined }), {
    user: PRO_USER,
    dashboard: dashboardWith([SOUP, PASTA]),
  });
}

afterEach(() => {
  endSession();
});

describe('My Kitchen text fit at 360 px: the planner toolbar', () => {
  (['bg', 'en', 'fi'] as const).forEach((lang) => {
    it(`/${lang}: the nav and view buttons hold their labels on one line and the page does not scroll sideways`, () => {
      mountPlannerToolbar(lang);

      cy.dataCy('kitchen-planner-views').should('be.visible');
      cy.dataCy('kitchen-planner-views').find('button').each(($button) => {
        const button = $button[0] as HTMLElement;
        expect(button.scrollWidth, `${button.textContent} scrollWidth`).to.be.at.most(button.clientWidth);
        expect(lineBoxCount(button), `${button.textContent} lines`).to.equal(1);
      });
      cy.dataCy('kitchen-planner-today').then(($today) => {
        expect(lineBoxCount($today[0] as HTMLElement), 'the Today label lines').to.equal(1);
      });
      assertNoPageScroll();
    });
  });
});

describe('My Kitchen text fit at 360 px: snapshots', () => {
  (['bg', 'fi'] as const).forEach((lang) => {
    it(`${lang}: the planner toolbar at 360 px (the longest labels)`, () => {
      mountPlannerToolbar(lang);

      // The toolbar is the first child of the planner section (nav, title and views).
      cy.dataCy('kitchen-planner').should('be.visible').children().first().matchImage({ ...MATCH, title: `Planner toolbar 360 px ${lang}` });
    });

    it(`${lang}: the menu editor with a long name and two dishes at 360 px`, () => {
      mountEditor(lang);

      cy.dataCy('kitchen-menu-editor').should('be.visible');
      cy.dataCy('kitchen-menu-editor-items').should('have.length', 1).find('[data-cy="kitchen-menu-editor-item"]').should('have.length', 2);
      cy.dataCy('kitchen-menu-editor').matchImage({ ...MATCH, title: `Menu editor 360 px ${lang}` });
    });
  });
});
