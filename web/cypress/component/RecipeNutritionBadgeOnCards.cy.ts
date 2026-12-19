/// <reference types="cypress" />
// ui/RecipeCard and ui/RecipeTicket: the energy badge sits after the time (card) or under the title (ticket); with
// `nutrition` null or missing the markup has no nutrition element at all. Owner: qa-test.
import { createElement } from 'react';
import { RecipeCard } from '../../src/ui/RecipeCard/RecipeCard';
import { RecipeTicket } from '../../src/ui/RecipeTicket/RecipeTicket';
import { dc } from '../support/dc';
import { mountApp } from '../support/mountApp';

const HREF = '/en/recipes/soup';

describe('RecipeCard nutrition badge', () => {
  it('shows the badge after the time in the meta line', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'starter', totalMinutes: 30, nutrition: { kcal: 420, status: 'high' } }));

    dc('recipe-card-nutrition').should('contain.text', '420 kcal');
    dc('recipe-card-meta').invoke('text').then((text) => {
      expect(text.indexOf('30'), 'time first').to.be.greaterThan(-1);
      expect(text.indexOf('420 kcal'), 'badge after the time').to.be.greaterThan(text.indexOf('30'));
    });
    dc('recipe-card-meta').find('[data-cy="recipe-card-nutrition"]').should('have.length', 1);
  });

  it('a Medium recipe shows "≈"', () => {
    mountApp('en', createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'starter', totalMinutes: 30, nutrition: { kcal: 310, status: 'medium' } }));

    dc('recipe-card-nutrition').should('contain.text', '≈');
  });

  [null, undefined].forEach((nutrition) => {
    it(`nutrition ${String(nutrition)}: no nutrition element in the markup`, () => {
      mountApp('en', createElement(RecipeCard, { title: 'Soup', href: HREF, course: 'starter', totalMinutes: 30, nutrition }));

      dc('recipe-card-nutrition').should('not.exist');
      dc('recipe-card').invoke('html').should('not.match', /kcal|nutrition/i);
    });
  });
});

describe('RecipeTicket nutrition badge', () => {
  it('shows the badge (High, no "≈")', () => {
    mountApp('en', createElement(RecipeTicket, { variant: 'browse', title: 'Soup', href: HREF, course: 'starter', totalMinutes: 30, nutrition: { kcal: 420, status: 'high' } }));

    dc('recipe-ticket-nutrition').should('contain.text', '420 kcal').and('not.contain.text', '≈');
  });

  it('a Medium recipe shows "≈"', () => {
    mountApp('en', createElement(RecipeTicket, { variant: 'browse', title: 'Soup', href: HREF, course: 'starter', nutrition: { kcal: 310, status: 'medium' } }));

    dc('recipe-ticket-nutrition').should('contain.text', '≈');
  });

  [null, undefined].forEach((nutrition) => {
    it(`nutrition ${String(nutrition)}: no nutrition element in the markup`, () => {
      mountApp('en', createElement(RecipeTicket, { variant: 'browse', title: 'Soup', href: HREF, course: 'starter', totalMinutes: 30, nutrition }));

      dc('recipe-ticket-nutrition').should('not.exist');
      dc('recipe-ticket').invoke('html').should('not.match', /kcal/i);
    });
  });
});
