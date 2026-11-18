// Names of the products seeded by `FridgeFork.Importer seed --profile e2e` (src/FridgeFork.Importer/Seeding/E2eSeedData.cs),
// as the API returns them per language. The seed is the contract: ~40 original test recipes, 40 products.
import type { Lang } from './i18n';

export type ProductKey =
  | 'egg'
  | 'tomato'
  | 'cucumber'
  | 'potato'
  | 'onion'
  | 'sirene'
  | 'milk'
  | 'rice'
  | 'chicken'
  | 'salmon'
  | 'olive-oil'
  | 'salt'
  | 'sunflower-oil'
  | 'black-pepper';

/** Display name per language, and a prefix that finds exactly this product in the autocomplete. */
export const PRODUCTS: Record<ProductKey, Record<Lang, string>> = {
  // Pantry staples (seeded with IsPantryStaple): they count as missing for "add missing" when the fridge lacks them.
  'olive-oil': { bg: 'Зехтин', en: 'Olive oil', fi: 'Oliiviöljy' },
  salt: { bg: 'Сол', en: 'Salt', fi: 'Suola' },
  'sunflower-oil': { bg: 'Слънчогледово олио', en: 'Sunflower oil', fi: 'Auringonkukkaöljy' },
  'black-pepper': { bg: 'Черен пипер', en: 'Black pepper', fi: 'Mustapippuri' },
  egg: { bg: 'Яйца', en: 'Egg', fi: 'Kananmuna' },
  tomato: { bg: 'Домати', en: 'Tomato', fi: 'Tomaatti' },
  cucumber: { bg: 'Краставици', en: 'Cucumber', fi: 'Kurkku' },
  potato: { bg: 'Картофи', en: 'Potato', fi: 'Peruna' },
  onion: { bg: 'Лук', en: 'Onion', fi: 'Sipuli' },
  sirene: { bg: 'Сирене', en: 'White brine cheese', fi: 'Valkoinen suolaliemijuusto' },
  milk: { bg: 'Мляко', en: 'Milk', fi: 'Maito' },
  rice: { bg: 'Ориз', en: 'Rice', fi: 'Riisi' },
  chicken: { bg: 'Пилешки гърди', en: 'Chicken breast', fi: 'Broilerin rintafilee' },
  salmon: { bg: 'Сьомга', en: 'Salmon', fi: 'Lohi' },
};

/**
 * The reference fridge of the seed: with these six products (and the pantry staples) the catalogue always yields three
 * recipes and a Bulgarian three-course menu. Adding milk makes seven.
 */
export const SIX_PRODUCTS: readonly ProductKey[] = ['egg', 'tomato', 'cucumber', 'potato', 'onion', 'sirene'];

export const THREE_PRODUCTS: readonly ProductKey[] = ['egg', 'potato', 'sirene'];

/** The seeded Bulgarian recipe that needs potato + egg + sirene (+ onion, staples): used for the recipe page specs. */
export const POTATO_EGG_RECIPE = {
  slug: 'potatoes-eggs-cheese',
  // Base servings 3: 500 g potato, 3 eggs, 100 g sirene, 1 onion.
  baseServings: 3,
  titles: { bg: 'Картофи с яйца и сирене', en: 'Potatoes with eggs and cheese', fi: 'Perunat, munat ja juusto' } satisfies Record<Lang, string>,
} as const;

/** The accounts created by the e2e seed (src/FridgeFork.Importer/Seeding/E2eSeeder.cs): public test values, no secrets. */
export const E2E_ADMIN = {
  email: 'admin@e2e.fridgefork.test',
  password: 'E2e-Admin-Passw0rd!',
  totpKey: 'FRIDGEFORKE2ETESTKEY234567ABCDEF',
} as const;

/** The e2e SuperAdmin (roles SuperAdmin + Admin, 2FA enabled): the only role that manages users. */
export const E2E_SUPER_ADMIN = {
  email: 'superadmin@e2e.fridgefork.test',
  password: 'E2e-SuperAdmin-Passw0rd!',
  displayName: 'E2E Super Admin',
  totpKey: 'FRIDGEFORKE2ESUPERKEY234567ABCDE',
} as const;

export const E2E_USER = {
  email: 'user@e2e.fridgefork.test',
  password: 'E2e-User-Passw0rd!',
} as const;

/** A second ordinary user (display name "E2E User Two"): the "another user" in ownership checks and the daily-limit burn. */
/** A Pro account (no expiry, no 2FA), seeded with the E2E set. Saved recipes and menus: 3 each. */
export const E2E_PRO = {
  email: 'pro@e2e.fridgefork.test',
  password: 'E2e-Pro-Passw0rd!',
} as const;

/** A Premium account (no expiry, no 2FA), seeded with the E2E set. No spin limit, 99 saves. */
export const E2E_PREMIUM = {
  email: 'premium@e2e.fridgefork.test',
  password: 'E2e-Premium-Passw0rd!',
} as const;

export const E2E_USER_TWO = {
  email: 'user2@e2e.fridgefork.test',
  password: 'E2e-User2-Passw0rd!',
  displayName: 'E2E User Two',
} as const;
