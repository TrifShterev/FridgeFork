/// <reference types="cypress" />
// ui/NutritionPanel: the kcal headline ("≈" unless High), the status lines, the scope radio group (per 100 g disabled with
// its hint when the API sent none), whole recipe following the servings prop, "< 0,5 g" and "—", the breakdown collapsed
// at 390 px and open on desktop, the credits grouped by source, and the excluded / optional notes. No server involved.
// Visual baselines: NutritionPanelVisual.cy.ts. Owner: qa-test.
import { createElement } from 'react';
import type { RecipeNutritionDto } from '../../src/api/generated/model/recipeNutritionDto';
import { NutritionPanel } from '../../src/ui/NutritionPanel/NutritionPanel';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';
import { ESTIMATED, excludedLine, HIGH, LOW, MEDIUM, values } from '../support/nutritionFixtures';

function mountPanel(lang: Lang, nutrition: RecipeNutritionDto, shownServings = nutrition.wholeRecipeServings, width = 1000) {
  cy.viewport(width, 900);
  return mountApp(lang, createElement(NutritionPanel, { nutrition, lang, shownServings }));
}

describe('NutritionPanel: headline and status lines', () => {
  it('High: the energy has no "≈" and there is no status line', () => {
    mountPanel('en', HIGH);

    dc('nutrition-title').should('have.text', t('en', 'nutrition.title'));
    dc('nutrition-kcal').should('have.text', t('en', 'nutrition.kcalValue', { value: '420' })).and('not.contain.text', '≈');
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.perServing'));
    dc('nutrition-status-estimated').should('not.exist');
    dc('nutrition-status-partial').should('not.exist');
    dc('nutrition-excluded').should('not.exist');
    dc('nutrition-optional-excluded').should('not.exist');
  });

  it('Medium: "≈" with "approximately" for a screen reader, and the "Estimated" line', () => {
    mountPanel('en', MEDIUM);

    dc('nutrition-kcal').should('contain.text', '≈').and('contain.text', t('en', 'nutrition.approximately')).and('contain.text', '310 kcal');
    dc('nutrition-status-estimated').should('have.text', t('en', 'nutrition.statusEstimated'));
    dc('nutrition-status-partial').should('not.exist');
  });

  it('Low: "≈" and the "Partial calculation" line', () => {
    mountPanel('en', LOW);

    dc('nutrition-kcal').should('contain.text', '≈').and('contain.text', '180 kcal');
    dc('nutrition-status-partial').should('have.text', t('en', 'nutrition.statusPartial'));
    dc('nutrition-status-estimated').should('not.exist');
  });

  it('an unknown energy shows "—" (never 0) with a hidden "not available"', () => {
    mountPanel('en', { ...HIGH, perServing: { ...HIGH.perServing, energyKcal: null } });

    dc('nutrition-kcal').should('contain.text', '—').and('contain.text', t('en', 'nutrition.notAvailable')).and('not.contain.text', '0 kcal');
  });
});

describe('NutritionPanel: the scope switch', () => {
  it('per 100 g is disabled with its hint when the API sent no per-100 g values', () => {
    mountPanel('en', LOW);

    dc('nutrition-scope').find('input[type="radio"]').should('have.length', 3);
    dc('nutrition-scope-per-serving').should('be.checked');
    dc('nutrition-scope-whole-recipe').should('be.enabled');
    dc('nutrition-scope-per-100g').should('be.disabled');
    dc('nutrition-per-100g-hint').should('have.text', t('en', 'nutrition.per100gHint'));
    dc('nutrition-scope-per-100g').invoke('attr', 'aria-describedby').then((id) => {
      cy.get(`#${String(id)}`).should('have.attr', 'data-cy', 'nutrition-per-100g-hint');
    });
  });

  it('per 100 g is enabled without a hint when the values exist, and it switches the numbers and the caption', () => {
    mountPanel('en', HIGH);

    dc('nutrition-per-100g-hint').should('not.exist');
    dc('nutrition-scope-per-100g').should('be.enabled').check({ force: true });
    dc('nutrition-kcal').should('have.text', t('en', 'nutrition.kcalValue', { value: '140' }));
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.per100g'));
    dc('nutrition-value-protein').should('have.text', t('en', 'nutrition.grams', { value: '6' }));
  });

  it('whole recipe uses the API values when the servings match', () => {
    mountPanel('en', HIGH, 4);

    dc('nutrition-scope-whole-recipe').check({ force: true });
    dc('nutrition-kcal').should('have.text', t('en', 'nutrition.kcalValue', { value: '1,680' }));
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.wholeRecipe', { count: 4 }));
  });

  it('whole recipe follows the servings prop (per serving x servings) while per serving stays fixed', () => {
    mountPanel('en', HIGH, 6);

    // 420 x 6 = 2,520 kcal; 18 g x 6 = 108 g.
    dc('nutrition-scope-whole-recipe').check({ force: true });
    dc('nutrition-kcal').should('have.text', t('en', 'nutrition.kcalValue', { value: '2,520' }));
    dc('nutrition-value-protein').should('have.text', t('en', 'nutrition.grams', { value: '108' }));
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.wholeRecipe', { count: 6 }));

    dc('nutrition-scope-per-serving').check({ force: true });
    dc('nutrition-kcal').should('have.text', t('en', 'nutrition.kcalValue', { value: '420' }));
    dc('nutrition-value-protein').should('have.text', t('en', 'nutrition.grams', { value: '18' }));
  });

  it('a single serving uses the singular caption', () => {
    mountPanel('en', HIGH, 1);

    dc('nutrition-scope-whole-recipe').check({ force: true });
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.wholeRecipe', { count: 1 }));
    dc('nutrition-kcal').should('have.text', t('en', 'nutrition.kcalValue', { value: '420' }));
  });
});

describe('NutritionPanel: breakdown values', () => {
  (['bg', 'fi'] as const).forEach((lang) => {
    it(`${lang}: a value below half a gram reads "< 0,5 g" and an unknown nutrient reads "—"`, () => {
      mountPanel(lang, LOW);

      dc('nutrition-value-fat').should('have.text', '< 0,5 g');
      dc('nutrition-value-fibre').should('contain.text', '—').and('contain.text', t(lang, 'nutrition.notAvailable')).and('not.contain.text', '0 g');
      dc('nutrition-value-protein').should('have.text', t(lang, 'nutrition.grams', { value: '7' }));
    });
  });

  it('en: a value below half a gram reads "< 0.5 g"', () => {
    mountPanel('en', LOW);

    dc('nutrition-value-fat').should('have.text', '< 0.5 g');
  });

  it('a decimal gram value follows the language (1,5 g in Finnish and Bulgarian, 1.5 g in English)', () => {
    const half = { ...HIGH, perServing: { ...HIGH.perServing, fibreG: { value: 1.5, isBelowHalf: false } } };
    mountPanel('fi', half);
    dc('nutrition-value-fibre').should('have.text', '1,5 g');
    mountPanel('en', half);
    dc('nutrition-value-fibre').should('have.text', '1.5 g');
  });

  it('lists the six nutrients in order, with a macro-share bar that carries a text alternative', () => {
    mountPanel('en', HIGH);

    ['energy', 'protein', 'carbohydrate', 'fat', 'fibre', 'sugars'].forEach((key) => {
      dc(`nutrition-row-${key}`).should('exist');
    });
    dc('nutrition-macro-bar').should('have.attr', 'role', 'img').and('have.attr', 'aria-label').and('contain', 'protein 18%');
  });

  it('no macro-share bar when a macro is unknown', () => {
    mountPanel('en', { ...HIGH, perServing: { ...HIGH.perServing, fatG: null } });

    dc('nutrition-macros').should('not.exist');
  });
});

describe('NutritionPanel: the breakdown disclosure', () => {
  it('is open on a desktop and toggles with aria-expanded', () => {
    mountPanel('en', HIGH, 4, 1000);

    dc('nutrition-toggle').should('have.attr', 'aria-expanded', 'true').and('have.text', t('en', 'nutrition.hideBreakdown'));
    dc('nutrition-breakdown').should('be.visible');
    dc('nutrition-toggle').click();
    dc('nutrition-toggle').should('have.attr', 'aria-expanded', 'false').and('have.text', t('en', 'nutrition.showBreakdown'));
    dc('nutrition-breakdown').should('not.be.visible');
  });

  it('is collapsed at 390 px and opens on tap', () => {
    mountPanel('en', HIGH, 4, 390);

    dc('nutrition-toggle').should('have.attr', 'aria-expanded', 'false').and('have.text', t('en', 'nutrition.showBreakdown'));
    dc('nutrition-breakdown').should('not.be.visible');
    dc('nutrition-kcal').should('be.visible');
    dc('nutrition-toggle').click();
    dc('nutrition-toggle').should('have.attr', 'aria-expanded', 'true');
    dc('nutrition-breakdown').should('be.visible');
    dc('nutrition-table').should('be.visible');
  });

  it('the toggle controls the breakdown region', () => {
    mountPanel('en', HIGH);

    dc('nutrition-toggle').invoke('attr', 'aria-controls').then((id) => {
      cy.get(`#${String(id)}`).should('have.attr', 'data-cy', 'nutrition-breakdown');
    });
  });
});

describe('NutritionPanel: credits and notes', () => {
  it('prints only the sources used, with every usda-* code as one USDA line', () => {
    mountPanel('en', MEDIUM);

    dc('nutrition-method-toggle').should('have.attr', 'aria-expanded', 'false').click().should('have.attr', 'aria-expanded', 'true');
    dc('nutrition-sources').find('li').should('have.length', 2);
    dc('nutrition-source-fineli').should('have.text', t('en', 'nutrition.sources.fineli'));
    dc('nutrition-source-usda').should('have.text', t('en', 'nutrition.sources.usda'));
    dc('nutrition-source-ncpha').should('not.exist');
    dc('nutrition-source-admin').should('not.exist');
  });

  it('a recipe with only USDA and admin foods credits those two and not Fineli', () => {
    mountPanel('en', LOW);

    dc('nutrition-method-toggle').click();
    dc('nutrition-sources').find('li').should('have.length', 2);
    dc('nutrition-source-usda').should('exist');
    dc('nutrition-source-admin').should('exist');
    dc('nutrition-source-fineli').should('not.exist');
  });

  it('no sources: no credit list', () => {
    mountPanel('en', { ...HIGH, sources: [] });

    dc('nutrition-method-toggle').click();
    dc('nutrition-sources').should('not.exist');
  });

  it('"Doesn\'t include" names four lines and then "and N more"', () => {
    mountPanel('en', LOW);

    dc('nutrition-excluded').should('have.text', t('en', 'nutrition.excluded', { items: `Flour, Butter, Sugar, Milk${t('en', 'nutrition.andMore', { count: 2 })}` }));
    dc('nutrition-excluded').should('not.contain.text', 'Cocoa');
  });

  it('"and N more" counts lines the API capped from its list (excludedCount above the list)', () => {
    mountPanel('en', { ...LOW, excludedCount: 9 });

    dc('nutrition-excluded').should('contain.text', t('en', 'nutrition.andMore', { count: 5 }));
  });

  it('with four or fewer lines there is no "and N more"', () => {
    const three = [excludedLine(1, 'Flour'), excludedLine(2, 'Butter'), excludedLine(3, 'Sugar')];
    mountPanel('en', { ...LOW, excluded: three, excludedCount: 3 });

    dc('nutrition-excluded').should('have.text', t('en', 'nutrition.excluded', { items: 'Flour, Butter, Sugar' }));
  });

  it('the optional note shows when optional lines were left out', () => {
    mountPanel('en', MEDIUM);

    dc('nutrition-optional-excluded').should('have.text', t('en', 'nutrition.optionalExcluded'));
  });

  it('a High recipe with nothing left out has neither note', () => {
    mountPanel('en', { ...HIGH, perServing: values(420, 18, 52, 14, 6, 8) });

    dc('nutrition-excluded').should('not.exist');
    dc('nutrition-optional-excluded').should('not.exist');
  });
});

describe('NutritionPanel: languages', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: the title, the scope labels and the kcal unit follow the language`, () => {
      mountPanel(lang, HIGH);

      dc('nutrition-title').should('have.text', t(lang, 'nutrition.title'));
      dc('nutrition-scope-per-serving').parent().should('contain.text', t(lang, 'nutrition.scope.perServing'));
      dc('nutrition-scope-whole-recipe').parent().should('contain.text', t(lang, 'nutrition.scope.wholeRecipe'));
      dc('nutrition-kcal').should('have.text', t(lang, 'nutrition.kcalValue', { value: '420' }));
    });
  });
});

describe('NutritionPanel: per 100 g from an estimated weight', () => {
  const nothingEstimated = () => {
    dc('nutrition-per100g-estimated').should('not.exist');
    dc('nutrition-per100g-hint').should('not.exist');
    dc('nutrition-kcal').should('not.contain.text', '≈');
    dc('nutrition-table').should('not.contain.text', '≈');
  };

  it('enables the scope; "≈", the tag, the hint and the caption show only in that scope', () => {
    mountPanel('en', ESTIMATED);

    dc('nutrition-scope-per-100g').should('be.enabled');
    dc('nutrition-per-100g-hint').should('not.exist');
    nothingEstimated();

    dc('nutrition-scope-per-100g').check({ force: true });
    dc('nutrition-kcal').should('contain.text', '≈').and('contain.text', t('en', 'nutrition.approximately')).and('contain.text', '140 kcal');
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.per100gEstimated'));
    dc('nutrition-per100g-estimated').should('have.text', t('en', 'nutrition.per100gEstimated'));
    dc('nutrition-per100g-hint').should('have.text', t('en', 'nutrition.per100gEstimatedHint'));
    dc('nutrition-value-energy').should('have.text', `≈ ${t('en', 'nutrition.kcalValue', { value: '140' })}`);
    dc('nutrition-value-protein').should('have.text', `≈ ${t('en', 'nutrition.grams', { value: '6' })}`);
    // "≈ < 0.5 g" would be noise.
    dc('nutrition-value-fat').should('have.text', '< 0.5 g');

    dc('nutrition-scope-whole-recipe').check({ force: true });
    nothingEstimated();
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.wholeRecipe', { count: 4 }));
    dc('nutrition-scope-per-serving').check({ force: true });
    nothingEstimated();
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.perServing'));
  });

  (['bg', 'fi'] as const).forEach((lang) => {
    it(`${lang}: the estimated caption, tag and hint follow the language`, () => {
      mountPanel(lang, ESTIMATED);

      dc('nutrition-scope-per-100g').check({ force: true });
      dc('nutrition-caption').should('have.text', t(lang, 'nutrition.caption.per100gEstimated'));
      dc('nutrition-per100g-estimated').should('have.text', t(lang, 'nutrition.per100gEstimated'));
      dc('nutrition-per100g-hint').should('have.text', t(lang, 'nutrition.per100gEstimatedHint'));
    });
  });

  it('an entered weight reads like any other value: no tag, hint or "≈"', () => {
    mountPanel('en', HIGH);

    dc('nutrition-scope-per-100g').check({ force: true });
    dc('nutrition-caption').should('have.text', t('en', 'nutrition.caption.per100g'));
    nothingEstimated();
  });

  it('without a weight the scope stays disabled with the old hint only', () => {
    mountPanel('en', { ...HIGH, per100G: null, per100GSource: null });

    dc('nutrition-scope-per-100g').should('be.disabled');
    dc('nutrition-per-100g-hint').should('have.text', t('en', 'nutrition.per100gHint'));
    nothingEstimated();
  });
});
