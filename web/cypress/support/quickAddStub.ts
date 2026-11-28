/// <reference types="cypress" />
// A fixed answer for the category queries behind the quick-add chips (GET /api/v1/products?category=...&limit=12). The real
// answer is ordered by usage counts that other specs change (every add bumps a product), so a visual baseline of the chips would
// drift with the run order. Search-by-text requests are not touched. Owner: qa-test.

type Category = 'dairyAndEggs' | 'vegetables' | 'meatAndFish' | 'pantry';

const NAMES: Record<Category, readonly string[]> = {
  dairyAndEggs: ['Egg', 'Milk', 'Butter', 'Yogurt', 'Cheese'],
  vegetables: ['Potato', 'Tomato', 'Onion', 'Carrot', 'Cucumber'],
  meatAndFish: ['Chicken', 'Minced meat', 'Pork', 'Bacon', 'Tuna'],
  pantry: ['Flour', 'Rice', 'Pasta', 'Sugar', 'Honey'],
};

const CATEGORIES = Object.keys(NAMES) as Category[];

/** Stable, valid GUIDs per category and position (the fridge keys chips by id). */
function idOf(category: Category, index: number): string {
  const c = CATEGORIES.indexOf(category) + 1;
  return `00000000-0000-4000-8000-0000000${c}0${String(index + 1).padStart(3, '0')}`.slice(0, 36);
}

/** Stubs the quick-add category queries with the fixed lists above (four categories, five products each). */
export function stubQuickAddProducts(): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/products' }, (req) => {
    const category = new URL(req.url).searchParams.get('category') as Category | null;
    if (category === null || !(category in NAMES)) {
      req.continue();
      return;
    }
    req.reply({
      statusCode: 200,
      body: {
        items: NAMES[category].map((name, index) => ({
          id: idOf(category, index),
          name,
          category,
          isPantryStaple: false,
          matchedSynonym: null,
        })),
      },
    });
  }).as('quickAddProducts');
}
