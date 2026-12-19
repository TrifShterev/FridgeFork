/// <reference types="cypress" />
// ui/MenuTicket: the per-person energy line shows only when all three courses have a value; never a partial sum.
// "≈" when any course is Medium. Owner: qa-test.
import { createElement } from 'react';
import type { Course } from '../../src/ui/catalogue';
import { MenuTicket, type MenuTicketCourse } from '../../src/ui/MenuTicket/MenuTicket';
import type { CardNutrition } from '../../src/ui/nutritionFormat';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const COURSES: readonly Course[] = ['starter', 'main', 'dessert'];

function course(name: Course, nutrition: CardNutrition | null | undefined, gone = false): MenuTicketCourse {
  return {
    course: name,
    title: `Dish ${name}`,
    href: `/en/recipes/${name}`,
    minutes: 20,
    seed: name,
    ...(nutrition === undefined ? {} : { nutrition }),
    ...(gone ? { gone: true } : {}),
  };
}

function mountMenu(nutritions: readonly (CardNutrition | null | undefined)[], gone = -1) {
  const courses = nutritions.map((nutrition, index) => course(COURSES[index] ?? 'main', nutrition, index === gone));
  return mountApp('en', createElement(MenuTicket, { index: 1, title: 'Test menu', courses, totalMinutes: 60, missing: [] }));
}

const high = (kcal: number): CardNutrition => ({ kcal, status: 'high' });
const medium = (kcal: number): CardNutrition => ({ kcal, status: 'medium' });

describe('MenuTicket per-person energy', () => {
  it('all three courses with values: the rounded sum per person, no "≈"', () => {
    mountMenu([high(300), high(520), high(240)]);

    dc('menu-ticket-nutrition').should('have.text', t('en', 'nutrition.menuPerPerson', { value: '1,060' })).and('not.contain.text', '≈');
  });

  it('one Medium course: "≈" and a screen-reader "approximately"', () => {
    mountMenu([high(300), medium(520), high(240)]);

    dc('menu-ticket-nutrition').should('contain.text', '≈').and('contain.text', t('en', 'nutrition.approximately')).and('contain.text', '1,060');
  });

  it('the sum is rounded to 10 kcal', () => {
    mountMenu([high(333), high(333), high(333)]);

    dc('menu-ticket-nutrition').should('contain.text', '1,000');
  });

  [
    ['one course has no value', [high(300), null, high(240)]],
    ['one course has no nutrition prop', [high(300), high(520), undefined]],
    ['two courses have values', [high(300), high(520)]],
    ['no course has a value', [null, null, null]],
  ].forEach(([name, nutritions]) => {
    it(`${String(name)}: no line, and no partial sum anywhere`, () => {
      mountMenu(nutritions as (CardNutrition | null | undefined)[]);

      dc('menu-ticket-nutrition').should('not.exist');
      dc('menu-ticket').should('not.contain.text', 'kcal');
    });
  });

  it('a course that is no longer listed breaks the total', () => {
    mountMenu([high(300), high(520), high(240)], 1);

    dc('menu-ticket-nutrition').should('not.exist');
  });
});
