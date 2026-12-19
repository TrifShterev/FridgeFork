/// <reference types="cypress" />
// ui/NutritionBadge: "420 kcal" for High; "≈ 310 kcal" with an "Estimated" title and a screen-reader "approximately" for
// Medium; nothing for Low, Unavailable or no value (toCardNutrition maps those to null). Owner: qa-test.
import { createElement } from 'react';
import { NutritionBadge } from '../../src/ui/NutritionBadge/NutritionBadge';
import { toCardNutrition } from '../../src/ui/nutritionFormat';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

describe('NutritionBadge', () => {
  it('High: the value only, with no "≈" and no title', () => {
    mountApp('en', createElement(NutritionBadge, { nutrition: { kcal: 420, status: 'high' } }));

    dc('nutrition-badge').should('contain.text', '420 kcal').and('not.contain.text', '≈').and('not.have.attr', 'title');
    dc('nutrition-badge').should('not.contain.text', t('en', 'nutrition.approximately'));
  });

  it('Medium: "≈", the "Estimated" title and a screen-reader "approximately"', () => {
    mountApp('en', createElement(NutritionBadge, { nutrition: { kcal: 310, status: 'medium' } }));

    dc('nutrition-badge').should('contain.text', '≈').and('contain.text', '310 kcal').and('have.attr', 'title', t('en', 'nutrition.estimated'));
    dc('nutrition-badge').should('contain.text', t('en', 'nutrition.approximately'));
    // The "≈" is hidden from a screen reader (it reads "approximately" instead).
    dc('nutrition-badge').find('[aria-hidden="true"]').should('have.text', '≈ ');
  });

  it('the screen reader also hears "per serving"', () => {
    mountApp('en', createElement(NutritionBadge, { nutrition: { kcal: 420, status: 'high' } }));

    dc('nutrition-badge').should('contain.text', t('en', 'nutrition.perServingShort'));
  });

  it('null and undefined render nothing', () => {
    mountApp('en', createElement(NutritionBadge, { nutrition: null }));
    dc('nutrition-badge').should('not.exist');
    mountApp('en', createElement(NutritionBadge, { nutrition: undefined }));
    dc('nutrition-badge').should('not.exist');
  });

  [
    ['low', 300],
    ['unavailable', 300],
    ['high', null],
    [null, 300],
    [undefined, 300],
  ].forEach(([status, kcal]) => {
    it(`a card with status ${String(status)} and energy ${String(kcal)} gets no badge`, () => {
      const nutrition = toCardNutrition(kcal as number | null, status as string | null | undefined);
      expect(nutrition).to.equal(null);
      mountApp('en', createElement(NutritionBadge, { nutrition }));

      dc('nutrition-badge').should('not.exist');
    });
  });

  it('the selector can be overridden', () => {
    mountApp('en', createElement(NutritionBadge, { nutrition: { kcal: 420, status: 'high' }, 'data-cy': 'custom-badge' }));

    dc('custom-badge').should('exist');
    dc('nutrition-badge').should('not.exist');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: the unit and the Medium title follow the language`, () => {
      mountApp(lang, createElement(NutritionBadge, { nutrition: { kcal: 310, status: 'medium' } }));

      dc('nutrition-badge').should('have.attr', 'title', t(lang, 'nutrition.estimated')).and('contain.text', '310 kcal');
    });
  });
});
