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

/** A Pro yearly subscriber (fake provider, concluded two days ago, consent pre-ticked, confirmation sent). Needs Billing__CheckoutEnabled. */
export const E2E_SUBSCRIBER = {
  email: 'subscriber@e2e.fridgefork.test',
  password: 'E2e-Subscriber-Passw0rd!',
} as const;

export const E2E_USER_TWO = {
  email: 'user2@e2e.fridgefork.test',
  password: 'E2e-User2-Passw0rd!',
  displayName: 'E2E User Two',
} as const;

/** The two organizations of the e2e seed (the registry id is the official company ID the SuperAdmin typed). */
export const E2E_COMPANY = { name: 'E2E Company', registryId: 'E2E-0001' } as const;
export const E2E_OTHER_COMPANY = { name: 'E2E Other Co', registryId: 'E2E-0002' } as const;

/**
 * The company admin of "E2E Company": Premium limits plus the CompanyAdmin role, no 2FA (signs in with the password only).
 * The seed accepts the current legal documents for it, like for every seeded account.
 */
export const E2E_COMPANY_ADMIN = {
  email: 'companyadmin@e2e.fridgefork.test',
  password: 'E2e-CompanyAdmin-Passw0rd!',
} as const;

/**
 * A Pro member of "E2E Company". Its active main fridge holds egg, tomato and cucumber; the extra fridge "Restaurant 2"
 * (not active) holds potato, onion and sirene.
 */
export const E2E_COMPANY_USER = {
  email: 'companyuser@e2e.fridgefork.test',
  password: 'E2e-CompanyUser-Passw0rd!',
  extraFridgeName: 'Restaurant 2',
  mainFridge: ['egg', 'tomato', 'cucumber'],
  extraFridge: ['potato', 'onion', 'sirene'],
} as const satisfies { email: string; password: string; extraFridgeName: string; mainFridge: readonly ProductKey[]; extraFridge: readonly ProductKey[] };

/** A free account of "E2E Other Co": the outsider who must never see "E2E Company" data. */
export const E2E_OTHER_CO_USER = {
  email: 'otherco@e2e.fridgefork.test',
  password: 'E2e-OtherCo-Passw0rd!',
} as const;

/** The company admin of the seeded Business organization "E2E Business Kitchens" (3 paid kitchens, active far ahead); no 2FA. */
export const E2E_BUSINESS_ADMIN = {
  email: 'businessadmin@e2e.fridgefork.test',
  password: 'E2e-BusinessAdmin-Passw0rd!',
} as const;

/** A plain member of the seeded Business organization: the organization's plan lifts its limits. */
export const E2E_KITCHEN1 = {
  email: 'kitchen1@e2e.fridgefork.test',
  password: 'E2e-Kitchen1-Passw0rd!',
} as const;

/** An account whose price region is Bulgaria (the seed sets it directly). */
export const E2E_BG_USER = {
  email: 'bguser@e2e.fridgefork.test',
  password: 'E2e-BgUser-Passw0rd!',
} as const;
