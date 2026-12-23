# Estimated final weight for "per 100 g" (nutrition plan, round E)

Status: **F1–F9 approved as recommended on 2026-12-22.** Branch `feature/nutrition-final-weight` (from `feature/nutrition`).

## 1. Problem

The recipe nutrition panel has a "Per 100 g" view. It needs the weight of the finished dish. Today only `Recipes.FinalWeightGrams` (typed in by an admin or the recipe author) provides it, and no recipe has one, so the button is off everywhere.

We know the raw weight of every counted ingredient, but cooking changes that weight:
- meat loses water and fat;
- vegetables lose water;
- wine and stock reduce;
- pasta, rice and pulses take up water.

Example, Baked Boneless Pork Neck (41354):

| Basis | Weight | Per 100 g |
|---|---|---|
| Raw ingredients | 1,461 g | 207 kcal |
| Plausible cooked dish | about 1,050–1,100 g | about 275–290 kcal |

Using the raw weight would understate the cooked dish by about 30%.

## 2. Approach

The standard method in food-composition practice is the EuroFIR recipe guideline's "recipe method", which the FAO also recommends:

> yield factor (YF) = total cooked weight / total weight of raw ingredients

When no cooking test exists, a factor from the literature for a similar food may be used. We follow that.

> **Revision 2 (2026-12-22, after reading the source, awaiting approval).** Bognár's tables don't fit the method first approved in F2: one factor per dish type, plus water uptake on top. Two reasons:
> - Bognár measures every factor on the ready-to-cook ingredients **without** the water used for boiling or stewing and without the frying fat. Bognár calls including that water "not advisable", because recipe water amounts are inaccurate.
> - Most of the factors are per **ingredient and cooking method**. Only baked goods and a few dishes have a factor for the whole dish.
>
> §2.1–§2.3 now follow the source: the ingredient method for cooked dishes, a dish factor for baked goods, and no estimate for soups and stews. The original text is in git history. Decisions F2 and F4 are revised below.

**Estimated final weight** is computed in one of two ways:
- **Ingredient method:** the sum, over every line, of the line's raw grams × the yield factor for its food group and the dish's cooking method (§2.2). Cooking water and stock are left out (§2.1).
- **Dish method:** for baked goods and the few dishes the source covers as a whole dish, all ingredient grams × the dish factor (§2.3).

- The estimate is used only when no entered final weight exists. An entered weight always wins.
- Per 100 g from an estimate is labelled "estimated" (≈) in the panel, and its hint explains it.
- The recipe's quality stays as it is: per serving and per recipe are unchanged. Only the per 100 g view is added.
- Everything is deterministic .NET.
  - AI may only label a recipe's dish type (§2.4), the same kind of help it gives today for matching and servings.
  - AI never supplies a yield factor or a weight.

### 2.1 What counts as raw weight

- **Counted:** every counted line, in grams.
- **Left out in cooked dishes:** water, stock and wine used as the cooking liquid, as Bognár does. The dry starches' factors (rice ×2.94, pasta ×2.10, dry beans ×2.50) already include the water they absorb, measured without the cooking water.
- **Counted in dough dishes and no-cook dishes:** water, milk and other liquids. In a dough or batter they're an ingredient, and Bognár's bread and cake factors are measured on the dough. In a no-cook dish, nothing evaporates.
- **Frying oil:** counted at the amount calculator v3 already uses (25 ml per serving), with factor 1.0. Bognár measures frying fat uptake separately, and v3's cap already stands in for that.

### 2.2 Ingredient factors (cooked dishes)

The factors live in a committed table, `db/catalogue/cooking-yields.json`.
- Every row names its Bognár table, the row it was copied from, and the number of measurements (n).
- I copied the values by hand from the PDF.
- Where Bognár has no row for a food group and method, the table uses the closest method in the same table and marks the row "nearest".

**Source:** Bognár A. (2002), *Tables on weight yield of food and retention factors of food constituents for the calculation of nutrient composition of cooked foods (dishes)*, BFE-R--02-03, Karlsruhe, Part 1, Tables 1–32 ([KIT repository](https://publikationen.bibliothek.kit.edu/9642002/1928)).

The USDA meat-yield table (F1) isn't needed: Bognár covers the same meat cuts and methods with more measurements.

**Food groups and cooking methods:**

| Group | Boil | Steam | Stew / braise | Pan-fry | Oven | Grill | Deep-fry |
|---|---|---|---|---|---|---|---|
| Red meat (pork, beef, veal, lamb, game) | 0.65 | – | 0.70 | 0.68 | 0.72 | 0.72 | 0.70 |
| Poultry | 0.70 | – | 0.70¹ | 0.80 | 0.75 | 0.75 | 0.69 |
| Minced meat (patties, meatballs, kebapche) | 0.87 | – | 0.87¹ | 0.81 | 0.79 | 0.81¹ | 0.77 |
| Processed meat (sausage, bacon) | 0.80 | – | 0.80¹ | 0.80 | 0.84 | 0.80 | 0.86 |
| Offal (liver, kidney, tongue) | 0.80 | – | 0.77 | 0.82 | 0.82¹ | 0.82¹ | 0.82¹ |
| Fish and seafood | 0.77 | 0.80 | 0.80 | 0.80 | 0.80¹ | 0.80 | 0.80 |
| Eggs | 0.90 | – | – | 0.91 | 0.95¹ | – | – |
| Vegetables (root, leafy, onion, cabbage) | 0.95 | 0.90 | 0.97 | 0.83 | 0.83¹ | 0.83¹ | – |
| Fruit vegetables (pepper, tomato, eggplant, zucchini) | 1.06¹ | – | 0.76 | 0.76¹ | 0.76¹ | 0.76¹ | – |
| Potatoes | 1.00 | 0.98 | 1.05 | 0.77 | 0.77¹ | 0.68 | 0.54 |
| Mushrooms | 0.82¹ | – | 0.82 | 0.82¹ | 0.82¹ | 0.82¹ | – |

¹ nearest method in the same Bognár table.

**Dry starches, any cooking method:**

| Starch | Factor |
|---|---|
| Rice | 2.94 |
| Pasta, egg-free | 2.10 |
| Egg noodles | 2.60 |
| Dry beans | 2.50 |
| Dry lentils | 2.73 |
| Dry peas | 2.45 |
| Barley | 2.50 |
| Buckwheat | 3.60 |
| Millet | 2.40 |
| Quinoa | 3.42 |
| Oats | 4.10 |
| Bulgur and couscous | 1.78¹ (whole wheat) |

Cooked fruit is 0.88. Everything that doesn't lose water is 1.00: oils, sugar, flour, cheese, nuts, spices, ready sauces and canned food.

### 2.3 Dish factors (baked goods and whole dishes)

| Dish type | Factor | Bognár row |
|---|---|---|
| Bread | 0.90 | T31 wheat bread |
| Cake, muffins, sponge | 0.90 | T31 short cake |
| Yeast cake, kozunak | 0.88 | T31 yeast dough cake |
| Biscuits, cookies | 0.80 | T31 short crust |
| Flaky pastry | 0.72 | T31 flaky paste |
| Filled pastry, banitsa | 0.87¹ | T31 cheese cake |
| Tart, pie | 0.86 | T31 apple tart |
| Baked cheesecake | 0.87 | T31 cheese cake |
| Pizza | 0.86 | T31 Pizza Margherita |
| Pancakes, crêpes | 0.89 | T2 pancake |
| Waffles | 0.79 | T31 waffle |
| Doughnuts | 0.74 | T31 doughnut |
| Stuffed peppers, stuffed vegetables | 0.79 | T22 paprika, filled |
| Sarma, stuffed leaves | 0.96 | T22 stuffed cabbage leaf |
| Milk pudding, custard | 0.95 | T1 vanilla blancmange |
| Rice pudding | 0.91 | T29 rice pudding |
| Semolina pudding | 0.88 | T30 semolina pudding |
| Jam | 0.85 | T25 pome fruit jam 1:1 |
| No-cook (salad, dip, drink, chilled dessert) | 1.00 | no cooking |

### 2.3a No estimate for soups, stews and sauces (v1)

In these dishes, the cooking liquid stays in the dish. Bognár's soup and stew factors are measured without the water, so they say nothing about how much of a recipe's own water evaporates. Bognár calls that loss "non-predictable".

These dish types get no estimate in v1, and per 100 g stays off for them. An entered final weight still turns it on.

### Worked check: Baked Boneless Pork Neck (41354), oven

| Line | Calculation | Cooked weight |
|---|---|---|
| Pork neck | 720 × 0.72 | 518 g |
| Mushrooms | 200 × 0.82 | 164 g |
| Onion | 220 × 0.83 | 183 g |
| Carrot | 65 × 0.83 | 54 g |
| Oil | 54 × 1.00 | 54 g |
| Cheese | 100 × 1.00 | 100 g |
| Pepper | 0.8 × 1.00 | 1 g |
| White wine | left out as cooking liquid | – |
| **Total** | | **1,074 g** |

That gives 3,028 kcal ÷ 10.74 = **282 kcal per 100 g**.

### 2.4 Choosing the dish type

Revision 2 has three kinds of dish type:
- **Cooking methods for the ingredient method:** boil (drained), steam, braise without sauce, pan-fry, oven, grill, deep-fry.
- **The dish types in §2.3.**
- **Liquid dishes that get no estimate:** soup, stew, sauce.

1. **Rules first, deterministic:**
   - the recipe's course (`Drink` → no-cook);
   - its source category (Салати, Крем супи, Печена риба, Торти, ...);
   - keywords in the steps, in Bulgarian and English: печ, фурна, bake, roast → baked; пърж, fry → fried; вари, boil, simmer, супа, soup → boiled or soup; скара, grill → grilled; no cooking word → no-cook.

   When there's a conflict, the step with the longest cooking time wins.
2. **AI fallback:** recipes the rules can't settle get a label from the fixed list in §2.2. This is a cheap synchronous model through `IAiRouteProvider`, batched and resumable like `verify-servings`, with its confidence stored.
3. **Admin override:** the dish type is shown in the admin recipe nutrition section and can be changed, with an audit log entry.

### 2.5 When there is no estimate

- The recipe's nutrition status is Low or Unavailable, because then not all lines are counted and the raw weight is incomplete.
- The dish is a soup, stew, braise with sauce or sauce (§2.3a).
- In a dough or no-cook dish, a water or liquid line has no amount ("water as needed").
- A no-cook dish with a dry grain, pasta, pulse or meal line (it is boiled or soaked first, so ×1.00 is wrong).
- A cooked dish of the ingredient method (boil to deep-fry) with a counted Meal line (cornmeal, polenta, semolina, grits) and any water or other cooking-liquid line, whether or not that line has an amount. This is a porridge such as kachamak: the meal absorbs the cooking water, which the ingredient method leaves out (kachamak came out at 303 kcal per 100 g against about 240 real). Dish-method types (bread, cakes, puddings and so on) are not affected, because their dish factor already covers the whole dough or batter, liquids included.
- A counted line's product has no yield group (§2.6).
- The dish type is unresolved, or the AI label has low confidence.
- The result is implausible: an estimated weight outside 0.4–3.0 of the raw weight (rice and pasta dishes legitimately exceed 2), or 900 kcal per 100 g or more (900 is essentially pure fat).

The Meal group has no row in `cooking-yields.json`: in every other case it factors exactly like NoChange (1.00), so coatings, doughs and polenta baked without added liquid keep their weight.

**E4 review fixes.** Besides the Meal group, the porridge rule and the ≥ 900 limit above, 11 "nearest" rows were added to `cooking-yields.json` for (group, method) pairs Bognár does not measure, each copied from the closest measured method of the same group:

| Added row | Copied from |
|---|---|
| Eggs / Braise, Eggs / Steam | Eggs / Boil 0.90 |
| Eggs / Grill, Eggs / DeepFry | Eggs / PanFry 0.91 |
| Vegetables / DeepFry | Vegetables / PanFry 0.83 |
| FruitVegetables / Steam | FruitVegetables / Boil 1.06 |
| FruitVegetables / DeepFry | FruitVegetables / Braise 0.76 |
| ProcessedMeat / Steam | ProcessedMeat / Boil 0.80 |
| RedMeat / Steam | RedMeat / Boil 0.65 |
| Mushrooms / DeepFry | Mushrooms / Braise 0.82 |
| Poultry / Steam | Poultry / Boil 0.70 |

On the dev catalogue, about 13,700 of the 27,038 recipes (High + Medium) are candidates. Soups and stews come off that, and E2 will report the real count.

### 2.6 Product yield groups (new in revision 2)

The ingredient method needs each product's yield group from §2.2. Products get one in this order:
1. **Rules first:** the product's category (MeatAndFish, Vegetables, DairyAndEggs, Pantry), the matched food's source group (the Fineli, NCPHA and USDA food classes), and name keywords (кайма/mince → minced meat, ориз/rice → rice, and so on). The meat lists built for the per-serving portions (fresh meat, processed meat, stock parts, fish) are reused.
2. **AI fallback:** the rest get a group label from the fixed list, with confidence, like the dish types.
3. **Admin review:** admins can change the group on the Nutrition review page.

A product with no group keeps its recipes from getting an estimate.

## 3. Changes by owner

| Owner | Change |
|---|---|
| domain-data | `Recipe.DishType`, `DishTypeSource` (Rule / Ai / Admin) and `DishTypeConfidence`; `ProductNutritionProfile.YieldGroup` and its source; migration; the reader passes the dish type, the yield groups and the liquid lines; `db/catalogue/cooking-yields.json` and its loader; the yield groups carried in `nutrition-mappings.json`; importer verbs `classify-dish-types [--ai] [--dry-run]` and `classify-yield-groups [--ai] [--dry-run]` |
| ai-integration | Prompts and strict JSON schemas for dish type and yield group (fixed enums, confidence), and their fakes |
| application-api | Calculator version 4: `EstimatedFinalWeightGrams`, `Per100GSource` (Entered / Estimated); the ingredient and dish methods (§2.1–§2.6); `NutritionInputHash` covers the dish type, the yield groups and the table, so a change to any of them marks results stale; DTO fields; admin endpoints to set the dish type and the yield group; `openapi/v1.json` |
| frontend | "Per 100 g" enabled with the ≈ "estimated" label and hint; dish type in the admin recipe nutrition section and yield group on the Nutrition review page, both editable; i18n bg/en/fi |
| qa-test | Unit tests for the yield rules and exclusions; reader and migration integration tests; component tests for the estimated label; one E2E check on a seeded recipe |

## 4. Phases and gates

| Phase | Work | Gate |
|---|---|---|
| E1 | Yield table copied from Bognár (done: §2.2–§2.3, `cooking-yields.json`); pure calculator rules with tests | Revision 2 approved; tests green; factors spot-checked by you |
| E2 | Schema; dish types and product yield groups by rules, then AI fallback (fake first, then a paid run only with your yes) | At least 80% of High/Medium recipes typed by rules; at least 90% of the products they use grouped; samples of 50 AI labels reviewed |
| E3 | API, admin override, panel label | Component and touched integration tests green |
| E4 | `calc-nutrition --all`, review a sample of 30 estimates across dish types, export, commit | Your review of the sample |

## 5. Decisions for approval

| # | Decision | Recommendation |
|---|---|---|
| F1 | Yield sources | Bognár (2002) primary, USDA cooking yields for meat cuts, EuroFIR for the method. Values transcribed by hand and checked, never AI |
| F2 | Method | One yield factor per dish type (recipe level), plus water uptake for dry starches (ingredient level) |
| F3 | Dish-type detection | Rules first, AI fallback for the rest (labels only, paid run only after your yes), admin override |
| F4 | Which recipes get an estimate | High and Medium only, with the exclusions in §2.5 |
| F5 | Display | Per 100 g shown with ≈ and "estimated" and a hint; an entered final weight always wins; per serving and quality unchanged |
| F6 | Where the factors live | Committed `db/catalogue/cooking-yields.json` with a source per row; no admin editing of factors in this round |
| F7 | Admin override of the dish type | Yes, in the admin recipe nutrition section, audited |
| F8 | User recipes | Same rules; the author's entered final weight wins |
| F9 | Calculator version | 4 (all recipes recalculated once) |

**Revision 2, awaiting approval:**

| # | Decision | Recommendation |
|---|---|---|
| F1′ | Yield sources | Bognár (2002) only, Part 1, Tables 1–32. USDA is dropped because Bognár covers the same meat cuts with more measurements. Rows without a matching method use the closest method in the same table and are marked "nearest" |
| F2′ | Method | Ingredient method for cooked dishes (§2.2), with cooking water left out as Bognár does. Dish method for baked goods and the few whole dishes Bognár covers (§2.3) |
| F4′ | Which recipes get an estimate | As F4, and also no estimate for soups, stews, braises with sauce, and sauces (§2.3a) |
| F10 | Product yield groups | Rules first, AI fallback (labels only, paid run only after your yes), editable on the Nutrition review page (§2.6) |
