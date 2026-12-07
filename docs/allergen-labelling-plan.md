# Allergen labelling — analysis and implementation plan

<!-- Source of truth for the allergen-labelling round. Branch: feature/allergen-labelling (from main 59059a8). -->

> **Status:** approved 7 Dec 2026. The user approved decisions D1–D8 in §3 as recommended.
> - **Phase 0** code done 7 Dec 2026, not tested yet:
>   - `web/src/ui/DietAllergyNote` and the `diets.allergyNote` key, placed on the diets page, in `DietFilter` and on the recipe page.
>   - Lint and typecheck green.
>   - qa-test must still rerun the affected specs: `DietFilter`, `RecipeDiets`, `RecipeDietsVisual`, `diets`, `guest-recipe`, `ui-review-w12`.
> - **Phase 1 W1** done 7 Dec 2026:
>   - `Allergen`, `AllergenMasks`, `AllergenRules` and `RecipeAllergens` added; new `Product` fields.
>   - Migration `20261207_Allergens_Product` applied to `FridgeFork` and `FridgeFork_E2E`.
>   - The eraser clears `AllergensReviewedBy`.
>   - Build green, ArchitectureTests 54/54.
> - **Phase 1 W2–W6** code done 7 Dec 2026:
>   - **W2 (ai-integration):** `IProductAllergenDrafter` + prompt, schema, validator and fake. Route `draft-product-allergens`. Missing AI routes are topped up through `IAiConfigStore.AddMissingRoutesAsync`.
>   - **W3 (domain-data):** importer verbs `draft-allergens`, `export-allergens` and `import-allergens`. Draft-note columns, migration `20261207_Allergens_DraftNote` (both DBs). E2E seed: `baked-apples` complete, `sweet-pancakes` and `apple-porridge` incomplete.
>   - **W4 (application-api + domain-data):** `GET /admin/allergens`, `GET /admin/allergens/codes`, `PUT /admin/products/{id}/allergens`. Audit action `products.allergens-reviewed`. The catalogue carries only Confirmed allergens.
>   - **W5 (frontend):** the `/admin/allergens` review page and the shared `allergens.*` i18n names.
>   - **W6 (qa-test):** 134 unit, 49 integration, 15 importer and 37 component tests, all green. qa-test found two defects, and both are fixed and re-tested.
> - **Open items:**
>   - Run the E2E specs at the end of the round: `admin-allergens`, `diets`, `guest-recipe` and `ui-review-w12`. `admin-allergens` confirms `e2e:oats`, so later specs should use `sweet-pancakes` as the incomplete recipe.
>   - Confirm `RecipeDietsVisual` in the container. Natively it differs by 1.6–3.1 %, which is judged to be font rendering.
>   - Native review of the BG/FI cereal and nut names, especially BG "Лимец" and "Хорасанска пшеница".
>   - Gate D2: an Admin confirms the top 1,000 products, after a real-AI `draft-allergens --top 1000` run, which makes paid calls. Then `export-allergens` to `db/catalogue/allergens.json`.
> - **Next:** Phase 2, the recipe-page block and the menu sheet. It is gated by D5 (a lawyer checks the Terms wording).
> **Claims:** **[V]** means verified in the code, the dev database or a source in §14. **[U]** means unverified or assumed.

---

## 1. Context

**Why now.**
- FridgeFork sells company accounts to restaurants, caterers and canteens (see the B2B blog round).
- In the EU, every food business must tell customers which of the **14 allergens** in Annex II of Regulation (EU) 1169/2011 a dish contains. This applies to food that is not pre-packed too [V: Ruokavirasto Q&A on MMMa 834/2014]. Restaurant software (JAMIX, CGI Aromi) covers this, and FridgeFork does not.
- The competitor research of 7 Dec 2026 named allergen labelling and recipe costing as the two gaps that matter most to food businesses.

**Diet labels are not allergen labels.**

| | Diet labels (today) | Allergen labelling (this plan) |
|---|---|---|
| Job | A search filter: "show me vegan recipes" | A safety statement: "this dish **contains** sesame and celery" |
| Shape | An exclusion filter | A positive list per dish and per menu |
| Coverage | 8 traits, 4 of which overlap the 14 allergens | The 14 EU allergens, naming the exact cereal and nut |
| Source | AI-suggested, used without review | Reviewed by a person; AI only drafts |
| Cost of a mistake | A disappointed user | An allergic reaction and legal liability |

**Safety bug in today's model.**
- `LactoseFree` excludes only the `Lactose` trait [V: `DietRules.cs`]. So lactose-free milk passes the filter, but it still contains milk protein.
- A user with a milk allergy who relies on that filter can be harmed.
- Phase 0 fixes this in the wording, not in the rules: the LactoseFree diet is right for lactose intolerance.

## 2. What the codebase has today (verified 7 Dec 2026)

| Area | Fact | Where |
|---|---|---|
| Product traits | `[Flags] ProductDietTraits`: Meat, Fish, Dairy, Lactose, Egg, Gluten, AnimalByproduct, HighCarb | `Domain/Catalogue/ProductDietTraits.cs` |
| Trait status | `Product.DietStatus` is a `ClassificationStatus`: Unclassified, Suggested (AI) or Confirmed (admin). The AI never overwrites Confirmed. | `Domain/Catalogue/Product.cs` |
| Diets | 7 diets. `DietRules.Compatible` ORs the traits of required products, and a diet fits only when every product is classified. | `Domain/Recipes/DietRules.cs` |
| Ingredients | Every `RecipeIngredient` has a `ProductId` (no free-text lines) and an `IsOptional` flag. So adding up allergens per recipe needs no text parsing. | `Domain/Recipes/RecipeIngredient.cs` |
| AI drafting | Importer verb `classify-diets`, AI feature `classify-product-diets` through `IAiRouteProvider`, and a fake in `FakeClassificationRules` | `Importer/Pipeline/DietStages.cs`, `Infrastructure/Ai/Fake/` |
| Review pattern to reuse | The shop-hint review: an AI draft, a paged admin review page `/admin/shop-hints`, `PUT /admin/products/{id}/...`, an AuditLog row, and moving data between databases with `export-`/`import-shop-hints` → `db/catalogue/shop-hints.json` keyed by `ExternalId` | `Api/Endpoints/AdminRetailerEndpoints.cs`, `Application/Admin/Retailers/` |
| Company | Organizations, CompanyAdmin, company fridges, menus, meal plan and shopping list; `/api/v1/company/*` | `Api/Endpoints/CompanyEndpoints.cs` |
| Dev catalogue | 8,214 products: 2,364 diet-Suggested, 5,850 Unclassified, **0 Confirmed**. 27,039 recipes. | dev DB, 7 Dec 2026 |

**How much review work there is (dev DB, products ranked by how many ingredient lines use them):**

| Top N products reviewed | Share of ingredient lines | Recipes whose **every** product is reviewed |
|---|---|---|
| 500 | 88.0 % | 11,015 (41 %) |
| 1,000 | 93.3 % | 16,015 (59 %) |
| 2,000 | 96.5 % | 20,510 (76 %) |

A recipe can say "contains …" only when **every** one of its products is reviewed. That is why recipe coverage is much lower than line coverage.

## 3. Decisions (approved 7 Dec 2026)

| # | Question | Decision |
|---|---|---|
| D1 | Who sees allergen info? | The "Contains" block on a recipe page is shown to **everyone**, because safety information shouldn't sit behind a paywall. The **menu allergen sheet** (print or share) is for **company accounts and Premium**, through the capability matrix. |
| D2 | How many products must be reviewed before the recipe-page block launches? | The **top 1,000 by usage**. That completes 59 % of recipes; the rest show "not checked yet". |
| D3 | An "avoid these allergens" search filter for consumers? | **Not in the first release.** Maybe later, and only on fully reviewed recipes, with a clear disclaimer. |
| D4 | Who reviews? | **Admin and above** for the global catalogue. A **CompanyAdmin** for their own company's overrides (§5.3) only. |
| D5 | Legal check | Have the Terms wording (§9) checked by a lawyer before Phase 2 goes live. |
| D6 | Name the exact cereal and nut? | **Yes**: Annex II requires it (e.g. "wheat", "hazelnut"). |
| D7 | Show recipes that are only partly reviewed? | Yes, as "Allergens not fully checked", with the unchecked ingredients listed. **Never** show "no allergens". |
| D8 | Bulgaria | Bulgaria falls under the same EU regulation, so the same model works. Only the labels are translated. |

## 4. Regulatory basis (what the model must express)

- **Annex II, the 14 allergens:**
  1. cereals containing gluten, naming the cereal: wheat (spelt, khorasan), rye, barley, oats
  2. crustaceans
  3. eggs
  4. fish
  5. peanuts
  6. soybeans
  7. milk (including lactose)
  8. nuts, naming the nut: almond, hazelnut, walnut, cashew, pecan, Brazil nut, pistachio, macadamia
  9. celery
  10. mustard
  11. sesame
  12. sulphur dioxide and sulphites above 10 mg/kg or 10 mg/l as SO₂
  13. lupin
  14. molluscs
- **Food that is not pre-packed (restaurants, canteens):** the name of the food and its allergens must be given [V]. "Gluten-free" and "lactose-free" claims are optional and **do not replace** the allergen declaration [V].
- Whether the information may be given **orally** or must be **in writing** in Finland: **[U]**. Check the Ruokavirasto *elintarviketieto-opas* before writing the help text.
- "May contain" (traces from cross-contact) is **voluntary** and depends on each kitchen. It cannot be known at catalogue level.
- The food business stays legally responsible. FridgeFork is a tool that helps it produce the information.

## 5. Design

### 5.1 Domain (domain-data)

- New `[Flags] enum Allergen : long` in `Domain/Catalogue/Allergen.cs`:
  - 14 category bits: `Gluten`, `Crustaceans`, `Eggs`, `Fish`, `Peanuts`, `Soy`, `Milk`, `Nuts`, `Celery`, `Mustard`, `Sesame`, `Sulphites`, `Lupin`, `Molluscs`.
  - Detail bits for gluten cereals: `Wheat`, `Rye`, `Barley`, `Oats`, `Spelt`, `Khorasan`.
  - Detail bits for nuts: `Almond`, `Hazelnut`, `Walnut`, `Cashew`, `Pecan`, `BrazilNut`, `Pistachio`, `Macadamia`.
- A pure `AllergenRules` class (next to `DietRules`):
  - `Normalize`: a detail bit sets its category bit (`Wheat` ⇒ `Gluten`).
  - `IsValid`: `Gluten` needs at least one cereal bit, and `Nuts` needs at least one nut bit.
  - `ForRecipe(...)` → `RecipeAllergens`:
    - `Contains`: the OR over **required** confirmed products.
    - `OptionalContains`: for each optional ingredient, its allergens ("if you add …").
    - `IsComplete`: true when every product, required or optional, is Confirmed.
    - `UncheckedProductIds`.
- `Product` gets new fields:
  - `Allergens` (long, default 0)
  - `AllergenStatus` (`ClassificationStatus`)
  - `AllergensReviewedAt`
  - `AllergensReviewedBy` (Guid?, no FK, cleared by the eraser like `CreatedBy`)
- `Product` gets new methods:
  - `SuggestAllergens(...)`: refused when Confirmed, same as the diet traits.
  - `ConfirmAllergens(allergens, by, at)`.
- **Diet traits stay as they are.** The two sets are kept separate on purpose: diets keep their own job, and Phase 1 does not touch the diet filter.
- Migration `Allergens_Product`. Apply it to `FridgeFork` and `FridgeFork_E2E`.

### 5.2 AI drafting, offline only (ai-integration + domain-data)

- New AI route feature `draft-product-allergens`: Classification → Fallback, with a batch path like `draft-shop-hints`. The seeder adds the route row.
- The prompt and strict JSON schema return allergen codes per product, plus a `confidence` (`high` | `low`) and a short `reason`. Both are shown only to the reviewer.
- The prompt asks what the **generic** product contains. Example: classic pesto ⇒ milk (from the cheese). Pine nuts are **not** on the Annex II list of nuts, and the prompt says so; a brand that uses cashews is a company override (§5.3).
- New importer verbs:
  - `draft-allergens [--top 1000] [--only-missing]`: writes **Suggested** only.
  - `export-allergens [--out db/catalogue/allergens.json]`: Confirmed rows only, keyed by `ExternalId`, committed like `shop-hints.json`.
  - `import-allergens [--in <path>] [--dry-run]`: never overwrites a Confirmed row that differs; reports it instead.
- **No user ever sees a Suggested value.** Only Confirmed values reach the API's public DTOs.

### 5.3 Company overrides (domain-data, Phase 3)

- A company may use a specific brand. Its pesto might contain cashews instead of pine nuts. So a company can set its own allergens for a product:
  - New table `OrganizationProductAllergens (OrganizationId, ProductId, Allergens, Note ≤ 200, UpdatedBy, UpdatedAt)`, PK `(OrganizationId, ProductId)`.
  - An override counts as **Confirmed for that company only**. So a company can finish its own menus without waiting for the global review.
- "May contain" per company:
  - New `OrganizationAllergenSettings (OrganizationId, MayContain long, Note ≤ 500)`: one kitchen-wide statement, e.g. "our kitchen handles nuts and sesame".
  - Printed on every sheet of that company.

### 5.4 Backend (application-api)

- **Catalogue reader:** `CatalogueProduct` gets `Allergens` and `IsAllergenConfirmed`. The in-memory `CatalogueIndex` holds them, so no DB query runs per request (rule 6).
- **Recipe detail:**
  - `RecipeDetailDto.Allergens`: `{ contains: string[], optional: [{ingredient, allergens[]}], complete: bool, uncheckedIngredients: string[] }`.
  - Codes are the enum names in camelCase; the frontend translates them.
  - Built with `AllergenRules.ForRecipe`.
- **Admin review** (Admin+, every write audited as `products.allergens-reviewed`):
  - `GET /admin/allergens?status=&q=&page=`: paged, sorted by usage, showing the AI draft, confidence and reason.
  - `PUT /admin/products/{id}/allergens`: `{ allergens: string[] }`, then `ConfirmAllergens`. The validator uses `AllergenRules.IsValid`.
  - Reload the catalogue after each write, or batch the reload, as the shop hints do.
- **Company** (CompanyAdmin, own organization only, audited):
  - `GET/PUT/DELETE /company/products/{productId}/allergens`: the override.
  - `GET/PUT /company/allergen-settings`: "may contain".
  - `GET /company/members/{userId}/menus/{menuId}/allergen-sheet` and `GET /me/menus/{menuId}/allergen-sheet`: per course and dish, "contains" + "may contain" + complete flags + unchecked ingredients. Company overrides are applied when the user belongs to a company.
- **Capability:** `allergenSheet` in `Capabilities.cs` (decision D1); `GET /me` exposes it.
- **OpenAPI:** regenerate `openapi/v1.json` in the same change.

### 5.5 Frontend (frontend)

- **Phase 0, disclaimer:**
  - On the diets page, the diet filter and the recipe page, add: "Diet filters are not for food allergies. Lactose-free can still contain milk protein."
  - All 3 languages.
- **Recipe page:** an "Allergens" block.
  - When complete: **Contains: Milk, Gluten (wheat), Celery**, then "If you add X: Y".
  - When incomplete: "Allergens not fully checked. Not yet checked: …"
  - Never a green "allergen-free" badge. With no allergens and complete, the text reads: "None of the 14 EU allergens in the listed ingredients."
  - Footnote: "Check the packaging of the products you use."
- **Admin page** `/admin/allergens`:
  - Same layout as `/admin/shop-hints`: a row per product with the name in BG, EN and FI, the AI draft as pre-ticked chips, the 14 categories with cereal and nut sub-chips, and an Approve button.
  - A "low confidence first" sort.
- **Menu allergen sheet:**
  - A print-friendly page (print CSS, A4), one table: dishes × 14 allergens, ● = contains, ? = not checked, and a "may contain" footer.
  - Share or copy as text. No PDF library in Phase 2; the browser prints to PDF.
- **Company pages:** a product override editor (search a product → tick allergens + note), "may contain" settings, and an "Unchecked ingredients in your menus" work list.
- **Translations:** allergen names in BG, EN and FI use the official Annex II wording. The i18n parity check covers them.
- **Selectors:** `data-cy="recipe-allergens"`, `admin-allergens-*`, `menu-allergen-sheet`, `company-allergen-*`.

## 6. Safety rules (apply to every phase)

1. Only **Confirmed** values reach users. AI output is a draft for the reviewer.
2. **Unknown is never shown as absent.** An incomplete recipe always says so.
3. Never use the words "allergen-free", "safe for allergic people" or "suitable for …" anywhere: UI, blog, SEO or llms.txt.
4. Diet filters do not use allergen data, and allergen data does not use diet traits.
5. Every confirmation and override is audited (who, when, old → new).
6. A user who edits a recipe's ingredients (user or house recipe) makes the allergen block update automatically. It is never stored per recipe.

## 7. Phases, owners and gates

| Phase | Work | Owners | Gate |
|---|---|---|---|
| **0 Disclaimer** | §5.5 disclaimer text; check blog and SEO copy for allergy claims | frontend | Lint (i18n parity) green; touched specs green |
| **1 Data + review** | Enum, rules, migration (§5.1); AI route, prompt and fake (§5.2); importer verbs; admin review API and UI | domain-data → ai-integration → application-api → frontend → qa-test | Integration tests green with the fake; an Admin has confirmed the **top 1,000** (D2); `allergens.json` committed |
| **2 Show** | Recipe-page block; menu allergen sheet; capability; Terms update (§9) | application-api → frontend → qa-test | Lawyer has checked the Terms wording (D5); E2E green |
| **3 Business** | Company overrides, "may contain", unchecked-ingredient work list, company sheet | domain-data → application-api → frontend → qa-test | E2E green for CompanyAdmin flows; one pilot kitchen has produced a full sheet |
| 4 (optional) | Consumer "avoid" filter (D3) | all | A separate decision |

The waves within each phase follow AGENTS.md contract order. qa-test runs last and alone, and runs only the tests it touched.

## 8. Testing (qa-test asks)

- **Unit:**
  - `AllergenRules`: normalize, validity (gluten needs a cereal, nuts needs a nut), recipe aggregation including optional ingredients, the complete flag, unchecked lists.
  - Product suggest/confirm rules: AI never overwrites Confirmed.
  - Validators.
  - Company override applied only to its own organization.
- **Integration:**
  - The admin review endpoints, including auth (Admin+), audit rows and a catalogue reload.
  - The recipe DTO never contains Suggested values.
  - Allergen sheet ownership: a CompanyAdmin cannot read another company's menu (IDOR); a guest gets 401 on `/me`.
  - Importer `draft-allergens` with the fake.
  - `export`/`import-allergens` round trip and conflict report.
  - A migration test.
- **Component:** the allergen block in all three states (complete-with, complete-none, incomplete), the sheet table and the admin chip editor.
- **E2E:**
  - An admin confirms a product → the recipe shows "Contains".
  - An incomplete recipe shows the unchecked list.
  - A CompanyAdmin overrides a product → their sheet changes and another company's doesn't.
  - Below the capability, the sheet is locked.
- **Seed** (`seed --profile e2e`): a few Confirmed products, one complete recipe, one incomplete recipe, one company override.

## 9. Legal and wording

- **Terms update** in BG, EN and FI, with a legal version bump:
  - Allergen information in FridgeFork covers the generic ingredients listed.
  - A business using FridgeFork remains the food business operator responsible for the information it gives to its customers.
  - Check product packaging; "may contain" comes from the business itself.
- **Blog and marketing:** keep the "no HACCP claim" rule. Say "helps you prepare allergen information". Don't say "compliant" or "certified".
- **Privacy:** no new personal data. Overrides belong to the organization; the reviewer id is personal data and is handled by the eraser.

## 10. Security

- Use the rules already in place: ownership checks on `/company` and `/me`, admin role ladder `Roles.AtLeast(Admin)`, AuditLog, plain-text notes (no HTML), length limits on notes, and a validator for allergen codes (allow-list).
- The AI runs only offline in the importer. No user text reaches a prompt.

## 11. Deployment

- Run the migration on production as part of the release.
- After deployment, run `import-allergens --in db/catalogue/allergens.json` (dry run first) and reload the catalogue.
- Phase 2 goes live only after the D5 legal check and the D2 review gate.

## 12. Acceptance criteria

### Phase 0
- The disclaimer is shown on the diets page, the diet filter and the recipe page in BG, EN and FI.

### Phase 1
- The admin can review, confirm and correct the allergens of any product. Every change is audited.
- The AI never overwrites a confirmed value.
- The top 1,000 products are confirmed and exported to `db/catalogue/allergens.json`.

### Phase 2
- Every recipe page shows either a complete "Contains" list or "not fully checked" with the unchecked ingredients.
- A menu owner with the capability can print an A4 allergen sheet with every dish and all 14 allergens.

### Phase 3
- A CompanyAdmin can override any product for their company and set "may contain". Their sheets use both, and other companies are not affected.

## 13. Not in scope

- Nutrition values (energy, fat, salt, …). These are a separate feature if needed.
- Recipe costing.
- Allergen data from shop or supplier product feeds (barcode or GTIN). Possible later with Smart Shopping Basket Phase 2 connectors.
- Labels for pre-packed food (sale of packaged products), which have separate rules.

## 14. Sources

- [Regulation (EU) No 1169/2011, Annex II](https://eur-lex.europa.eu/legal-content/EN/TXT/?uri=CELEX:32011R1169)
- [Ruokavirasto: MMMa 834/2014 Q&A](https://www.ruokavirasto.fi/globalassets/yritykset/elintarvikeala/valmistus/elintarvikkeista-annettavat-tiedot/jord--och-skogsbruksministeriets-forordning-834_2014.docx)
- [Ruokavirasto: elintarviketieto-opas](https://www.ruokavirasto.fi/globalassets/tietoa-meista/asiointi/oppaat-ja-lomakkeet/yritykset/elintarvikeala/elintarvikealan-oppaat/elintarviketieto_opas_fi.pdf)
- [Ruokavirasto: starting a restaurant, guide 2025](https://www.ruokavirasto.fi/globalassets/elintarvikkeet/elintarvikeala/elintarvikeyrityksen-perustaminen-ja-ov/opas_ravintolatoiminnan_aloittaminen_fi_2025.pdf)
- [City of Helsinki: food information in food service (EN)](https://www.hel.fi/static/ymk/lomakkeet/ohjeita_ja_maarayksia/elintarviketiedot_tarjoilu_eng.pdf)
- [JAMIX](https://jamix.com) and [CGI Aromi](https://www.cgi.com/fi/tuoteratkaisut/aromi): competitors that already offer allergen information
