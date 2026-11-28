/// <reference types="cypress" />
// My Kitchen planner, one day (features/kitchen/planner/DayBlock): a planned menu lists its courses, each course that is still
// in the catalogue is a link to its recipe page (/:lang/recipes/<slug>), and a course whose recipe is gone reads as a dish
// that is no longer available. The planner data is a fixture; no network is involved.
import { createElement } from 'react';
import { Course } from '../../src/api/generated/model/course';
import { KitchenMenuKind } from '../../src/api/generated/model/kitchenMenuKind';
import type { MealPlanEntryDto } from '../../src/api/generated/model/mealPlanEntryDto';
import { KitchenTargetKind } from '../../src/api/generated/model/kitchenTargetKind';
import { Language } from '../../src/api/generated/model/language';
import { MealSlot } from '../../src/api/generated/model/mealSlot';
import { Origin } from '../../src/api/generated/model/origin';
import type { RecipeCardDto } from '../../src/api/generated/model/recipeCardDto';
import { DayBlock } from '../../src/features/kitchen/planner/DayBlock';
import { dc } from '../support/dc';
import { t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const DAY = '2026-11-18';

function card(slug: string, title: string, course: Course): RecipeCardDto {
  return {
    recipeId: `r-${slug}`,
    slug,
    title,
    language: Language.en,
    origin: Origin.catalogue,
    course,
    cuisine: null,
    minutes: 30,
    difficulty: null,
    coverage: 0,
    requiredCount: 0,
    matchedCount: 0,
    usedProductIds: [],
    missing: [],
    diets: [],
    commentCount: 0,
  };
}

/** A custom menu of a starter that is still listed and a main whose recipe is gone (recipe: null). */
function menuEntry(): MealPlanEntryDto {
  const starter = card('tomato-soup', 'Tomato soup', Course.starter);
  const menu = {
    id: 'm-week',
    kind: KitchenMenuKind.custom,
    name: 'Weeknight menu',
    theme: null,
    items: [
      { course: Course.starter, recipeId: starter.recipeId, recipe: starter },
      { course: Course.main, recipeId: 'r-gone', recipe: null },
    ],
    totalMinutes: 30,
    isComplete: false,
    createdAt: '2026-11-01T12:00:00Z',
    updatedAt: '2026-11-01T12:00:00Z',
    missing: [],
  };
  return {
    id: 'e-dinner',
    date: DAY,
    slot: MealSlot.dinner,
    position: 0,
    servings: null,
    target: { kind: KitchenTargetKind.customMenu, id: menu.id, isAvailable: true, recipe: null, menu },
    createdAt: '2026-11-01T12:00:00Z',
  };
}

function mountDay(lang: Lang, entries: MealPlanEntryDto[]) {
  mountApp(
    lang,
    createElement(DayBlock, {
      date: DAY,
      entries,
      locked: false,
      today: false,
      showHead: true,
      removingId: null,
      onOpenDay: () => undefined,
      onAdd: () => undefined,
      onMove: () => undefined,
      onRemove: () => undefined,
    }),
  );
}

describe('My Kitchen planner: the courses of a planned menu', () => {
  it('lists every course; a course with a listed recipe links to that recipe page', () => {
    mountDay('en', [menuEntry()]);

    dc('kitchen-planner-menu-courses').should('be.visible').find('li').should('have.length', 2);
    dc('kitchen-planner-menu-recipe')
      .should('have.length', 1)
      .and('have.attr', 'href', '/en/recipes/tomato-soup')
      .and('have.text', 'Tomato soup');
  });

  it('a course whose recipe is gone reads as no longer available, not as a link', () => {
    mountDay('en', [menuEntry()]);

    dc('kitchen-planner-menu-unavailable').should('be.visible').and('have.text', t('en', 'dashboard.menuDishGone'));
    dc('kitchen-planner-menu-courses').find('a[href*="r-gone"]').should('not.exist');
  });

  it('the course links follow the UI language', () => {
    mountDay('fi', [menuEntry()]);

    dc('kitchen-planner-menu-recipe').should('have.attr', 'href', '/fi/recipes/tomato-soup');
    dc('kitchen-planner-menu-unavailable').should('have.text', t('fi', 'dashboard.menuDishGone'));
  });
});
