# Nutrition & calorie calculation — analysis and implementation plan

<!-- Source of truth for the nutrition round. Branch to create before Wave 1: feature/nutrition (from main). -->

> **Status:** **approved 19 Dec 2026.** D1 and D6 were decided as described in revs 4–5, and D2–D5 and D7–D12 as recommended in §14. Branch `feature/nutrition` (from main 5a8c56e). N1 started 19 Dec 2026.
>
> **N1 W1 results (19 Dec 2026):**
> - Fineli: 4,238 foods loaded; 6 flagged for an energy mismatch above 10 %.
> - НЦОЗА: the PDF holds **827** codes, not 828. Code 522 is absent from the PDF.
> - The НЦОЗА carbohydrate check found it is **by difference** (13 of 18 pairs). It is stored as CHO − fibre.
> - 9 НЦОЗА rows have protein + fat + CHO above 100 g (codes 32, 38, 40, 41, 54, 72, 73, 76, 89). On 19 Dec 2026 all 9 were checked against PDF pages 6–8: **the CSV matches the PDF in every value**, so the errors are in the source.
>   - **Excluded (flagged; the matcher never offers them):**
>     - 72, 73 and 76, the waffles: about 6–11 g over;
>     - 32 and 38, the Витоша and Закуска biscuits: about 3–4 g over even before fibre;
>     - 89, veal brains: CHO 120 g. That row is garbled (Mg 0.04 mg is also impossible); lamb brains, code 7, are usable instead;
>     - 40, chocolate-covered biscuits: 100.7 g, kept flagged by the 100.5 g rule. It is a rounding case, and its loss is trivial.
>   - **Usable (rounding only):**
>     - 41, cream sandwich biscuits: 100.1 g. Its group code is 5 in the PDF itself;
>     - 54, mint bonbons: 100.5 g. Its added sugar of 102.2 g is wrong, but added sugar is never used.
> - The CSV was committed after this check.
> - **Rev 2 (19 Dec 2026):** the user supplied the Fineli Release 20 open-data packages and THL's instructions. Every Fineli claim is now verified (§3.5).
> - Result: Fineli moves from "secondary" to **primary for European generic foods**, with USDA filling the gaps (D1 updated).
> - The packages are unpacked, git-ignored, under `.local/nutrition-sources/fineli-rel20/{basic,r40,full74}/`.
> - **Rev 3 (19 Dec 2026):** the user supplied the НЦОЗА PDF (`D:\AppsMy\DB_chemical_composition-09.2021.pdf`); it is assessed in §3.6.
>   - The PDF is **copy-protected**. It was printed from an Excel workbook.
>   - So the plan now asks НЦОЗА for **permission and the original `.xlsx`** in one request, instead of parsing the PDF (Appendix A).
> - **Rev 4 (19 Dec 2026), user decision:** the НЦОЗА Bulgarian foods are **free to use and need no written permission**.
>   - НЦОЗА is now a **source in the main build (N1)**, extracted from the PDF.
>   - Appendix A becomes an optional request for the `.xlsx` and the carbohydrate method, sent only to save effort.
>   - The credit "НЦОЗА, Българска база данни за състав на храните (09.2021)" is still shown wherever the data is used.
>   - The PDF's copy-protection flags and the missing licence statement stay on record (§3.6) as a risk the user has accepted.
> - **Rev 5 (19 Dec 2026), user decision (D6):** the Kaggle servings are **re-checked by a second model: GPT, `openai/gpt-6-luna-pro:batch`**.
>   - If the second model agrees with the current value, it is kept.
>   - If it disagrees, the servings are corrected.
>   - Per-serving values are **not** hidden or capped for Kaggle recipes. See §5.6.
> **Claims:** **[V]** means verified in the code, the dev database or a source in §16. **[U]** means unverified or assumed and must be checked in the named phase.

---

## 0. Recommendation in one page

**Map nutrition per catalogue product, not per ingredient line, and calculate every recipe deterministically from that mapping.**

1. **Every recipe ingredient already points to a catalogue `Product`** (no free-text lines) [V]. 259,975 ingredient lines use only 8,214 products. The 1,000 most-used products cover 93.3 % of all lines [V]. So the matching problem is "8,214 products → reference foods", reviewed once, not "260,000 text lines → foods".
2. **Import open reference data offline** into one internal table, `FoodNutrition`, keyed by source and source id:
   - **Fineli Release 20** (THL, CC BY 4.0) [V] is the primary source for European generic foods. Why:
     - it already uses the EU carbohydrate definition and the EU energy factors [V];
     - 4,232 of its 4,238 foods have all six nutrients [V];
     - it gives decilitre, tablespoon, teaspoon and piece weights [V];
     - it has FI and EN names.
   - **USDA FoodData Central** (CC0, public domain) [V] fills the gaps: US-named and Kaggle-specific ingredients, spices, and extra household measures (cup, "1 medium") with gram weights [V].
   - **NCPHA/НЦОЗА** (828 Bulgarian foods, BG + EN names) [V] covers Bulgarian specialities: many сирене varieties, кашкавал, Bulgarian yoghurts by fat %, луканка, суджук, лютеница, боза. **The user decided it is free to use** (rev 4). It is credited to НЦОЗА and extracted from the published PDF (§3.6).
   - **Open Food Facts** is **left out of this round**. It covers branded products, which the catalogue does not use, and its ODbL share-alike would spread to a merged database.
3. **Match deterministically first.** Product EN/BG/FI names and synonyms are scored against reference-food names. **AI only picks one of the candidate keys it is shown, or "none"**: it never writes a number. An Admin confirms the top products, reusing the allergen and shop-hint review pattern.
4. **Calculate in a pure, versioned `NutritionCalculator`:**
   - quantities → grams through fixed unit factors, product densities and piece weights taken from source portions;
   - nutrients summed from per-100 g values;
   - EU energy factors applied;
   - a status (`High`/`Medium`/`Low`/`Unavailable`) and a list of what is excluded.
   - Results are stored in `RecipeNutrition`, recalculated on change, and held in the in-memory `CatalogueIndex` for cards.
5. **Never at request time:** no external API calls and no AI. Recipe pages read one stored row. Cards read memory.

**Why this is the best balance:**

| Criterion | How the design meets it |
|---|---|
| Accuracy | Lab-analysed reference data and deterministic formulas. A person reviews the products that matter most. Honest status labels. |
| Cost | €0 data. The one-off AI spend is estimated under $10 [U]. No new paid service. No runtime API. |
| Performance | One stored row per recipe. Card values live in the existing index. A full recalculation of 27k recipes is pure in-memory work. |
| Maintainability | It reuses the product model, the importer stage pattern, the AI router, the review UI pattern, the AuditLog and the feature switches. Sources are swappable behind one table. |

---

## 1. Context and scope

- **Goal:** every recipe shows energy (kcal), protein, carbohydrate, fat, fibre and sugars:
  - **per serving**, as the primary value;
  - **for the whole recipe**, at the servings chosen;
  - **per 100 g**, only when a reliable final weight exists.
- **Not in scope:**
  - micronutrients and vitamins;
  - EU pre-packed food labelling (Regulation (EU) 1169/2011 Art. 30) and any legal "nutrition declaration" for company kitchens;
  - nutrition or health claims;
  - personal calorie goals and tracking;
  - barcode or branded products;
  - React Native.
- **Wording rule:** values are always called an **estimate**, with a short "how we calculate" disclosure. The Business plan gets the same disclaimer: these values are not for labelling food sold to customers.

## 2. What the codebase has today (verified 19 Dec 2026)

| Area | Fact | Where |
|---|---|---|
| Ingredients | `RecipeIngredient` = `ProductId` + `Quantity` (Amount, AmountMax, Unit) + `IsOptional` + per-language notes. No free-text ingredient lines. | `Domain/Recipes/RecipeIngredient.cs` |
| Quantity | Immutable value object. Supports ranges ("2–3 tbsp") and null amounts. `IsScalable` is false for `ToTaste`/`Unspecified`. | `Domain/Common/Quantity.cs` |
| Units | 28 units, including BG kitchen measures: TeaCup ≈200 ml, CoffeeCup ≈100 ml, Glass ≈250 ml, CoffeeSpoon ≈2.5 ml, and countables (Piece, Clove, Head, Bunch, Sprig, Leaf, Packet, Can, Jar, Cube, Slice, Drop, Handful, Bottle). | `Domain/Common/Unit.cs` |
| Existing conversion | Only g↔kg and ml↔l are converted (shopping list). **There are no densities and no piece weights anywhere.** | `Application/ShoppingList/ShoppingQuantities.cs` |
| Pack sizes | `Product.TypicalPack` + `TypicalPackStatus` (Reviewed only reaches users). This can supply grams for Packet/Can/Jar when the pack is a mass. | `Domain/Catalogue/Product.cs` |
| Products | 8,214 products, all Active. Names and synonyms in bg/en/fi (`ProductTranslation`). Category has 5 coarse groups. AI-suggested and Admin-confirmed review states already exist for diets and allergens. | dev DB, `Domain/Catalogue/*` |
| Servings | `Recipe.BaseServings`. `ServingsScaler` rounds scaled amounts for display. The recipe page refetches with `?servings=` (1–50). | `Application/Recipes/ServingsScaler.cs`, `GetRecipe.cs` |
| Card data | `CatalogueIndex` / `IndexedRecipe` hold card data in memory, loaded at warm-up and reloaded after import. No query per search. | `Application/Suggestions/Local/CatalogueData.cs` |
| AI | Every call takes its model from `IAiRouteProvider` (DB-backed, SuperAdmin → AI Management). There is a sync path and a provider batch path, resumable importer stages under `.local/importer/`, a fake client for tests, and strict JSON schemas plus validators. 14 feature keys today. | `Domain/Ai/AiFeatureKeys.cs`, `Application/Translation/**`, `Infrastructure/Ai/**` |
| Review pattern to reuse | AI draft → Suggested → paged admin page → `PUT /admin/products/{id}/...` → AuditLog → `export-*`/`import-*` JSON keyed by `Product.ExternalId` in `db/catalogue/`. | allergens and shop hints |
| Background work | `BackgroundService` workers already run in the API (image backfill, rating cache, billing jobs, ...). | `Api/**/…Worker.cs` |
| Feature switches | `FeatureSwitch` + per-organization override (Smart Basket shipped OFF this way). | `Domain/Features/FeatureSwitch.cs` |
| SEO | Recipe JSON-LD is emitted for indexable recipes only. It currently says "no nutrition". | `web/src/features/recipe/recipeSeo.ts` |
| Frontend surfaces | `ui/RecipeCard` is used by results, search, dashboard, home spin, cookbooks, menus and company recipes. `ui/RecipeTicket` / `ui/MenuTicket` are used by Spin. Also `features/recipe/RecipeArticle` and `features/kitchen/planner/*`. | `web/src/**` |
| Nutrition today | None. No entity, DTO, UI or design-system component mentions nutrition or kcal. | grep of `src/`, `web/src/` and `docs/design/` |
| Production DB | Azure SQL **Basic, 2 GB**. The dev DB uses 566 MB. | `docs/deployment-plan.md` |

### 2.1 What the data looks like (dev DB, 19 Dec 2026) [V]

**Recipes:** 27,038 live recipes: 13,685 gotvach (BG source), 13,351 Kaggle (EN source), 2 user recipes.

**Ingredient lines by unit family:**

| Family | Units | Share of lines |
|---|---|---|
| Mass | g, kg | 15.5 % |
| Volume | ml, l, tsp, tbsp, coffee spoon, teacup, coffee cup, glass, drop | 48.5 % |
| Countable | piece, clove, head, bunch, sprig, leaf, packet, can, jar, cube, slice, handful, bottle, pinch | 28.8 % |
| No amount | `Unspecified` 3.9 % + `ToTaste` 3.3 % | 7.2 % |

- Kaggle recipes are mostly in ml: US cups were converted to ml at import. **So per-product densities are the single most important conversion.**

**Quantities per recipe (required lines only):**

| Source | All lines quantified | Exactly 1 line without amount | 2 or more |
|---|---|---|---|
| gotvach | 8,360 (61 %) | 3,447 | 1,878 |
| Kaggle | 7,655 (57 %) | 3,682 | 2,014 |

- Lines without an amount are mostly salt (3,780), black pepper (1,863), "salt and black pepper" (1,336), sunflower oil (1,008), olive oil (488), butter (444) and powdered sugar (435).
- **Most of them have negligible energy.** The oils and butter ("for frying", "for greasing") are the real gap.

**How much mapping work there is:**

| Top N products | Share of ingredient lines | Recipes whose every required product is in the top N | Products used by volume | (product, countable unit) pairs that need a weight |
|---|---|---|---|---|
| 500 | 88.0 % | 11,277 (42 %) | 456 | 1,076 |
| 1,000 | 93.3 % | 16,327 (60 %) | 830 | 1,614 |
| 2,000 | 96.5 % | 20,839 (77 %) | 1,470 | 2,311 |
| 3,000 | — | 22,775 (84 %) | — | — |

**Servings:**
- gotvach servings come from the source. Only 62 of 45,190 source rows fell back to the default of 4.
- **Kaggle servings were estimated by the AI structuring step**, because that dataset has no servings column. Per-serving values of 13,351 recipes depend on that estimate. See risk R3.
  - The `structure-recipes` route uses `google/gemma-4-31b-it` today [V]. The Kaggle run was on 11 Nov 2026 (`.local/importer/csv/structured-recipes.jsonl`) [V].
  - The prompt said: "If the text does not say, estimate from the quantities (4 is typical)" [V, `AiPrompts.cs`].
  - **6,925 of the 13,351 (52 %) have exactly 4 servings** [V]. The rest are 8 (2,153), 6 (1,847), 12 (796), 2 (477), 1 (463), and so on.
  - Only **124 of the 13,501 source rows state a yield with a number** ("Serves 6", "16 servings") [V]. Everything else is inferred.
  - 13 Kaggle recipes were edited by an Admin since [V].

## 3. Nutrition data sources

### 3.1 Comparison

| | USDA FoodData Central | Fineli (THL, Finland) | NCPHA / НЦОЗА (Bulgaria) | Open Food Facts |
|---|---|---|---|---|
| Content | Foundation Foods, SR Legacy (generic), FNDDS (survey foods with portions), Branded | 4,238 foods: 1,527 single foods (`FOOD`) and 2,711 dishes (`DISH`), with processing codes (raw, boiled, fried, baked, ...) [V] | 828 foods, 13 groups, 37 components, mostly lab-analysed [V] | Crowd-sourced branded/packaged products |
| Licence | **CC0 / public domain**; citing FDC is requested [V] | **CC BY 4.0**. Name "Finnish Institute for Health and Welfare, Fineli" wherever the data is used. THL accepts no liability [V]. | **Not stated.** The file names NCPHA under "legal restrictions". The PDF is encrypted with copying, changes and printing disallowed [V]. **User decision (rev 4): free to use, no written permission.** Credit НЦОЗА. | **ODbL** (database), DbCL (contents); share-alike for derived databases [V, secondary] |
| Access | REST API with a free data.gov key, 1,000 requests/h per IP [V]; bulk CSV/JSON downloads [V] | Open-data CSV packages (48 files, `;`-separated, ISO-8859-1, decimal comma) [V]. The site is behind a bot check, so **download by hand**; this is done for Release 20 [V]. A JSON API is not needed. | **A PDF table only** (`DB_chemical_composition-09.2021.pdf`) [V]. Otherwise via EuroFIR FoodEXplorer, "not publicly available"; pay-per-view €20–75, and republishing is subject to a national licence [V]. | REST API (about 100 read requests/min [V, older docs]; a custom User-Agent is required) and daily dumps [U] |
| Names | EN | FI, SV, EN | BG + EN [V] | Many languages, uneven |
| Has kcal, protein, fat, carbs, fibre, sugars | Yes. Sugars are missing for some SR Legacy foods [U]. Carbohydrate is "by difference" (includes fibre). | Yes, for 4,232 of 4,238 foods [V]. Energy (`ENERC`) is in kJ, computed with the EU factors. Carbohydrate is `CHOAVL` (available, EU definition). Fibre is `FIBC`, sugars `SUGAR`, salt `NACL` [V]. | Protein, fat, **total carbohydrate**, fibre and **added sugar only**. **No energy column.** [V] | Per label, often incomplete |
| Household measures | **Yes**: `food_portion` (measures and portions in grams) [V] | **Yes**: `foodaddunit.csv` holds grams per DL (1,987 foods), RKL/tbsp (1,569), TL/tsp (1,000), and small/medium/large pieces (1,180 foods) [V] | No | Serving size per product |
| Update frequency | Foundation Foods updated periodically; SR Legacy frozen (2018) [U] | THL says about once a year. The open package is still **Release 20 (27.6.2019)**; the instructions are dated 10.12.2024 [V]. | Irregular. The PDF is dated 09.2021. | Continuous |
| Fit for FridgeFork | **Co-primary**: fills Fineli's gaps (US terms, spices, Kaggle ingredients) | **Primary** for European generic foods, densities and piece weights (§3.5) | **Tertiary**: BG specialities (сирене, кашкавал, лютеница, боза, ...) | **Not this round** (see §3.3) |

### 3.2 Unified internal database

- All sources land in **one** table, `FoodNutrition`, with `Source` + `SourceFoodId` as the natural key, harmonised to **per 100 g edible portion** with EU-defined components (§5).
- Products map to one `FoodNutrition` row. Changing a source means re-pointing mappings, not code.
- **Admin custom foods** (Source = `Admin`) are allowed only with a written citation (for example "manufacturer label, photo on file"). They cover what no source has (for example тахан, or a specific brand).
- **Production gets a trimmed file, not the raw sources.** `db/nutrition/foods.json` holds only the reference foods that are actually mapped, with their portions and attribution. It is committed, a few hundred KB [U], and loaded by the importer.
  - It is reproducible and reviewable.
  - It keeps the 2 GB Basic DB small.
  - The licences allow it: CC0 and CC BY with attribution.

### 3.3 Why not Open Food Facts now

- Catalogue products are generic ("onion", "flour"), not branded.
- OFF quality varies by product.
- Under ODbL, merging OFF rows into `FoodNutrition` and showing results publicly would oblige us to offer the derived database under ODbL [U: confirm with a lawyer if it is ever needed].
- **Later option:** use it for SnapMyFridge/barcode use cases, kept as a **separate** database and never merged.

### 3.4 Alternatives if a source drops out

These are open European tables with APIs or downloads. Each can slot in as another `Source` with no schema change:
- Swedish Food Agency: about 2,500 foods, CC BY 4.0, JSON API [V];
- Norwegian Matvaretabellen: API [V], licence [U];
- French CIQUAL [U].

### 3.5 Fineli Release 20, measured (19 Dec 2026)

**Source:** the user's three downloads, THL's "Instructions for data files" (10 Dec 2024) and "Nutrient factors included in Fineli packages" (Release 20, 27 Jun 2019). All [V].

**Packages:**

| Package | Foods | Nutrient factors | Use |
|---|---|---|---|
| `Fineli_Rel20.zip` (basic) | 4,238 | 55 | **Import this one.** It has everything the plan needs. |
| `Fineli_Rel20__74_ravintotekij__.zip` | 4,238 | 74 | Same foods, extra micronutrients. Not needed. |
| `Fineli_Rel20_R40.zip` ("package of ingredients") | 1,424 | 40 | A subset. Not needed. |

**Files the importer reads:**

| File | Purpose |
|---|---|
| `food.csv` | `FOODID`, the Finnish name, `FOODTYPE` (FOOD/DISH), `PROCESS` (RAW, BOIL, FRIE, BAK, ...), `EDPORT` (edible %), classes |
| `foodname_EN.csv` / `foodname_FI.csv` | Names in English and Finnish, upper case |
| `component_value.csv` | `FOODID`, `EUFDNAME`, `BESTLOC` (value per 100 g edible portion), acquisition and method codes |
| `foodaddunit.csv` | Grams per unit: `DL`, `RKL` (tbsp), `TL` (tsp), `KPL_S/M/L` (piece), `PORTS/M/L` (portion) |
| `contribfood.csv` | Recipe rows of the 2,032 dishes, with `EVREMAIN` (% of mass left after cooking) |

**What it gives the plan:**
- **Nutrients:** `ENERC` (kJ), `PROT`, `FAT`, `CHOAVL`, `FIBC`, `SUGAR`, `NACL`, `ALC`, `OA`, `SUGOH`. Each of the six display values is present for 4,231–4,232 foods.
  - Some zeros are real zeros. THL warns that a zero can also come from older versions of the database. So the import keeps empty as null and flags suspicious zeros (for example 0 sugar in a fruit) for review.
- **Energy matches the EU factors.** Recomputing kJ from the macros with fat 37, protein 17, available carbohydrate 17, fibre 8, alcohol 29, organic acids 13 and sugar alcohols 10 kJ/g reproduces Fineli's `ENERC` with a median difference of 0.01 % and a 95th percentile of 1.3 % (68 of 4,217 foods differ by more than 5 %). So Fineli needs **no harmonisation**: kcal = kJ ÷ 4.184.
- **Conversions that map straight onto our units:**
  - `RKL` = tablespoon and `TL` = teaspoon;
  - `DL` = 100 ml, so density = grams per DL ÷ 100 (2,025 foods have at least one volume measure);
  - `KPL_M` = a medium piece (1,180 foods have piece weights).
- **Cooking:** `contribfood.csv` records how much of each ingredient's mass is left after cooking (`EVREMAIN`; most often 100, otherwise mostly 70–90 %). This is the only verified source of cooking weight loss in the plan. It stays out of display (D7), but N5 can use it to suggest a final weight for an Admin to confirm.
- **Matching:**
  - A rough test matched the EN names and synonyms of our top 1,000 products against Fineli's single foods by simple name rules (no AI). It found a candidate for products covering **76 % of those products' ingredient lines**: exact 30 %, head word 31.5 %, all tokens 14.6 %.
  - Most misses are US/UK naming ("all-purpose flour", "heavy cream", "eggplant", "scallion"), spices and herbs (mostly negligible), and BG specialities whose Fineli equivalent has another name (кашкавал; "white brine cheese" ≈ "feta type salad cheese in brine").
  - These are exactly what USDA, the synonym list and the AI chooser are for.
  - Fineli even has "YOGHURT, PLAIN, BULGARIAN, 9% FAT".
- **Caveats:**
  - Values are Finnish market averages, so some brands differ "considerably" (THL's word).
  - The data is from 2019.
  - Names are upper case, so they are case-folded before matching.
  - Swedish names exist but are not imported.

### 3.6 НЦОЗА 09.2021 PDF, assessed (19 Dec 2026)

**Source:** `D:\AppsMy\DB_chemical_composition-09.2021.pdf`, byte-identical to the file on ncpha.government.bg. All [V].

**The file:**
- 62 A4 landscape pages.
- Its metadata title is an Excel workbook ("…Bulgarian food date base_for publication_Sep2021….xlsx"), printed with "Microsoft Print to PDF" on 29 Sep 2021. **So НЦОЗА holds the data as a spreadsheet.**
- **It is encrypted with print, copy and change all disallowed.** Text tools can still read it. **User decision (rev 4): the data is free to use without written permission**, so extraction goes ahead. The flags and the missing licence statement are recorded here as an accepted risk.
- The assessment only counted foods and searched names in a temporary text copy, which has been deleted. Nothing was imported.

**Contents:**
- 828 foods in 13 groups. Rows per group, from the text layer (approximate, because names wrap across lines):

| Group | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 | 13 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Rows | 125 | 14 | 48 | 122 | 210 | 242 | 112 | 87 | 44 | 210 | 70 | 174 | 190 |

  - Group 7 is milk, dairy and milk substitutes.
- Each food has an original code, BG and EN names, and 37 components per 100 g.

**What it adds that Fineli and USDA lack:**

| Food | In the table |
|---|---|
| Бяло саламурено сирене | About 20 or more varieties and brands, including "Dunavia" |
| Кашкавал | "Балкан", "Витоша", "Ементал" |
| Кисело мляко | Cow 0.1 / 1.5 / 2 / 3.2 / 3.6 % fat, sheep, buffalo and mixed |
| Other | Луканка, суджук, лютеница, боза, халва, банички, кисело зеле, кайма and pulses |

- A few dishes we use are absent: мусака, шопска салата, таратор and тахан were not found.

**Limits:**
- **No energy and no water column.** Energy must be computed from the macros (D2 already says so).
- **Added sugar only, no total sugars.**
- "Carbohydrate, total" is undefined. Sample values (wheat flour type 500 ≈ 74 g) look closer to *available* than to *by difference*, but НЦОЗА must confirm [U].
- **Zeros are ambiguous.** Many micronutrient cells are 0. Macro zeros look plausible (for example, no fibre in dairy), but "not analysed" cannot be told apart from 0.
- Precision varies by row (2 to 5 decimals).
- Some rows are brand products from about 2010–2021.

**Extraction (N1, domain-data):**
- Plain text extraction is unreliable: names wrap over several lines and columns shift. So the importer reads **word positions**, not lines.
  - `pdftotext -bbox-layout` (Poppler, already installed on the dev PC) gives every word's x/y.
  - Words are assigned to the 41 columns by their x position, under the header row on each page.
  - A record starts at each new food code (`OrigFdCd`), and name fragments are joined in reading order.
- **The extract is a one-off.** `extract-ncpha` writes `db/nutrition/ncpha-2021-09.csv` (828 rows, macros + fibre + sodium + added sugar, BG and EN names). The file is reviewed and committed; `import-nutrition-source --source ncpha` then reads that CSV, never the PDF.
- **Validation gates on the extract:**
  - exactly 828 unique food codes, with group counts as in the table above;
  - protein + fat + carbohydrate + fibre ≤ 100 g per row;
  - every number parses;
  - a person checks, against the PDF, **every food that a product is actually mapped to** (estimated 100–200 foods), plus 30 random others.
- **Effort:** about 1.5–2 days, including the check. If НЦОЗА sends the `.xlsx` (optional request, Appendix A), the same CSV comes from it in a few hours, and the PDF extractor is dropped.

**Use in the plan:**
- Source `ncpha`, BG and EN names, matched first for Bulgarian-specific products (сирене, кашкавал, кисело мляко, луканка, лютеница).
- Sugars stay null for these foods, so a recipe whose energy comes largely from them shows sugars as "—" (§5.3 rule).
- Values are cross-checked against Fineli analogues: "feta type salad cheese in brine", "yoghurt, plain, Bulgarian, 9 % fat". A difference above 20 % in a macro is flagged for review.

## 4. Recommended architecture and data flow

```
                     OFFLINE (importer, resumable, idempotent)                              ONLINE (API)
 USDA CSV ─┐
 Fineli CSV ├─ import-nutrition-source ─▶ FoodNutrition + FoodNutritionNames + FoodPortions
 NCPHA*   ─┘          (harmonise: per 100 g, EU carbs, EU energy)
                                   │
 Products (bg/en/fi + synonyms) ──▶ match-nutrition: deterministic candidates (top 8)
                                   │      └─ AI picks a candidate key or "none" (route match-product-nutrition)
                                   ▼
                     ProductNutritionProfile (Suggested) ──▶ Admin review (/admin/nutrition) ──▶ Confirmed
                     ProductUnitWeight (from FoodPortions / TypicalPack / Admin)
                                   │
                                   ▼
 Recipe write (editor, user recipe, importer) ─▶ NutritionCalculator (pure, versioned) ─▶ RecipeNutrition (+ history)
 Mapping change ─▶ mark affected RecipeNutrition stale ─▶ NutritionRecalcWorker (batches) ─┘        │
                                                                                                    ▼
                                                     GET /recipes/{slug}: one joined row │ CatalogueIndex: kcal/serving for cards
```
\* from the committed `db/nutrition/ncpha-2021-09.csv`, extracted once from the PDF (§3.6).

**Layers (dependency rule unchanged):**
- **Domain:** new nutrition entities and the `NutritionStatus` enums.
- **Application:**
  - `Nutrition/`: `NutritionCalculator`, `UnitToGrams`, `EnergyFactors`, `NutritionRounding`, handlers and ports;
  - `Translation/Nutrition/`: the AI matcher port, prompt, schema and validator (ai-integration).
- **Infrastructure:**
  - `Persistence`: stores, configurations, migrations;
  - `Ai`: the matcher client and its fake.
- **Importer:** source loaders, the matching stage, calculation and export/import.
- **Api:** endpoints, the recalc worker and the feature switch.

## 5. Calculation design (deterministic)

### 5.1 Harmonising source values (import time)

**Storage:** every value is stored per 100 g edible portion, as `decimal(9,3)`, nullable. Null means "not analysed", and it is **never treated as 0**.

| Component | Rule |
|---|---|
| Carbohydrate | Stored as **available carbohydrate** (EU definition, fibre excluded). USDA: `Carbohydrate, by difference − Fiber, total dietary`, floored at 0. Fineli: `CHOAVL` as is [V]. NCPHA "carbohydrate, total": the method is not stated, so **the importer decides it from the data**.
- It compares НЦОЗА with Fineli `CHOAVL` and `CHOCDF` for about 15 matched high-fibre pairs (beans, lentils, wholemeal flour, rye bread, oats), where the two definitions differ by 5–15 g.
- If НЦОЗА is within 10 % of `CHOAVL` on at least 12 pairs, the value is stored as available. If it is closer to `CHOCDF`, fibre is subtracted.
- If neither holds, the carbohydrates of НЦОЗА foods stay null and only Admin-confirmed foods are used.
- The result and the pairs go into the import report. An answer from НЦОЗА (Appendix A) overrides it. |
| Sugars | Total sugars. NCPHA has added sugar only, so it is stored as null. |
| Energy | **Computed with the EU factors** (Reg. 1169/2011 Annex XIV): protein 4, available carbohydrate 4, fat 9, fibre 2, alcohol 7 (polyols 2.4 and organic acids 3 when the source gives them). The source's own energy is stored as well, as `SourceEnergyKcal`, for QA. When the two differ by more than 10 %, the food is flagged. One rule for every source keeps values comparable (D2). Fineli already uses these factors: its kJ values are reproduced with a median difference of 0.01 % [V, §3.5]. |
| Salt | Fineli `NACL` (THL computes it as 2.548 × Na) [V]; other sources: sodium × 2.5 (the EU rule). Stored now, displayed later (D10). |
| State | `Raw`, `Cooked`, `Prepared`, `Unknown`, from source descriptions ("raw", "boiled", "cooked", ...). Products map to raw foods by default. |

### 5.2 Unit → grams (per line)

1. **Mass:** g ×1, kg ×1000.
2. **Volume → ml:**
   - fixed factors in code (`UnitToGrams`): ml 1, l 1000, tsp 5, tbsp 15, coffee spoon 2.5, teacup 200, coffee cup 100, glass 250, drop 0.05 [U: confirm the BG cup sizes with the team];
   - then ml → g with the product's **density**. In order:
     1. Fineli `DL`, `RKL` or `TL` grams of the matched food (DL ÷ 100 ml, RKL ÷ 15 ml, TL ÷ 5 ml) [V];
     2. USDA measures (for example "1 cup = 125 g" for flour, 236.6 ml).
     - Densities are per product, so a teacup of flour and a teacup of milk weigh what they should.
     - For tablespoon and teaspoon lines, the food's own `RKL`/`TL` gram weight is used directly when it exists, because spoons of dry goods are usually heaped.
   - It falls back to 1.0 g/ml **only** for water-like products (water, milk, broth, juice, vinegar), and the conversion is marked `Default` there.
3. **Countables** use `ProductUnitWeight` for (product, unit), sourced in this order:
   1. source portion: Fineli `KPL_M` (medium piece), else USDA ("1 medium onion = 110 g");
   2. `TypicalPack` in grams, when Reviewed (Packet/Can/Jar/Bottle);
   3. an Admin value.
   - Pinch: a fixed 0.4 g [U].
   - Handful, bunch and sprig: per product only.
4. **Ranges** use the midpoint. **Optional lines** are excluded, and the panel says so.
5. **No amount** (`Unspecified`/`ToTaste`/null):
   - on a **negligible** product (salt, pepper, dried spices, fresh herbs, water, baking soda...; `ProductNutritionProfile.IsNegligible`, set by rule: energy under 50 kcal/100 g and category spice/herb, confirmed by an Admin) it counts as 0 and costs nothing;
   - otherwise the line is **unquantified** and is listed as excluded.
   - **AI never guesses amounts** (§8).

### 5.3 Recipe totals

```
grams_i         = midpoint(qty_i) × toGrams(unit_i, product_i)
total_nutrient  = Σ_i grams_i / 100 × value_per100g(product_i)            (required, calculable lines)
per_serving     = total / BaseServings
whole recipe    = per_serving × servings requested                         (client-side, exact)
per_100g        = total / FinalWeightGrams × 100                           (only when FinalWeightGrams is set)
```

- **Calculation always runs on the recipe's own unscaled amounts.** So per-serving values never change with servings, and display rounding (`ServingsScaler`) never leaks into the nutrition.
- **A nutrient is null for the recipe** when a line contributing more than 10 % of the recipe's energy has that nutrient null (for example sugars from an NCPHA food). Otherwise the missing contribution is ignored, and the recipe status drops to Medium.
- **Cooking.** Macronutrients per serving barely change in cooking, except fat lost by draining or taken up by frying. Water loss changes only per-100 g. So:
  - per serving and whole recipe ignore cooking;
  - **per 100 g needs a measured final weight.** That is a new optional `Recipe.FinalWeightGrams`, entered by the author or an Admin (D7);
  - automatic yield factors (USDA cooking-yield tables, EuroFIR/Bognár, Fineli `EVREMAIN`) are **not** used for display in this round, because they are not reliable at recipe level;
  - in N5, Fineli's `EVREMAIN` can **suggest** a final weight in the editor, which the author or an Admin must confirm;
  - frying-oil uptake is not modelled. An unquantified "oil for frying" line is listed as excluded.

### 5.4 Status, confidence and display rounding

| Status (stored) | When | Shown |
|---|---|---|
| `High` | Every required line is calculable or negligible. Every mapping is Confirmed. Every conversion comes from a source or an Admin. | Value, no "≈" |
| `Medium` | Every line is calculable, but at least one mapping is only Suggested (deterministic high score or AI), or at least one conversion uses a default | "≈ value", "Estimated" tag |
| `Low` (partial) | 1–2 required non-negligible lines are excluded (unquantified, unmapped or no weight) and they are at most 25 % of the required lines | Recipe page only: "≈ value · doesn't include: oil for frying". **Not on cards**, not in JSON-LD (D5). |
| `Unavailable` | Anything worse | "Nutrition not available yet" (recipe page only) |

**Rounding:**
- Energy to the nearest 10 kcal (5 kcal when below 100).
- Grams: whole numbers from 10 g; 0.5 g steps below 10 g; "< 0.5 g" below that.
- No decimals beyond these, so no value looks more precise than the data.

**Plausibility guard.** These rows go to the Admin queue instead of being shown, until an Admin accepts them (`docs/nutrition-recipe-review-plan.md`):
- per-serving energy below 15 or above 2,500 kcal;
- whole-recipe energy density above 900 kcal per 100 g of summed ingredient mass;
- a single line contributing more than 80 % of the energy when its product is not the main one (for example 1 l of oil), only in recipes above 500 kcal per serving (calculator version 5).

### 5.5 Versioning and recalculation

- `NutritionCalculator.Version` (int) is bumped whenever a rule, a factor or a default changes.
- Each `RecipeNutrition` row stores the `CalcVersion` and an `InputHash`: lines + BaseServings + FinalWeight + the `UpdatedAt` of every involved product profile.

**Triggers:**

| Trigger | What happens |
|---|---|
| Recipe write (admin editor, user-recipe write, importer load) | Synchronous recalculation of that one recipe, in the same handler (milliseconds) |
| Product mapping, weight or density change | `ExecuteUpdate` marks the affected rows `IsStale` (through `RecipeIngredients.ProductId`). `NutritionRecalcWorker` (woken by the change, batches of 500; no polling since 2026-12-24) recalculates them and patches `CatalogueIndex` in memory. The daily job `POST /ops/jobs/nutrition-recalc` catches the rest. |
| Version bump | The worker recalculates every row with `CalcVersion < Version`. SuperAdmin can also trigger it (§6.4). |

- Every change of values appends a `RecipeNutritionHistory` row: old/new energy and status, trigger and version.
- History is pruned to the last 10 rows per recipe.

### 5.6 Servings verification (D6, user decision rev 5)

**Goal:** an independent second opinion on every AI-estimated serving count. Agreement keeps the value; disagreement corrects it. Nothing is hidden.

**Scope:**
- the 13,351 Kaggle recipes, except the 13 an Admin edited;
- the 62 gotvach recipes whose source had no `PortionsCount` and fell back to 4 (identified by `ExternalId` in the `MoiteRecepti` source DB) [V].

**Order of evidence:**
1. **Explicit yield in the source text (deterministic, no AI).** A regex over the original Kaggle title and instructions catches "Serves 6", "Makes 8 servings", "Yield: 12" and "6 portions". About 124 recipes [V].
   - "Makes about 1 cup" and similar volume yields are **not** servings and are ignored.
   - A number found this way wins over both models.
2. **Second model**, for everything else. It runs on a **different model family** from the original Gemma estimate, so the two are independent.
   - **Model: `openai/gpt-6-luna-pro:batch`** (user decision). It is already configured and batch-capable [V], and batch pricing makes 13k recipes cheap.
   - Sync retries use `openai/gpt-6-luna-pro`.
   - **The fallback must not be Gemma**, because that would make the check depend on the original estimator. With no other fallback, failed recipes stay `AiEstimated` and are retried on the next run.

**What the model gets** (data, never in the system prompt):
- the title;
- course and cuisine;
- the original ingredient lines with their US amounts;
- the first steps, cut to the existing limits;
- **two deterministic hints** from the nutrition calculation: the recipe's total energy (kcal) and total ingredient mass (g). For example, "4,800 kcal, 2.1 kg, dessert" is a strong signal for a 12-piece cake, not 4 servings.
  - This is why the check runs in **N3, after `calc-nutrition`**. Recipes whose nutrition is Unavailable are checked without the hints.
- **It does not get the current value**, so it cannot simply agree with it.

**What it returns** (strict JSON schema, validator):
- `servings`: a whole number from 1 to 50 (`ServingsScaler.MaxServings`);
- `evidence`: `explicit` / `quantities` / `typical`;
- `confidence`: `high` / `low`;
- a reason of 200 characters or fewer.
- Out-of-range values or unknown keys are rejected.

**The rule (as the user decided):**

| Case | Result | `Recipe.ServingsSource` |
|---|---|---|
| Explicit yield in the text | Set to that number | `SourceText` |
| Model value = current value | Keep | `AiVerified` |
| Model value ≠ current value | **Correct to the model's value.** The old value goes into the report and the history. | `AiCorrected` |
| Model failed after retries | Keep, and retry on the next run | stays `AiEstimated` |

**Effects of a correction:**
- `BaseServings` is updated and the recipe's nutrition is recalculated, because servings are part of the input hash.
- Amounts are not touched. They are the original recipe's amounts, which is correct: only the number of portions they make changes.
- Shopping lists and planner entries keep the user's chosen servings. Their amounts rescale against the corrected base, which is the intended fix. The app is pre-launch, so few real lists exist.
- **Re-imports must not undo it.** The CSV loader and the catalogue loader skip `BaseServings` when `ServingsSource` is `SourceText`, `AiVerified`, `AiCorrected` or `Admin` (like `AdminEditedAt`).
- The Admin recipe editor sets `Admin` when someone changes servings.

**Run, report, apply (importer, resumable, batch):**
- `verify-servings [--scope kaggle|gotvach-default|all] [--batch] [--dry-run]` stores the answers under `.local/importer/servings/`. It is paid once and is resumable.
- `--dry-run` writes `servings-report.csv`:
  - the agreement rate;
  - the distribution of corrections (for example 4 → 8);
  - the 50 largest changes.
- `apply-servings` writes the results in batches of 500.
- `export-servings` / `import-servings` copy them to `db/catalogue/servings.json`, keyed by `ExternalId`, so production gets the same corrections without paying again.
- The report is for information. Per the user's rule, corrections apply without a review gate.
- The one exception: if more than 50 % of recipes would change, the run stops before applying. That rate would point to a prompt or parsing bug, not to bad data.

**Cost** [U: refresh the prices in AI Management first; `AiModels` has no prices on dev today]:
- about 13,400 recipes × about 250 input tokens (ingredients, title, hints, prompt share at 25 recipes per call) and about 40 output tokens;
- so about **3.4 M input and 0.5 M output tokens**, one-off, at batch prices.

## 6. Database design (domain-data)

All new tables. **Nothing existing is changed**, except one nullable column on `Recipes`.

| Table | Key columns | Notes |
|---|---|---|
| `NutritionSources` | `Id` (smallint), `Code` (`usda-foundation`, `usda-sr`, `usda-fndds`, `fineli`, `ncpha`, `admin`), `Name`, `Licence`, `AttributionText`, `Url`, `ReleaseLabel`, `ImportedAt` | The attribution shown in the UI comes from here. |
| `FoodNutrition` | `Id` (Guid), `SourceId` FK, `SourceFoodId` (nvarchar 32), `State`, `EnergyKcal`, `SourceEnergyKcal`, `ProteinG`, `CarbohydrateG` (available), `FatG`, `FibreG`, `SugarsG`, `AlcoholG`, `SaltG`, `Citation` (Admin foods), `IsRetired`, `ImportedAt`, `UpdatedAt` | Unique `(SourceId, SourceFoodId)`. Per 100 g edible portion, all nullable `decimal(9,3)`. |
| `FoodNutritionNames` | `FoodNutritionId` FK, `Lang` (`Language`: Bg/En/Fi), `Name`, `IsAlias` | Source names for matching. Index on `(Lang, Name)`. Swedish Fineli names are not imported. |
| `FoodPortions` | `Id`, `FoodNutritionId` FK, `Description` (source text), `Unit` (`Unit?` mapped when recognisable), `Amount`, `GramWeight`, `MillilitreVolume` (when the measure is a volume) | Derived density = `GramWeight / MillilitreVolume`. |
| `ProductNutritionProfiles` | `ProductId` PK + FK (1:1 with `Products`), `FoodNutritionId` FK nullable, `MatchStatus` (`Unmatched`, `Suggested`, `Confirmed`, `NoMatch`), `MatchMethod` (`Exact`, `Synonym`, `Fuzzy`, `Ai`, `Admin`), `MatchScore` (0–100), `AiConfidence` (`high`/`low`), `AiReason` (≤ 200 chars), `IsNegligible`, `DensityGPerMl`, `DensitySource` (`Portion`, `Default`, `Admin`), `ReviewedBy` (no FK; cleared by the account eraser), `ReviewedAt`, `UpdatedAt`, `RowVersion` | A separate table keeps `Product` lean. The AI never overwrites `Confirmed`, the same rule as allergens. |
| `ProductUnitWeights` | `ProductId` + `Unit` PK, `GramsPerUnit`, `Source` (`Portion`, `TypicalPack`, `Admin`), `FoodPortionId` FK nullable, `Status` (`Suggested`, `Confirmed`) | Only for countable units. |
| `RecipeNutrition` | `RecipeId` PK + FK (cascade), `CalcVersion`, `InputHash` (binary 32), `Status`, `EnergyKcal`, `ProteinG`, `CarbohydrateG`, `FatG`, `FibreG`, `SugarsG`, `SaltG` (whole recipe at `BaseServings`), `BaseServings` (snapshot), `ExcludedJson` (≤ 2 KB: `[{position, productId, reason}]`), `LinesTotal`, `LinesCalculated`, `IsStale`, `NeedsReview`, `CalculatedAt` | Filtered index on `IsStale = 1`, index on `(Status)`. Whole-recipe values only; per serving is derived. |
| `RecipeNutritionHistory` | `Id`, `RecipeId` FK (cascade), `CalcVersion`, `Status`, `EnergyKcal`, `Trigger` (`Import`, `Edit`, `Mapping`, `Version`, `Admin`), `CalculatedAt` | Pruned to 10 rows per recipe. |
| `Recipes.FinalWeightGrams` | `int?` | New optional input. Enables per-100 g. |
| `Recipes.ServingsSource` | enum stored by name: `Source` (gotvach portions, user recipes), `AiEstimated` (default for Kaggle and the 62 defaulted gotvach rows), `SourceText`, `AiVerified`, `AiCorrected`, `Admin` | §5.6. A backfill in the migration sets `AiEstimated` for Kaggle and `Source` for the rest. The 62 gotvach rows are set by `verify-servings`. |

**Why it looks like this:**
- No duplication: names live once per source food, and products keep their own translations.
- Recipes keep their relationships. Nutrition hangs off `Recipe` and `Product` through 1:1 tables, so existing queries are untouched.
- Size estimate:
  - the full USDA generic sets plus Fineli are about 15k foods and about 60k portions [U] on dev;
  - in production only mapped foods (≤ 3k) are loaded;
  - `RecipeNutrition` is about 27k × ~150 bytes;
  - total ≪ 50 MB, which fits the 2 GB Basic tier.
- Migrations: `20261220_Nutrition_Foods`, `…_Nutrition_ProductProfiles`, `…_Nutrition_Recipe`.
- They are applied to `FridgeFork` **and** `FridgeFork_E2E` (project rule). The E2E seed adds a mapped and an incomplete nutrition recipe.

## 7. Backend implementation plan (application-api, domain-data)

### 7.1 Application (`Application/Nutrition/`, owned by application-api)
- `UnitToGrams`: pure. It takes the unit factors, density and unit weights and returns `(grams, conversionQuality)` or a reason it cannot.
- `NutritionCalculator`: pure, versioned. Input is recipe lines and product profiles; output is a `RecipeNutritionResult`. It carries **no I/O and no AI**, and every rule in §5 lives here.
- `NutritionRounding` and `EnergyFactors` (EU Annex XIV).
- Ports:
  - `IRecipeNutritionStore` (read/write/mark stale);
  - `INutritionProfileReader` (bulk profile snapshot for a recipe or for all of them);
  - `IFoodNutritionSearch` (admin candidate search).
- Handlers:
  - `RecalculateRecipeNutrition`, called by the admin recipe editor, the user-recipe writes and the importer;
  - `GetNutritionReviewQueue`, `ReviewProductNutrition`, `CreateAdminFood`, `GetRecipeNutritionExplain`, `RequestFullRecalculation`.
  - Each has a FluentValidation validator.
- **Recipe page:** `RecipeDetailDto` gains `Nutrition: RecipeNutritionDto?`:
  - `status`;
  - `perServing{energyKcal, proteinG, carbohydrateG, fatG, fibreG, sugarsG}`, rounded, null fields allowed;
  - `per100g` (null unless a final weight exists);
  - `excluded[{name, reason}]` in the request language;
  - `optionalExcluded`;
  - `sources[]` (attribution codes);
  - `calcVersion`, `calculatedAt`.
  - The reader joins the one `RecipeNutrition` row (no extra round trip). Unavailable/null when the feature is off (D3).
- **Cards:** `IndexedRecipe` gains `EnergyKcalPerServing` and `NutritionStatus`, loaded at warm-up. `RecipeCardDto` gains `energyKcalPerServing` (null unless High/Medium).
  - Planner, cookbooks, menus and Spin all get it through the existing card mapping.
  - `MenuTicket` gets a per-person menu total, summed client-side.
- **Capability:** `CanSeeNutrition` in `Capabilities.cs` (on `GET /me`), plus `FeatureSwitch` key `nutrition` so it ships **off** until the review gate (§11).

### 7.2 Api (application-api)

| Endpoint | Role | Purpose |
|---|---|---|
| `GET /api/v1/recipes/{slug}` | public | Adds `nutrition` |
| card-returning endpoints | as today | Add `energyKcalPerServing` |
| `GET /api/v1/admin/nutrition/products?status=&q=&page=` | Admin | Review queue, ranked by usage count |
| `GET /api/v1/admin/nutrition/products/{id}` | Admin | Profile, candidates (top 8 with key values), portions, recipes using it |
| `PUT /api/v1/admin/products/{id}/nutrition` | Admin | Confirm a match / NoMatch / negligible / density / unit weights (ETag) |
| `POST /api/v1/admin/nutrition/foods` | Admin | Custom food; citation required |
| `GET /api/v1/admin/recipes/{id}/nutrition` | Admin | Line-by-line explanation (computed on demand) |
| `POST /api/v1/admin/nutrition/recalculate` | SuperAdmin | Queue a full recalculation |

- Every admin write logs an AuditLog row: `nutrition.product-reviewed`, `nutrition.food-created`, `nutrition.recalculate`.
- Rate limits use the existing admin policy.
- Then `dotnet build` → `openapi/v1.json` → `generate:api`.
- **`NutritionRecalcWorker`** (Api/Nutrition): reads options lazily (`Nutrition:RecalcBatchSize`). It waits for a signal, and runs once after the catalogue index is loaded; it makes no DB call during the build, which runs `Program.cs` (project rule).

### 7.3 Persistence and importer (domain-data)
- Entities, configurations, the three migrations, stores, and the eraser clearing `ReviewedBy`.
- Importer verbs. All are resumable, idempotent and staged under `.local/importer/nutrition/`:
  - `import-nutrition-source --source usda-sr|usda-foundation|usda-fndds|fineli|ncpha --path <folder>`: parse, harmonise (§5.1), upsert by `(Source, SourceFoodId)`, and report counts and flagged energy mismatches;
    - Fineli: read the basic package as ISO-8859-1, `;`-separated, with decimal commas. Import `FOOD` rows as reference foods. Import `DISH` rows too, flagged as dishes: they are useful for prepared products such as "tomato puree" or "pesto", but never as raw ingredients. `foodaddunit` rows become `FoodPortions`.
  - `match-nutrition [--top N] [--only-missing] [--ai] [--batch]`: deterministic candidates; with `--ai`, the AI pick (§8). Writes Suggested; never touches Confirmed;
  - `derive-unit-weights [--top N]`: densities and countable weights from the matched food's portions, and from Reviewed `TypicalPack`. Writes Suggested;
  - `calc-nutrition [--all | --stale | --recipe <slug>]`: runs the same `NutritionCalculator` and prints the status distribution;
  - `verify-servings`, `apply-servings`, `export-servings` / `import-servings` (§5.6). The CSV and catalogue loaders leave `BaseServings` alone once `ServingsSource` is verified, corrected or Admin;
  - `nutrition-report`: coverage by status, top unmapped products by usage, top excluded lines, plausibility failures (CSV under `.local/`);
  - `export-nutrition-map` / `import-nutrition-map [--dry-run]`: Confirmed profiles + unit weights → `db/catalogue/nutrition-map.json`, keyed by `Product.ExternalId` (shop-hint/allergen pattern);
  - `export-nutrition-foods` / `import-nutrition-foods`: the trimmed `db/nutrition/foods.json` of mapped foods + portions + sources.
- `seed --profile e2e`: a few foods and profiles, one High recipe with a final weight, one Low recipe, one Unavailable recipe.

## 8. AI integration strategy (ai-integration)

**Where AI is and is not used:**

| Task | AI? | Why |
|---|---|---|
| Unit normalisation | **No** | Units are already an enum. Factors are fixed in code. |
| Multilingual matching | **Mostly no** | Products have reviewed EN names, BG source names and FI names, plus synonyms. Deterministic scoring against USDA EN, Fineli FI/EN and NCPHA BG/EN names, using the existing `TextFolding`, handles exact and near matches. |
| Ambiguous identification ("cream" → which fat %? "flour" → which type?) | **Yes, as a chooser only** | For products whose best deterministic score is below the auto-suggest threshold, the model gets the product names (bg/en/fi) and up to 8 candidate keys with names. It returns one candidate key or `none`, plus `raw`/`cooked`, `high`/`low` and a reason of 200 characters or fewer. |
| Servings check of AI-estimated recipes (§5.6) | **Yes, a second model** (user decision) | New feature key `verify-recipe-servings`, default `openai/gpt-6-luna-pro:batch` (not Gemma, which made the original estimate). It returns a whole number of servings; nutrition values are never asked for. Port `IRecipeServingsVerifier`, with the same shape, validator and fake pattern as the matcher. |
| Missing quantities ("salt to taste", "oil for frying") | **No** | Guessing amounts would be invented data. Negligible products cost nothing, and the rest are shown as excluded. |
| Piece weights and densities | **No numbers.** Optionally a chooser. | When a food has several portions ("small/medium/large onion"), the default is "medium". The AI may pick a portion key, never grams. |
| Calculation | **Never** | Deterministic only. |

**Design:**
- New feature key `match-product-nutrition` (sync) on the existing classification model, plus batch through the bulk route. The model is chosen by `IAiRouteProvider`. **No existing route or model changes**; missing routes are topped up with `AddMissingRoutesAsync`, as allergens were.
- `IProductNutritionMatcher`: the same shape as `IProductAllergenDrafter`:
  - `DraftAsync` / `SubmitAsync` / `PollAsync` / `DeleteBatchAsync`;
  - chunk of 50;
  - strict JSON schema;
  - the validator **rejects any key that was not offered** and any numeric field;
  - a fake (`FakeNutritionMatchRules`) for tests.
- User text never reaches the system prompt. Product names are data.
- **Cost estimate** [U: check against the prices in AI Management]:
  - about 3,000 products need the chooser (the rest auto-match or are long-tail Unmatched);
  - about 350 input tokens and about 40 output tokens each, so about 1.1 M input and 0.12 M output tokens;
  - **well under $10 once**, retries included. Batch mode halves it.
  - Ongoing cost is about 0: new products are rare, and they are matched by the same verb.

## 9. Frontend and UX plan (frontend)

**New shared UI (`web/src/ui/`):**
- `NutritionBadge`: "≈ 420 kcal" pill for cards and tickets. A "≈" prefix and an `Estimated` title for Medium. Hidden for Low and Unavailable.
- `NutritionPanel`: the recipe-page block:
  - **Headline:** kcal per serving.
  - **Scope switch:** `Per serving | Whole recipe | Per 100 g`. Per 100 g is disabled with a hint when there is no final weight.
  - **Breakdown:** an expandable table of the six nutrients with a simple macro-share bar (protein/carbs/fat as % of energy). It is collapsed by default on mobile and open on desktop.
  - **Status line:** "Estimated" / "Doesn't include: oil for frying, butter for greasing" / "Optional ingredients not included".
  - **"How we calculate":** a disclosure with the method, the estimate disclaimer and the source attribution: "Finnish Institute for Health and Welfare, Fineli (CC BY 4.0)" (THL's required credit), "USDA FoodData Central", "НЦОЗА, Българска база данни за състав на храните (09.2021)". Only the sources actually used in the recipe are listed. The same credit goes on the About page.
  - It follows the Kitchen design tokens and the `SummaryCard`/`Tabs` patterns. A design mock is added to `docs/design/kitchen/system/components/` first, since no nutrition component exists today.

**Placement:**

| View | What |
|---|---|
| Recipe page (`features/recipe/RecipeArticle`) | `NutritionPanel` next to the ingredients. It reacts to the existing servings stepper: whole recipe = per serving × servings, computed client-side, with no extra request. |
| `RecipeCard` (results, search, dashboard, cookbooks, menus, company, my recipes) | `NutritionBadge` in the meta line, after the time |
| Spin (`RecipeTicket`, `MenuTicket`) | Badge per recipe. `MenuTicket` shows "≈ 1,250 kcal per person" when all three courses are High/Medium. |
| Planner (`DayBlock`, `WeekMatrix`) | Phase N5: per-person day total when every entry has a value, otherwise "—". It is never a partial sum shown as a total. |
| Admin recipe editor, user recipe editor | Optional "Final weight after cooking (g)" field. Admin editor: a "Nutrition" tab with the explain view. |
| `/admin/nutrition` (new) | Review queue ranked by usage, a candidate table with key values, confirm / no match / negligible, unit weights and density, custom food with citation. It copies the `/admin/allergens` layout. |

**Rules:**
- All strings in `bg.json`/`en.json`/`fi.json`.
- `data-cy="nutrition-*"` on every interactive element and asserted region.
- No inline colours.
- Values are plain text.
- Numbers use the locale (`Intl.NumberFormat`: BG/FI decimal comma).
- Units: kcal and g in every language (EU convention).
- **SEO:** `recipeSeo.ts` adds `nutrition: NutritionInformation` (`calories`, `proteinContent`, ..., `servingSize: "1 serving"`) **only** for indexable recipes with status High (D9).
- **Accessibility:**
  - the panel is a `<section>` with a heading;
  - the scope switch is a radio group;
  - the table has real `<th>`;
  - "≈" has an accessible label ("approximately").

## 10. Migration of existing recipes

| Step | What | Who | Gate |
|---|---|---|---|
| M0 | Download USDA (FDC full CSV: Foundation, SR Legacy, FNDDS). **Fineli Release 20 is done** (19 Dec 2026, `.local/nutrition-sources/fineli-rel20/`). НЦОЗА PDF is on hand (`D:\AppsMy\DB_chemical_composition-09.2021.pdf`; no permission needed, user decision). Optional: send Appendix A for the `.xlsx`. | User / orchestrator | Files under `.local/nutrition-sources/` |
| M1 | `import-nutrition-source` for each source. Check the counts and the energy mismatch report. | domain-data | Under 2 % of foods flagged, else investigate |
| M2 | `match-nutrition --top 8214` (deterministic only). Auto-suggests matches scoring ≥ 90. | domain-data | Report: how many auto-suggested |
| M3 | `match-nutrition --ai --batch --only-missing --top 3000` | domain-data (paid calls, user OK) | All batches resolved |
| M4 | `derive-unit-weights --top 2000` | domain-data | Report: volume products without density, countable pairs without weight |
| M5 | **Admin review** of the top 1,000 products (≈ 93 % of lines). Estimated 8–10 h of reviewer time. | Admin (human) | D8 gate |
| M6 | `calc-nutrition --all`; `nutrition-report` | domain-data | Coverage targets (§13) |
| M6b | `verify-servings --scope all --batch` (paid, D12) → report → `apply-servings` → `calc-nutrition --stale` → `export-servings` | domain-data | Under 50 % changed (§5.6); all non-Admin Kaggle recipes are `SourceText`/`AiVerified`/`AiCorrected` |
| M7 | Plausibility queue: Admin fixes mappings or servings, or marks the recipe `NeedsReview` (hidden) | Admin | Queue empty for High/Medium |
| M8 | `export-nutrition-map`, `export-nutrition-foods` → commit. Production: `import-nutrition-foods`, `import-nutrition-map`, `calc-nutrition --all`. | domain-data / deploy | Production report matches dev |

**How each case is handled:**

| Case | Handling |
|---|---|
| All quantities present and mapped | High or Medium automatically |
| Missing quantities | Negligible products are ignored. Others make the recipe Low (≤ 2 lines) or Unavailable. **Never filled in by AI.** An Admin can edit the recipe (it is recalculated on save). |
| Ambiguous ranges | Midpoint |
| Unmatched products | Reported by usage. The long tail stays Unmatched, and its recipes stay Unavailable until reviewed (N5). |
| BG / EN / FI recipes | **The calculation is language-independent**, because lines are product ids. Language only affects matching (names) and display (excluded-line names). |
| Manual correction | `/admin/nutrition` for products, the recipe editor for lines, servings and final weight, and the explain view to see why. Every change is audited and recalculated. |
| Batching and retries | Importer stages are resumable (state JSON) and idempotent (natural keys). AI uses the existing retry → fallback-model → batch flow. The worker retries stale rows on its next tick. A recipe that throws is logged with its id and skipped, never blocking the batch. |

## 11. Phased roadmap, owners and gates

Work happens on `feature/nutrition`, in the main checkout, one .NET agent at a time (worktree isolation is broken). qa-test runs at the end of each phase. Every agent runs only the tests it touched.

| Phase | Waves (owner) | Depends on | Gate |
|---|---|---|---|
| **N0 Decisions and data** | §14 answered; source files downloaded; NCPHA email sent (user) | — | Approval |
| **N1 Data foundation** | W1 domain-data: entities, migrations (both DBs), `import-nutrition-source` for USDA + Fineli + НЦОЗА, `extract-ncpha` + the checked CSV (§3.6), the carbohydrate-method check, harmonisation, stores, E2E seed. W2 application-api: `UnitToGrams`, `EnergyFactors`, `NutritionCalculator`, rounding (pure). | N0 | Sources loaded; calculator unit tests green |
| **N2 Matching + review** | W3 ai-integration: `IProductNutritionMatcher` + fake + route. W4 domain-data: `match-nutrition`, `derive-unit-weights`, export/import, report. W5 application-api: admin endpoints, audit, OpenAPI. W6 frontend: `/admin/nutrition`. W7 qa-test. | N1 | **Top 1,000 products Confirmed** (human, D8) |
| **N3 Calculation live (dark)** | W8 domain-data: `RecipeNutrition` store + `calc-nutrition`. W8b ai-integration + domain-data: servings verification (§5.6, M6b). W9 application-api: recalculation in the write handlers, worker, recipe DTO, card fields, capability, feature switch `nutrition` = off. W10 qa-test, including the gold-set accuracy check. | N2 | Accuracy and coverage criteria in §13 |
| **N4 UI** | W11 frontend: `NutritionBadge`, `NutritionPanel`, cards, Spin tickets, final-weight fields, JSON-LD, i18n. W12 qa-test: component + E2E + visual baselines (container). | N3 | Cypress green → **switch on** |
| **N5 Long tail and extras** | Review of products 1,001–2,000, planner day totals, Low/Unavailable reduction through Admin fixes, salt display (D10) | N4 | Coverage target 2 |

**Priority:**
1. N1–N3: correctness.
2. N4: visible value.
3. N5: coverage.

N2 W3 (AI) and W4 (importer) touch different owners, but run them one after the other (one .NET agent at a time).

## 12. Testing and validation plan (qa-test)

**Unit (xUnit, `Application.Tests`):**
- `UnitToGrams`: every `Unit`; ranges; missing density or weight → a reason, not 0.
- `EnergyFactors`: the EU factors; USDA carbs-by-difference → available carbs; floor at 0.
- `NutritionCalculator`:
  - sums;
  - optional lines excluded;
  - negligible no-amount lines;
  - null nutrients and the 10 % rule;
  - each status boundary (High/Medium/Low/Unavailable);
  - per serving invariant across servings 1..50;
  - per 100 g only with a final weight;
  - version and input hash change detection.
- `NutritionRounding`: the 100 kcal boundary, 10 g / 0.5 g / "< 0.5".
- Plausibility rules.
- Validators for every new command.

**Matching (`Importer.Tests`, `Application.Tests`):**
- Deterministic scorer fixtures in all three languages:
  - BG "краве сирене", "кисело мляко", "олио";
  - FI "rahka", "ruisjauho";
  - EN "all-purpose flour".
- Synonyms and plurals.
- The threshold behaviour.
- AI validator: unknown keys dropped; numbers rejected; Confirmed never overwritten.
- Fake matcher determinism.

**Importer:**
- USDA/Fineli parsers on trimmed fixture files: harmonisation, the energy mismatch flag, idempotent re-run, resume after an interrupted batch.
- Export/import round-trip by `ExternalId`.
- Servings (§5.6):
  - the explicit-yield regex: "Serves 6" counts, "Makes about 1 cup" does not;
  - the agree / correct / failed rule table;
  - the 50 % stop;
  - the validator rejects values outside 1–50 and unknown keys;
  - the fake verifier is deterministic;
  - after `apply-servings`, a re-run of `import-csv` and of the catalogue loader keeps `BaseServings`;
  - a correction marks the recipe's nutrition stale.

**Integration (WebApplicationFactory + Testcontainers or the native instance):**
- Recipe page `nutrition` shape per status.
- Cards carry kcal only for High/Medium.
- An admin review writes AuditLog and marks recipes stale, the worker recalculates and the index is patched.
- Authorization: guest/User → 401/403 on admin endpoints; Admin vs SuperAdmin on recalculate.
- Feature switch off → no nutrition.
- No external HTTP and no AI calls on the request path (the fake asserts zero calls).

**Performance:**
- `calc-nutrition --all` on the dev DB (27k recipes): under 60 s, with peak memory under 500 MB.
- Recipe endpoint p95 grows by under 5 ms (joined row).
- Index warm-up grows by under 10 %.
- The worker handles a 2,000-recipe fan-out (one product change) in under 30 s.

**Frontend:**
- Cypress component: `NutritionBadge` and `NutritionPanel` in every status, the scope switch, servings change, the per-100 g disabled state, BG/FI number format, mobile collapse, a11y names; visual snapshots.
- E2E (seeded): guest recipe page panel; cards with badge; Spin ticket; admin confirms a product → the recipe value changes after recalculation; final weight entered → per 100 g appears.

**Accuracy gold set (acceptance, not CI):**
- 60 recipes: 20 gotvach, 20 Kaggle and 20 chosen for tricky units (cups, pieces, cans).
- Calculated by hand, by a person, from the same reference foods with weighed conversions.
- Kept as `tests/fixtures/nutrition-gold.json` [U: who prepares it, D8].

## 13. Acceptance criteria (measurable)

**N1:**
- USDA SR Legacy + Foundation + FNDDS and Fineli are loaded.
- Fewer than 2 % of foods have an energy mismatch above 10 % that is not explained.
- Calculator unit coverage is at least 95 % of lines in `Application/Nutrition`.

**N2:**
- At least 1,000 top products are Confirmed (or NoMatch / negligible).
- At least 95 % of the ingredient lines of those products have a usable conversion.
- Zero AI outputs with a non-offered key reach the DB.

**N3:**
- Gold set, High/Medium recipes: median absolute energy error ≤ 10 %, 90th percentile ≤ 20 %; protein/fat/carbs median error ≤ 15 %.
- Coverage of listed recipes: High + Medium ≥ 55 %, and High + Medium + Low ≥ 70% [U: baseline after M6; adjust with the user].
- The plausibility queue is empty for shown values.
- Zero external or AI calls at request time.
- Servings: every non-Admin Kaggle recipe and the 62 defaulted gotvach recipes have `ServingsSource` `SourceText`, `AiVerified` or `AiCorrected`.
  - The report records the agreement rate.
  - A re-run of `import-csv` leaves every corrected value in place (test).

**N4:**
- Every surface in §9 shows values per the status rules.
- Servings change updates the whole recipe without a request.
- All new strings exist in bg/en/fi (`check-i18n` green).
- Lint, typecheck, component and E2E specs green.
- JSON-LD only on High + indexable recipes.

**N5:**
- High + Medium ≥ 75 % after products 1,001–2,000 are reviewed [U].

## 14. Decisions needing your approval

| # | Question | Recommendation |
|---|---|---|
| D1 | Which sources? | **Fineli Release 20 (primary) + USDA (gap filler)** now (rev 2; was "USDA primary"). Matching tries Fineli first; USDA candidates are offered when Fineli has none or only a dish. **НЦОЗА 09.2021 is used for Bulgarian specialities. Decided by the user (rev 4): free to use, no written permission, credited to НЦОЗА.** It is extracted from the PDF once (§3.6). Appendix A (the `.xlsx` and the carbohydrate method) is optional. Open Food Facts not in this round. |
| D2 | Energy: the source's value or computed from macros with the EU factors? | **EU factors for every source** (consistent, and NCPHA has no energy). Keep the source value for QA. |
| D3 | Who sees nutrition? | **Everyone, guests included** (SEO value, parity with competitors). Possible later premium extras: planner day totals and menu nutrition sheets for Pro+/Business. |
| D4 | Show values based on AI- or auto-suggested matches before Admin review? | **Yes, labelled "Estimated" (Medium)**, but only after the top-1,000 review gate. Long-tail suggestions still count as Medium. |
| D5 | Partial recipes (1–2 excluded lines)? | Recipe page only, with the excluded list. **Never on cards or in JSON-LD.** |
| D6 | Kaggle servings were AI-estimated. | **Decided by the user (rev 5):** a second model re-checks them (§5.6). Agreement keeps the value; disagreement corrects it; nothing is hidden or capped. **Model: GPT, `openai/gpt-6-luna-pro:batch`** (user decision, 19 Dec 2026). |
| D7 | Per 100 g? | Only with a measured final weight (new optional field for authors and Admins). No automatic yield factors in this round. |
| D8 | Review effort | An Admin confirms the top 1,000 products (about 8–10 h), and someone prepares the 60-recipe gold set (about 6 h). Who? |
| D9 | Recipe JSON-LD `nutrition`? | Yes, for High + indexable recipes only. |
| D10 | Salt as a 7th value? | Store it now (free from sodium), display it in N5. EU labels include salt. |
| D11 | BG cup sizes | Confirm TeaCup 200 ml, CoffeeCup 100 ml, Glass 250 ml (already in the `Unit` docs) as calculation factors. |
| D12 | Paid AI runs: the matching in M3 (under $10) and the servings check in M6b (about 3.4 M + 0.5 M tokens at batch prices) | OK to run both on the real provider (it is the importer's user-secrets default)? Prices are confirmed in AI Management before each run. |

## 15. Effort, costs, risks

### 15.1 Estimated effort (agent-days, sequential waves)

| Owner | Work | Days |
|---|---|---|
| domain-data | Entities, 3 migrations, 3 source parsers (USDA, Fineli, НЦОЗА CSV) + harmonisation, the НЦОЗА PDF extractor and its checks (1.5–2 d of the total), match/derive/calc/report/export verbs, `ServingsSource` + the servings verify/apply/export verbs and loader guards (about 1.5 d), seed | 9–11.5 |
| ai-integration | Matcher port + servings verifier port: prompts, schemas, validators, fakes, routes | 2–3 |
| application-api | Calculator suite, handlers, admin endpoints, worker, DTOs, capability, OpenAPI | 5–6 |
| frontend | Design mock, two UI components, 6 surfaces, admin page, editor fields, JSON-LD, i18n | 5–7 |
| qa-test | Unit, importer, integration, component, E2E, performance, gold-set harness | 5–6 |
| **Total** | | **≈ 27–34 agent-days**, plus human review (§14 D8) and a person checking the mapped НЦОЗА rows against the PDF (about 3–4 h) |

### 15.2 Costs

| Item | One-off | Monthly |
|---|---|---|
| USDA, Fineli data | €0 | €0 |
| НЦОЗА | €0 (user decision: free to use). EuroFIR pay-per-view (€20–75) is not needed. | — |
| AI matching | < $10 [U] | ≈ €0 |
| AI servings check | about 3.4 M input + 0.5 M output tokens at batch prices, one-off [U: prices from AI Management] | €0 (new recipes get servings from their author or an Admin) |
| Database | Fits the current Basic 2 GB (+ < 50 MB) | €0 extra |
| Compute | In-process worker; no new service | €0 extra |
| External API calls | None at runtime | €0 |

### 15.3 Risks and limitations

| # | Risk | Mitigation |
|---|---|---|
| R1 | Wrong match (for example "cream" → 35 % fat vs 10 %) skews many recipes | Review is ranked by usage; candidate values are shown side by side; the plausibility guard; the explain view |
| R2 | Volume → mass errors (flour, sugar, grated cheese) | Densities come from source measures only; water-like default only; the share of lines on a default is shown in the report |
| R3 | Kaggle servings are AI-estimated, so per-serving values can be off by ×2 | Second-model check with deterministic energy/mass hints and explicit-yield override (§5.6); plausibility guard; Admin servings fix. Residual: when both models are wrong in the same way, the plausibility guard is the last check. |
| R4 | Unquantified oil and fat understate energy | Listed as excluded; Low status; never on cards |
| R5 | BG specialities missing in USDA/Fineli | НЦОЗА first for Bulgarian specialities (rev 4); Fineli analogues; cited Admin foods |
| R6 | Carbohydrate definitions differ (US vs EU) | Harmonised at import (§5.1) and unit-tested |
| R7 | НЦОЗА usage terms: no licence is stated and the PDF carries copy-protection flags. The user has decided the data is free to use (rev 4). | Credit НЦОЗА everywhere. Publish only calculated recipe values, never the table. The `ncpha` source can be switched off (re-point mappings to Fineli/USDA, recalculate) if НЦОЗА ever objects. |
| R13 | PDF extraction errors (shifted columns, joined names) | Word-position extraction, the validation gates and a human check of every mapped row (§3.6); the `.xlsx` removes the risk if НЦОЗА sends it |
| R8 | Users treat values as exact or medical | "Estimate" wording, rounding, the disclosure, no claims; Business-plan disclaimer: not for labelling |
| R9 | Fineli bot check blocks automation | **Resolved for Release 20:** the user downloaded it by hand. The trimmed foods file is committed, so production never needs the site. |
| R12 | Fineli data dates from 2019 and reflects Finnish market averages | Generic foods change slowly. When a new release appears, re-import it and let R10 re-flag the changed mappings. Prefer USDA or an Admin food when a Finnish average clearly does not fit Bulgaria (for example local cheeses). |
| R10 | Source updates change values silently | Releases are recorded in `NutritionSources`; a re-import re-flags mappings whose values moved by more than 5 % for review; `CalcVersion` and history |
| R11 | ODbL contamination if OFF is added later | Kept as a separate database, never merged (§3.3) |

### 15.4 Alternatives considered

| Alternative | Why not |
|---|---|
| Commercial nutrition APIs (Edamam, Spoonacular, FatSecret) | Per-call fees, terms usually forbid storing results, a vendor lock-in, and text parsing we don't need |
| AI-estimated nutrition | Violates the "no invented values" rule; not reproducible |
| Parsing free-text ingredient lines | Unnecessary: lines are already product ids |
| Live USDA/Fineli API lookups | Rate limits, latency and an outage risk for no benefit; the data changes rarely |
| Automatic yield factors for per 100 g | Not reliable at recipe level; misleading precision |

## 16. Sources (accessed 19 Dec 2026)

- [FoodData Central API Guide](https://fdc.nal.usda.gov/api-guide): CC0 / public domain, 1,000 requests per hour per IP, data.gov key.
- [FoodData Central Download Datasets](https://fdc.nal.usda.gov/download-datasets): CSV/JSON bulk downloads.
- [FoodData Central data dictionary](https://fdc.nal.usda.gov/portal-data/external/dataDictionary): `food_portion` measures and portions in grams.
- [FNDDS 2021–2023 documentation](https://ars.usda.gov/ARSUserFiles/80400530/pdf/fndds/2021_2023_FNDDS_Doc.pdf): portion weights.
- [USDA Table of Nutrient Retention Factors, Release 6](https://catalog.data.gov/dataset/usda-table-of-nutrient-retention-factors-release-6-2007) and [USDA Cooking Yields for Meat and Poultry](https://catalog.data.gov/dataset/usda-table-of-cooking-yields-for-meat-and-poultry): not used for display (§5.3).
- [Fineli open data (THL)](https://fineli.fi/fineli/en/ohje/19), [Fineli on Suomi.fi](https://www.suomi.fi/services/finnish-food-composition-database-fineli-the-national-institute-for-health-and-welfare-thl/cbc1b926-a496-42b9-8a66-5e3e9ef638e4), [University of Helsinki: Fineli licence CC BY 4.0](https://www.helsinki.fi/en/infrastructures/climate-smart-food-and-nutrition/services/food-consumption-and-nutrient-intake), [Fineli Release 16 descript.txt mirror](https://github.com/mafredri/fineli-sql/blob/master/data/Fineli_Rel16_open/descript.txt). fineli.fi itself returned a bot check to automated access.
- [NCPHA home page](https://ncpha.government.bg/) and [NCPHA "База данни за състав на храни" PDF, 09.2021](https://ncpha.government.bg/uploads/main-activities/DB_chemical_composition-09.2021.pdf): 828 foods, 37 components, BG + EN names, no energy column, added sugar only. The local copy supplied by the user was assessed on 19 Dec 2026 (§3.6): it is encrypted (copy/change/print disallowed) and was printed from an `.xlsx`.
- [EuroFIR food composition databases](https://www.eurofir.org/food-information/food-composition-databases/) (Bulgaria "not publicly available", via FoodEXplorer) and [EuroFIR pay-per-view](https://www.eurofir.org/why-join-eurofir-aisbl/pay-per-view/).
- [Open Food Facts API introduction](https://openfoodfacts.github.io/openfoodfacts-server/api) and [OFF API conditions](https://support.openfoodfacts.org/help/en-gb/12-api-data-reuse/94-are-there-conditions-to-use-the-api).
- [Swedish Food Agency food composition data](https://www.livsmedelsverket.se/en/about-us/open-data/food-composition-data/) and [Matvaretabellen API](https://www.matvaretabellen.no/en/api/): alternatives.
- Regulation (EU) No 1169/2011, Annex XIV: energy conversion factors.
- THL, "Fineli – food composition data files: Instructions for data files" (10 Dec 2024), and "Fineli – Nutrient factors included in Fineli packages", Release 20 (27 Jun 2019). Supplied by the user (`D:\AppsMy\Fineli_data_file_instructions.pdf`, `D:\AppsMy\Fineli_nutrient_factors.pdf`). They cover file layout, edible-portion basis, the EU energy coefficients, `CHOAVL`, salt = 2.548 × Na, and the CC BY 4.0 licence with its attribution wording.
- Fineli Release 20 open-data packages (basic, 74-nutrient, R40), measured locally on 19 Dec 2026 (§3.5).

## Appendix A. Optional request to НЦОЗА (the user sends it)

This is **optional** (rev 4: no permission is needed). Send it only to save the 1.5–2 days of PDF extraction and to settle the carbohydrate method. The user fills in the sender details and finds the right address on ncpha.government.bg (the food chemistry or nutrition department). Nothing has been sent.

> **Относно:** Българската база данни за състав на храните (09.2021): оригинален файл и уточнение
>
> Уважаеми колеги,
>
> Разработваме FridgeFork — уеб приложение с рецепти на български, английски и фински език. Бихме искали да показваме приблизителни хранителни стойности на рецептите (енергия, белтъчини, въглехидрати, мазнини, фибри) за порция, изчислени от състава на съставките.
>
> За типичните български храни (бяло саламурено сирене, кашкавал, кисело мляко, луканка, лютеница и др.) използваме Вашата база данни от септември 2021 г. и посочваме източника: „Национален център по обществено здраве и анализи, Българска база данни за състав на храните (09.2021)". Самата таблица не публикуваме; показваме само изчислени стойности за рецепти. Бихме Ви помолили за:
>
> 1. **Оригиналния файл във формат .xlsx**, ако е възможно, за да избегнем грешки при преписване от PDF.
> 2. **Уточнение за компонента „въглехидрати, общи" (CHO):** изчислени ли са като разлика или като усвоими въглехидрати (без фибри)? Означава ли стойност 0 „няма" или „не е анализирано"?
> 3. Дали е предвидена по-нова версия на базата данни.
>
> Благодарим Ви предварително. С удоволствие ще отговорим на въпроси или ще споделим как ще бъдат представени данните.
>
> С уважение,
> [Име], [длъжност]
> FridgeFork, [фирма / ЕИК], [имейл], [телефон]
