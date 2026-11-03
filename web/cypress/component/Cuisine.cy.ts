// Cuisine labels: every code translates in bg/en/fi and is never shown as the raw capitalised code.
import { createElement, type ReactElement } from 'react';
import type { MenuCardDto } from '../../src/api/generated/model/menuCardDto';
import type { RecipeCardDto } from '../../src/api/generated/model/recipeCardDto';
import { CUISINE_CODES } from '../../src/features/admin/cuisines';
import { MenuCard } from '../../src/features/results/MenuCard';
import i18n, { activateLanguage } from '../../src/i18n/i18n';
import { cuisineName } from '../../src/lib/cuisine';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';

/** The backend vocabulary (Cuisine.All in ClassificationContracts.cs), read from the C# source so the two cannot drift. */
const CONTRACTS = '../src/FridgeFork.Application/Translation/ClassificationContracts.cs';

const dc = (name: string) => cy.get(`[data-cy="${name}"]`);

/** What the UI would show for an unknown code: the lower-cased code with a capital first letter. */
const rawLabel = (code: string) => code.charAt(0).toUpperCase() + code.slice(1).toLowerCase();

async function labelsIn(lang: Lang, codes: readonly string[]): Promise<string[]> {
  await activateLanguage(lang);
  const fixedT = i18n.getFixedT(lang);
  return codes.map((code) => cuisineName(i18n, fixedT, code));
}

function backendCodes(source: string): string[] {
  const block = /public static class Cuisine\s*\{([\s\S]*?)public static IReadOnlyList<string> All/.exec(source)?.[1] ?? '';
  return [...block.matchAll(/public const string \w+ = "(\w+)";/g)].map((m) => m[1] ?? '');
}

const recipe = (n: number): RecipeCardDto => ({
  recipeId: `00000000-0000-0000-0000-00000000000${n}`,
  slug: `recipe-${n}`,
  title: `Recipe ${n}`,
  language: 'en',
  origin: 'catalogue',
  course: null,
  cuisine: null,
  minutes: 30,
  difficulty: null,
  coverage: 1,
  requiredCount: 2,
  matchedCount: 2,
  usedProductIds: [],
  missing: [],
});

const menu = (cuisine: string): MenuCardDto => ({
  menuId: `menu-${cuisine}`,
  cuisine,
  starter: recipe(1),
  main: recipe(2),
  dessert: recipe(3),
  borrowedCourses: [],
  totalMinutes: 90,
  coverage: 1,
  missing: [],
});

function mountMenu(lang: Lang, cuisine: string) {
  const onSave = cy.stub().as('onSave');
  return mountApp(lang, createElement(MenuCard, { menu: menu(cuisine), index: 1, onSave }) as ReactElement);
}

describe('cuisineName', () => {
  it('translates nordic in bg, en and fi', () => {
    cy.wrap(labelsIn('bg', ['nordic'])).should('deep.equal', ['Скандинавско']);
    cy.wrap(labelsIn('en', ['nordic'])).should('deep.equal', ['Nordic']);
    cy.wrap(labelsIn('fi', ['nordic'])).should('deep.equal', ['Pohjoismaat']);
  });

  LANGS.forEach((lang) => {
    it(`${lang}: multi-word codes are translated, not shown as the raw capitalised code`, () => {
      ['centraleuropean', 'easterneuropean', 'middleeastern', 'eastasian', 'southeastasian'].forEach((code) => {
        cy.wrap(labelsIn(lang, [code])).should('deep.equal', [t(lang, `cuisine.${code}`)]);
        cy.wrap(labelsIn(lang, [code])).should('not.deep.equal', [rawLabel(code)]);
      });
    });

    it(`${lang}: the code is matched in any case`, () => {
      cy.wrap(labelsIn(lang, ['CentralEuropean', ' NORDIC '])).should('deep.equal', [
        t(lang, 'cuisine.centraleuropean'),
        t(lang, 'cuisine.nordic'),
      ]);
    });
  });

  it('an unknown code is shown capitalised, not hidden', () => {
    cy.wrap(labelsIn('en', ['klingon'])).should('deep.equal', ['Klingon']);
  });
});

describe('cuisine labels on a menu title', () => {
  const expected: Record<Lang, Record<string, string>> = {
    bg: { nordic: 'Скандинавско меню', centraleuropean: 'Централноевропейско меню', southeastasian: 'Югоизточноазиатско меню' },
    en: { nordic: 'Nordic menu', centraleuropean: 'Central European menu', southeastasian: 'Southeast Asian menu' },
    fi: { nordic: 'Pohjoismaat menu', centraleuropean: 'Keskieurooppalainen menu', southeastasian: 'Kaakkoisaasialainen menu' },
  };

  LANGS.forEach((lang) => {
    Object.entries(expected[lang]).forEach(([code, title]) => {
      it(`${lang}: ${code} renders "${title}"`, () => {
        mountMenu(lang, code);

        dc('menu-card-title').should('have.text', title);
      });
    });
  });
});

describe('cuisine select options', () => {
  it('the app list covers every backend cuisine code', () => {
    cy.readFile(CONTRACTS).then((source: string) => {
      const codes = backendCodes(source);
      expect(codes, 'codes parsed from ClassificationContracts.cs').to.have.length.greaterThan(10);
      codes.forEach((code) => {
        expect(CUISINE_CODES, `CUISINE_CODES has ${code.toLowerCase()}`).to.include(code.toLowerCase());
      });
    });
  });

  it('the app list has no duplicates and only lower-case codes', () => {
    expect(new Set(CUISINE_CODES).size).to.equal(CUISINE_CODES.length);
    CUISINE_CODES.forEach((code) => expect(code).to.equal(code.toLowerCase()));
  });

  LANGS.forEach((lang) => {
    it(`${lang}: no option label is a raw code, and every code has its own label`, () => {
      cy.wrap(labelsIn(lang, CUISINE_CODES)).then((labels) => {
        const options = labels as string[];
        CUISINE_CODES.forEach((code, i) => {
          expect(options[i], `${lang} label of ${code}`).to.equal(t(lang, `cuisine.${code}`));
          // In English a single-word code ("Italian") is the same word as its label, so the raw check is for bg and fi.
          if (lang !== 'en') expect(options[i], `${lang} ${code} is not raw`).not.to.equal(rawLabel(code));
        });
        expect(new Set(options).size, 'labels are unique').to.equal(CUISINE_CODES.length);
      });
    });
  });
});
