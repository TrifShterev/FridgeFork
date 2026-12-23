# Nutrition review for flagged recipes: plan

Status: **built 2026-12-23 (R1-R5), approved with the recommended answers to Q1-Q3.** After the recalculation, 231 recipes are flagged (High 9, Medium 122, Low 100), as forecast in section 3.1. The list shows public recipes only. Next: the Admin works through the list, then the decisions are exported and committed.
Closes the gap left by M7 in `docs/nutrition-plan.md` ("Plausibility queue"), which was never built.

## 1. The problem

A plausibility rule can flag a recipe (`RecipeNutrition.NeedsReview`). Its nutrition is then hidden from the public. Today:

- No admin screen lists flagged recipes. `/admin/nutrition` lists products only.
- The flag shows only on the recipe's own edit page, without the reason.
- An Admin can hide values, but cannot accept them. The flag clears only when a recalculation no longer triggers a rule.

## 2. What is flagged now (dev database, calculator version 4)

689 recipes, all public catalogue recipes.

| Reason | High | Medium | Low | Total |
|---|---:|---:|---:|---:|
| One ingredient gives more than 80 % of the energy | 29 | 250 | 264 | 543 |
| Energy per serving below 15 or above 2,500 kcal | 4 | 75 | 54 | 133 |
| Both | 1 | 7 | 5 | 13 |
| **Total** | **34** | **332** | **323** | **689** |

**One dominant ingredient (543).** In the roughly 60 High/Medium samples I looked at, most were normal food: vinaigrettes, vegetables roasted
in oil, jam, lemonade, plain rice. Olive oil (188), butter (66), sugar (58) and sunflower oil (44) are the most common causes among the 556 recipes this rule fires on.

**Energy per serving (146, "Both" included).** Many of these look like real data errors:

- 97 are above 2,500 kcal, and 55 of those have 1 serving (a whole loaf or cake counted as one portion).
- 49 are below 15 kcal. Some are right (spice rubs, flavoured salt). Others have a wrong amount: "Barbecue Roasted Chicken"
  counts 1 g of chicken, "The Simplest Roast Turkey" 6 g of turkey.

## 3. Proposal

### 3.1 Relax the dominant-ingredient rule first

Do not flag a dominant ingredient when the recipe has **500 kcal per serving or less**. The energy-per-serving rule stays as it is.

| | Flagged now | Flagged after |
|---|---:|---:|
| High and Medium | 366 | 131 |
| Low | 323 | 100 |
| **Total** | **689** | **231** |

- 458 recipes become visible without anyone reviewing them. The pappadams (235 kcal per serving) are one of them.
- Risk: a wrong amount in a recipe that stays under 500 kcal is no longer caught by this rule.
- This is a calculation rule, so `NutritionCalculator.Version` becomes 5 and all recipes are recalculated. Nutrition values do not change.

### 3.2 Accept

- **Accept** makes a flagged recipe's values public. **Undo** hides them again. Both are audited (`nutrition.recipe-review`).
- An acceptance survives recalculation while the same reasons apply (or fewer) and energy per serving stays within 10 % of the
  accepted value. Otherwise the recipe is flagged again. A calculator version change alone never cancels it.
- Accept never changes a nutrition value, and it does not override Hide.
- Accept is refused (409) when the values changed after the Admin loaded them, or when the status is Unavailable.

### 3.3 The list

`/admin/nutrition` gets two tabs: **Products** (today's page) and **Recipes**.

- Each row: title, status, kcal per serving, servings, and the reason in words, for example "Olive oil gives 86 % of the energy"
  or "3,324 kcal per serving (1 serving)".
- Filters: status (High and Medium by default), reason, needs review / accepted, title search. 50 rows per page.
- Actions: **Accept**, **Edit recipe** (servings and amounts), **Open recipe**.
- The recipe edit page shows the same reason and the Accept / Undo button.
- Saving a corrected recipe already recalculates it, so it leaves the list by itself.

### 3.4 Carrying decisions to other databases

`export-nutrition-reviews` and `import-nutrition-reviews [--dry-run]` write and read `db/catalogue/nutrition-reviews.json`, keyed by
`ExternalId`, without reviewer ids. Without this, every accepted recipe would need review again in production.

## 4. Technical design

**Schema** (`RecipeNutrition`, one migration):

| Column | Type | Meaning |
|---|---|---|
| `ReviewRules` | tinyint flags | Rules that fired at the last calculation |
| `ReviewAcceptedAt`, `ReviewAcceptedBy` | datetime2, uniqueidentifier, null | Who accepted and when; the account eraser clears the id, as for `HiddenBy` |
| `ReviewAcceptedRules` | tinyint flags, null | Reasons that were accepted |
| `ReviewAcceptedKcalPerServing` | decimal(9,3), null | Energy per serving that was accepted |

`NeedsReview` becomes "a rule fired **and** no valid acceptance". Every public reader (recipe page, cards, JSON-LD) already uses
`NeedsReview`, so none of them changes.

**API** (Admin and above):

- `GET /api/v1/admin/nutrition/recipes?status=&reason=&review=&q=&page=`. The dominant ingredient is worked out live for the rows
  on the page only.
- `PUT /api/v1/admin/nutrition/recipes/{id}/review`, body `{ "accepted": true, "calculatedAt": "…" }`. Updates the in-memory
  catalogue, so cards follow at once.
- `GET /api/v1/admin/nutrition/recipes/{id}` also returns the reasons and the acceptance.

No new packages, no AI calls, no change to AI models or settings.

## 5. Phases

Branch: `feature/nutrition-recipe-review`.

| Phase | Owner | Work | Done when |
|---|---|---|---|
| R1 | application-api, then domain-data | Rule change and version 5; acceptance rules in Application; columns, migration (dev and E2E), stores, eraser | Builds; the recalculated dev database shows about 131 High/Medium flagged |
| R2 | application-api | Endpoints, validators, audit, `openapi/v1.json` | Contract regenerated without drift |
| R3 | frontend | Recipes tab, reason texts, Accept / Undo in both places, bg/en/fi | Lint and typecheck pass |
| R4 | domain-data | Export and import verbs | A dry-run import of a fresh export changes nothing |
| R5 | qa-test | Tests for the rule limits (500 / 501 kcal), keeping and dropping an acceptance, roles, audit, stale accept, list filters, the tab, and one E2E run | All touched tests pass |

After R5 you work through the list, then the decisions are exported and committed.

## 6. Not included

- Bulk accept. The remaining list is where real errors are, so each recipe should be looked at.
- Correcting the wrong servings and amounts automatically. The list makes them easy to find and fix by hand.
- Any change to the energy-per-serving limits.

## 7. Decisions

| # | Question | Recommendation |
|---|---|---|
| Q1 | Relax the dominant-ingredient rule at 500 kcal per serving? | Yes. Without it you review 366 High/Medium recipes instead of 131. |
| Q2 | When does an acceptance lapse? | A new reason, or more than 10 % change in energy per serving |
| Q3 | Show Low recipes in the list by default? | No, only through the filter |
