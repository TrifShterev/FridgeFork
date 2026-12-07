# FridgeFork blog — article drafts and placement map

Working drafts for the blog planned in the SEO plan (Wave 3). English drafts are the master copies. The Bulgarian and Finnish versions are written from them by native writers. They are adapted rather than translated word for word, and each gets its own slug. The two market-only articles are drafted in English but are published in one language only.

```
docs/blog-drafts/
├─ README.md                      this file: where every article appears
├─ REVIEW.md                      approval checklist per article and language (BC5)
├─ authors.json                   proposed author entry (same schema as web/content/blog/authors.json)
├─ en/{slug}.md                   17 English masters
├─ bg/{bg-slug}.md                17 BG adaptations + the BG-only market article (BC4)
├─ fi/{fi-slug}.md                17 FI adaptations + the FI-only market article (BC4)
├─ market-fi/{slug}.md            superseded English working draft of the FI market article
├─ market-bg/{slug}.md            superseded English working draft of the BG market article + find-bulgarian-classics.sql
└─ images/
   ├─ {id}.webp                   hero, 1200 × 800
   ├─ {id}-og.jpg                 Open Graph image, 1200 × 630
   ├─ source/{photo-slug}.jpg     original downloads (not published)
   └─ CREDITS.md                  photo title, source, licence, date accessed
```

**Language versions are linked by `id`**: every BG and FI adaptation keeps the EN master's `id`, and the file name is its native slug. The frontend parser already builds hreflang from `id`, so no extra `translationOf` field is needed. The two market articles have ids that exist in one language only, so they get no hreflang pair.

When the blog code exists (SEO plan Wave 3, now W9), `frontend` copies each file to `web/content/blog/{lang}/{slug}.md`, the images to `web/public/images/blog/`, and `authors.json` to `web/content/blog/authors.json`. The `# PLACEMENT` block at the top of each file is a set of YAML comments, which gray-matter ignores. It doesn't need to be removed.

Every article has `draft: true`. The user approves each one in `REVIEW.md`; the orchestrator flips `draft` on the approved ones (BC5).

---

## 1. Article list and waves

The waves are updated from the spreadsheet. A code check showed that **Spin the Fork, the Meal planner, Cookbooks, custom menus and auto-built menus are already built**, so D1, D3, D4 and E1 move up to Wave 2.

| ID | Slug (EN) | Main? | Wave | Planned date | Feature(s) |
|---|---|---|---|---|---|
| A1 | `what-to-cook-with-whats-in-your-fridge` | **Main** | **Starter 3** | 2026-12-01 | Fridge, recipes, menus |
| C1 | `how-to-stop-wasting-food` | **Main** | **Starter 3** | 2026-12-02 | Fridge, expiry, shopping list, planner |
| C2 | `best-before-vs-use-by` | – | **Starter 3** | 2026-12-03 | Expiry dates |
| F1 | `manage-restaurant-kitchens` | **Main** (group "For business") | Business (can go live before launch) | 2026-12-04 | Company accounts |
| A2 | `pantry-staples-list` | – | Wave 1 | 2026-12-08 | Fridge (pantry staples) |
| A3 | `how-to-organize-your-fridge` | – | Wave 1 | 2026-12-10 | Fridge, expiry, extra fridges |
| B3 | `fridge-photo-privacy` | – | Wave 1 | 2026-12-12 | SnapMyFridge |
| B1 | `ai-food-photo-test` | – | Wave 2 | 2026-12-15 | SnapMyFridge |
| B2 | `fridge-photo-tips` | – | Wave 2 | 2026-12-17 | SnapMyFridge |
| C3 | `use-it-up-recipes` | – | Wave 2 | 2026-12-19 | Expiry, recipes |
| D1 | `what-should-i-eat-tonight` | – | Wave 2 | 2026-12-22 | Spin the Fork (Ring the bell) |
| D3 | `meal-planning-for-beginners` | **Main** | Wave 2 | 2027-01-05 | Meal planner, shopping list |
| D4 | `three-course-menus-from-your-fridge` | – | Wave 2 | 2027-01-07 | Auto-built menus, menus you build |
| E1 | `organize-your-recipes` | – | Wave 2 | 2027-01-12 | My Kitchen, Cookbooks |
| D2 | `dinner-roulette-family-night` | – | Wave 3 | 2027-01-19 | Spin the Fork, menus, ratings |
| D5 | `budget-meal-plan` | – | Wave 3 | 2027-01-21 | Shopping list, planner |
| E2 | `digitize-family-recipes` | – | Wave 3 | 2027-01-26 | My recipes |
| E3-FI | `market-fi/finnish-classics-from-your-fridge` | – | Wave 3 | 2027-02-02 | Recipes (FI only), **now "Nordic classics"** |
| E3-BG | `market-bg/bulgarian-classics-from-your-fridge` | – | Wave 3 | 2027-02-04 | Recipes (BG only), **gotvach.bg exception** |
| G1 | `kitchen-features-for-food-businesses` | – (under F1) | B2B round | 2026-12-06 (published) | Company accounts, extra fridges, planner, cookbooks, shopping list + shop handoff, SnapMyFridge, ratings |
| G2 | `from-shopping-list-to-local-markets-and-suppliers` | – (under F1) | B2B round | 2026-12-06 (published) | Shopping list, Smart Shopping Basket (shop handoff), wholesale access |
| G3 | `connect-local-food-markets-to-fridgefork` | – (under F1) | B2B round | 2026-12-06 (published) | Shop/market integration levels, partner pitch |

`date` = `updated` = the planned date. If an article is approved later, the orchestrator moves both to the real publish date.

**Change from the plan:** "My Kitchen" in the app is the personal area with **Recipes, Menus, Cookbooks and Planner** tabs, not the pantry. So:
- A2 is about pantry staples. It explains which basics FridgeFork treats as available and marks **Pantry** on recipes.
- My Kitchen is covered by E1.

---

## 2. Where each part appears on the article page

The article template places these elements in a fixed order. Each one comes from the article's metadata, so there is no HTML in the Markdown.

| # | Element | Source | Mobile | Desktop |
|---|---|---|---|---|
| 1 | Breadcrumbs: Home › Blog › Article | template | top, one line, truncates | top |
| 2 | H1 | `title` | | |
| 3 | Summary line | `description` | under the H1 | under the H1 |
| 4 | Author · updated date · reading time | `author`, `updated`, computed | | |
| 5 | Hero image | `image`, `imageAlt` | full width | text-column width, `fetchpriority="high"` |
| 6 | **Key takeaways** box | `takeaways[]` | before the body | before the body |
| 7 | Contents | H2s of the body | collapsible "In this article" | sticky in the side column |
| 8 | Body | Markdown | | |
| 9 | Inline feature card | the body link whose URL equals `cta.href` | at that spot in the body | same |
| 10 | Recipe cards (2–4) | `recipes[]` | 1 column | 2 columns |
| 11 | FAQ (visible) + `FAQPage` | `faq[]` | accordion | accordion |
| 12 | End feature card | `cta` | full width | full width |
| 13 | Related articles (3) | same `pillar`/`tags` | 1 column | 3 columns |
| – | "Open in FridgeFork" bar | `cta` | appears after ~50% scroll, can be dismissed | not shown (side column has the card) |

**Before launch**, every `cta.href` and body link that points into the closed app (`/fridge`, `/dashboard`, `/shopping-list`, `/my-recipes/...`) is rewritten by the template to `/{lang}/snap-my-fridge` (`web/src/blog/ctaHref.ts`). Hub links (`/recipes/cuisine/*`, `/recipes/course/*`) stay as they are. After launch, the real link is used.

### Metadata fields

| Field | From | Notes |
|---|---|---|
| `id`, `title`, `description`, `date`, `updated`, `author`, `image`, `tags` | SEO plan | `id` links the language versions (hreflang) |
| `draft` | **new (2026-11-22)** | `true` on every draft; drafts stay out of the index, sitemaps and hreflang |
| `seoTitle` | new | ≤ 60 characters, brand last. `title` is the H1 and can be longer |
| `imageAlt` | new | Describes the actual photo. Localized |
| `ogImage` | **new (2026-11-22)** | `/images/blog/{id}-og.jpg`, 1200 × 630. **`frontend`: not read by the parser yet**; use it for `og:image` (fallback: `image`) |
| `features[]` | new | Chooses the CTA card and is sent with `blog_cta_click` in GA |
| `pillar` | new | `true` for a main article; otherwise the main article's `id`. `false` for articles that sit outside the groups |
| `takeaways[]`, `faq[]` | new | Rendered in slots 6 and 11 |
| `recipes[]` | new | Indexable recipe slugs only; the SEO HTML check verifies them |
| `allowNonIndexableRecipes` | new | `true` on E3-BG only (owner exception 2026-11-19) |
| `cta { feature, label, href }` | new | Slots 9, 12 and the mobile bar |

All 19 drafts pass the length checks (re-checked 2026-11-22): `seoTitle` ≤ 60 characters ending in "| FridgeFork", and `description` 150–160 characters.

---

## 3. Where articles appear on the public site

These pages are prerendered and crawlable, so the links pass ranking value.

| Place | What appears | Articles |
|---|---|---|
| **Landing page** `/{lang}` (guests), "From the blog" section after "How FridgeFork works" | 3 cards | Before launch: A1, C1, C2. At launch: swap C2 for D3 |
| **Footer**, every public page | "Blog" link | `/{lang}/blog` |
| **Blog index** `/{lang}/blog` | Main articles featured at the top, then all posts newest first, 12 per page | all |
| **SnapMyFridge landing** `/{lang}/snap-my-fridge` | "How accurate is it?" → B1 · FAQ "What happens to my photo?" → B3 · "Tips" → B2 · "Before you scan" → A3 | B1, B2, B3, A3 |
| **Pro / plans page** `/{lang}/pro` | Small "Learn more" link per comparison row: Meal planner → D3, Cookbooks → E1, Menus you build → D4, SnapMyFridge photos → B1, Extra fridges → A3. Line under the table: "Running restaurant kitchens? Company accounts" → F1 | D3, E1, D4, B1, A3, F1 |
| **About page** | Mission section: one link | C1 |
| **Contact page** `/{lang}/contact#partners` | Partners block, item "Restaurants and professional kitchens": "How company accounts work" | F1 |
| **Footer** (optional) | "For business" | F1 (later: a /for-business landing page) |
| **Privacy page** | SnapMyFridge section: "In plain words" | B3 |
| **Diets page** `/{lang}/diets` | Under the diet cards: "Not sure what to cook?" | A1 |
| **Recipe hubs** | One "From the blog" card per hub, chosen by topic | C3 on `course/starter` (soups) and `course/main` (egg dishes); E3-FI on `/fi/recipes/cuisine/nordic` only; E3-BG on `/bg/recipes/course/main` only (there is **no** Bulgarian cuisine hub: see section 6) |
| **`llms.txt`** | Main articles plus B1, C2 | A1, C1, D3, F1, B1, C2 |

### `manage-restaurant-kitchens` (F1) at a glance

| Direction | Where |
|---|---|
| Linked **from** | Contact `/{lang}/contact#partners` (partners block) · Pro `/{lang}/pro` (line under the table) · Company area → Overview help link and Company → Shopping list help link (section 4) · C1 (one line before the sources) · footer "For business" (optional) · `llms.txt` |
| Links **to** | `/{lang}/contact#partners` (CTA, inline + end card + mobile bar) · `/{lang}/pro` · `/{lang}/privacy` · C1 · A3 · `/{lang}/recipes/course/side` |

---

## 4. Where articles appear inside the app

The app's screens are `noindex`, so these links don't help ranking. They help users at the moment they need the answer, and they bring readers to the blog. Use plain `<a>` links to the prerendered article (full page load is fine). The i18n key shows where in the UI each link goes. Labels updated to the Kitchen redesign on 2026-11-22.

| Screen | When it shows | Link text (EN) | Article |
|---|---|---|---|
| My fridge | Fridge is empty (`fridge.empty`) | "Not sure where to start?" | A1 |
| My fridge | Expiry date editor open (`fridge.expiry.add`) | "What do these dates mean?" | C2 |
| My fridge | Any product shows "Expired" (`fridge.expiry.expired`) for the first time | "How to waste less" | C1 |
| My fridge | *Use these first* lists a product for today or tomorrow (`fridge.useFirst.*`) | "Ideas for food that needs using" | C3 |
| My fridge | Help next to the expiry feature | "Keep food fresh longer" | A3 |
| Suggestions | Empty (`results.emptyTitle`) | "How to cook from what you have" | A1 |
| Suggestions | Fewer than 6 products (`results.menusHint`) | "Which basics are worth keeping?" | A2 |
| Suggestions | Under the menu list (`results.menusSub`) | "How menus are built" | D4 |
| Suggestions | Next to *Spin 3 recipes* / *Spin 3 menus* (`spin.recipes`, `spin.menus`) | "How spinning works" | D1 |
| Suggestions | Spin used up (`results.spinExhausted`) | "Out of ideas? Try this" | D1 |
| Kitchen Home `/{lang}` | *Ring the bell* card (`kitchenHome.bell.*`) | "How spinning works" | D1 |
| Kitchen Home | Planner card locked (`kitchenHome.planner.lockedTitle`) | "Meal planning for beginners" | D3 |
| Sign-in gate | Spinning needs an account (`proGate.reason.spin`) | "What is Spin the Fork?" | D1 |
| Recipe page | Tooltip on the "Pantry" ingredient label | "What counts as pantry?" | A2 |
| Recipe page | Under the Fork-o-meter when nobody has rated yet (`recipe.rating.none`) | "How cooks use ratings" | D2 |
| SnapMyFridge `/{lang}/fridge/snap` | First-use notice (`snap.privacy.*`), next to "Read our privacy policy" | "Your photo and your privacy" | B3 |
| SnapMyFridge | "Photo tips" panel (`snap.tips.*`) | "Read the full guide" | B2 |
| SnapMyFridge | `snap.nothingFound`, `snap.quality.blurry/tooDark/partlyVisible` | "How to take a better photo" | B2 |
| SnapMyFridge | Review step, next to "Best before (optional)" (`snap.review.expiry`) | "What do these dates mean?" | C2 |
| SnapMyFridge history `/{lang}/fridge/scans` | "Photos are never kept" box (`snap.history.neverKeptTitle`) | "Your photo and your privacy" | B3 |
| My Kitchen | Nothing saved (`dashboard.emptyTitle`) | "How to organize your recipes" | E1 |
| My Kitchen → Cookbooks | Locked or empty (`kitchen.cookbooks.lockedTitle`, `.empty`) | "Ideas for your cookbooks" | E1 |
| My Kitchen → Menus | Locked (`kitchen.menus.lockedTitle`) | "How menus work" | D4 |
| My Kitchen → Planner | Locked or nothing planned (`kitchen.planner.lockedTitle`, `.slotEmpty`) | "Meal planning for beginners" | D3 |
| Shopping list `/{lang}/shopping-list` | Empty (`shoppingList.emptyTitle`) | "Plan a budget week" | D5 |
| Shopping list | *Fill it from your planner* locked (`shoppingList.fillLocked`) | "Meal planning for beginners" | D3 |
| My recipes | Empty (`userRecipes.page.emptyTitle`) and new-recipe form help | "Save your family's recipes" | E2 |
| My recipes | Visibility choice in the form (`userRecipes.form.visibility.legend`) | "Private or public?" | E2 |
| Company area | Overview (`company.overview.title`) | "Tips for running several kitchens" | F1 |
| Company area | Shopping list builder (`company.shopping.lead`) | "How lists are built from menus" | F1 |

The new link texts need i18n keys in all three JSON files, for example `blogLinks.fridgeEmpty`. That's `frontend` work.

---

## 5. Internal link map

Main articles link down to every article in their group; supporting articles link back up.

```
A1 What to cook (MAIN) ── A2 Pantry staples
   │                  ├── A3 Organize your fridge ── also → C1
   │                  ├── D4 Three-course menus
   │                  └── C3 Use-it-up recipes
C1 Stop wasting food (MAIN) ── C2 Best before vs use by
   │                       ├── A3 Organize your fridge
   │                       ├── C3 Use-it-up recipes
   │                       ├── D5 Budget meal plan
   │                       └── F1 (one line, for restaurants)
D3 Meal planning (MAIN) ── D1 What to eat tonight ── D2 Dinner roulette
                        ├── D4 Three-course menus
                        └── D5 Budget meal plan
/snap-my-fridge (landing) ── B1 AI photo test ── B2 Photo tips ── B3 Photo privacy
E1 Organize your recipes ── E2 Family recipes · D3 · D4
F1 Restaurant kitchens (MAIN, For business) ── C1 · A3 · /contact#partners · /pro · /privacy
   ├── G1 Kitchen features for food businesses ── G2 · G3
   ├── G2 From shopping list to markets and suppliers ── G1 · G3 · C1
   └── G3 Connecting local food markets ── G1 · G2 · /contact#partners
```

Rules:
- Main articles link to each other (A1 ↔ C1 ↔ D3).
- No article targets "fridge scanner app": the `/snap-my-fridge` landing page owns that search.
- Every article links at least one recipe hub (added 2026-11-22, slugs from the indexable data):

| Article | Hub link in the body |
|---|---|
| A1, D1, D3 | `/en/recipes/course/main` |
| C1, C3 | `/en/recipes/course/starter` |
| C2, E1, E2 | `/en/recipes/course/dessert` |
| A2, A3, B3, D5, F1 | `/en/recipes/course/side` |
| B1 | `/en/recipes/cuisine/greek` |
| B2 | `/en/recipes/cuisine/french` |
| D4 | `/en/recipes/cuisine/italian` |
| D2 | `/en/recipes/cuisine/mexican` |
| E3-FI | `/fi/recipes/cuisine/nordic` |
| E3-BG | `/bg/recipes/course/main` |

The BG and FI adaptations keep the same hub and swap the language prefix.

### Recipe cards (`recipes[]`, picked 2026-11-22)

All 51 slugs below are **indexable**: Public, not deleted, `ContentSource` Kaggle (EN Source, BG and FI Reviewed), with a photo. Checked read-only against the dev database `FridgeFork` with the `RecipeVisibility` / `RecipeIndexing` rules.

| Article | Recipes |
|---|---|
| A1 | `egg-fried-rice`, `cauliflower-and-feta-omelet`, `pasta-with-peas-cream-parsley-and-mint` |
| C1 | `winter-vegetable-soup`, `evergreen-frittata`, `fried-rice` |
| C2 | `aunt-holly-s-banana-bread`, `garlic-brown-butter-croutons` |
| F1 | `back-burner-stock`, `quick-pickled-onions`, `raw-tomato-sauce` |
| A2 | `easy-canned-chickpea-hummus`, `french-lentil-soup`, `tomato-sauce` |
| A3 | `quick-pickled-vegetables`, `vegetable-stock` |
| B3 | `herbed-chickpeas`, `buttered-cabbage` |
| B1 | `new-and-improved-greek-salad`, `shakshuka-with-red-peppers-and-cumin` |
| B2 | `ratatouille`, `new-and-improved-greek-salad` |
| C3 | `quick-minestrone-soup`, `use-it-up-frittata`, `simple-fried-rice`, `banana-bread` |
| D1 | `stir-fried-egg-and-tomato`, `teriyaki-fried-rice`, `prosciutto-and-arugula-pizza` |
| D3 | `my-favorite-simple-roast-chicken`, `red-lentil-soup`, `crispy-black-bean-tacos-with-feta-and-cabbage-slaw` |
| D4 | `tomato-red-onion-and-basil-bruschetta`, `saffron-risotto`, `classic-tiramisu` (one Italian menu) |
| E1 | `everyday-pancakes`, `paprika-roast-chicken-with-sweet-onion`, `nonna-s-biscotti` |
| D2 | `grandma-style-pizza`, `grilled-cheese-tacos`, `3-ingredient-peanut-butter-cookies` |
| D5 | `cuban-style-black-beans`, `curried-lentil-soup`, `braised-red-cabbage` |
| E2 | `grandmother-walters-s-biscuits`, `nonna-mary-s-ciambella`, `grandma-s-pumpkin-pie` |
| E3-FI | `swedish-meatballs`, `salmon-chowder`, `citrus-and-dill-gravlax`, `swedish-cardamom-rolls` |
| E3-BG | 8 gotvach.bg recipes (exception), re-checked 2026-11-22 |

Every Kaggle recipe is CC BY-SA 3.0 (Epicurious dataset): the recipe card or page must carry the attribution the recipe page already shows.

---

## 6. Before publishing: open items

| Item | Articles | Owner |
|---|---|---|
| **Approve each article** in `REVIEW.md`; then flip `draft: false` and move `date`/`updated` if the planned date has passed | all | you → orchestrator |
| Screenshots of the live SnapMyFridge flow, taken with Cypress at QA-1: four markers in the B2 header (`<!-- SCREENSHOT n -->`). Add them as Markdown images, not HTML | B2 | qa-test → frontend |
| BC4 adaptations: written 2026-11-22 (section 10). Remaining: native check of every BG/FI file; add a BFSA page to C2/A3 (BG) if one exists | all BG/FI files | native readers |
| BC4: native check of the BG and FI strings in `authors.json` | authors.json | BG / FI writers |
| E3-FI: written in Finnish as `fi/pohjoismaiset-klassikot-jaakaapista.md`. If an admin writes real Finnish recipes (makaronilaatikko, lohikeitto, karjalanpiirakat), swap them in and go back to "Finnish classics" | E3-FI | admin, FI reader |
| E3-BG: written in Bulgarian as `bg/bulgarski-klasiki-ot-hladilnika.md`; re-run `market-bg/find-bulgarian-classics.sql` just before publishing | E3-BG | content |
| **Exception (owner, 2026-11-19):** E3-BG may link gotvach.bg recipes. `frontend`: honour `allowNonIndexableRecipes` (nofollow cards, title + time + source link, no photo, no schema; the parser already reads the flag); `qa-test`: the "no gotvach.bg in blog links" check skips this article id only. Update the SEO plan's gotvach.bg section to note the exception | E3-BG | frontend, qa-test, orchestrator |
| **No Bulgarian cuisine hub:** all Bulgarian-cuisine recipes are gotvach.bg, so `/bg/recipes/cuisine/bulgarian` has no indexable recipes. E3-BG's hub card goes on `/bg/recipes/course/main`. Note: `web/src/ui/nav/hubLinks.ts` falls back to `bulgarian` as the cuisine hub while facets load | E3-BG | frontend (fallback), orchestrator |
| `ogImage` front-matter field: read it in `scripts/blogContent.ts` and use it for `og:image` | all | frontend |
| Duplicate catalogue products with different `IsPantryStaple` flags (e.g. two "paprika", "cumin", "sugar", "vinegar" entries, one flagged and one not). A2 names examples only, so the article stays true, but the Pantry label can differ per recipe | A2 | domain-data |
| The privacy notice page still renders `legal.draftBanner` ("Draft – needs legal review before launch"). B3 matches the notice text; remove the banner when legal signs off | B3 | application-api / frontend, you |
| `kitchenHome.shopping.lockedBody` says "Pro keeps a shopping list…", but the shopping list is free with an account (`CanUseShoppingList`: User and up). The articles follow the code | C1, D5 | frontend |

## 7. Feature changes checked on 2026-11-21

Commits since the drafts were written, and what changed in the articles:

| Commit | Feature | Article changes |
|---|---|---|
| `9988a3a` | Own recipes: **Private or Public** with review; approved own recipes appear in My Kitchen and print on any plan; public recipes show the author's name | E2 rewritten ("Keep it in FridgeFork"); E1 printing note |
| `9988a3a` | **Quantity-aware shopping list** (need 3, have 1 → buy 2) | C1, D3, D5 say amounts are subtracted |
| `9988a3a` | Self-service account deletion | B3 already covers what happens to scan history |
| `ffb977d` | **Extra fridges** (Pro, Premium), switchable | A3 new paragraph; F1 uses them for walk-in / bar / freezer |
| `19d2893` | **Fork-o-meter** recipe ratings (1–5 forks, signed-in users, not your own) | A1 (ratings on cards), D2 (family verdict), E2 (public recipes get rated) |
| `502f319` | **Company accounts** (CompanyAdmin) | New article F1; compares against one chosen fridge, amounts included |
| `263d2e6` | **Admin recipe photos** (upload, replace, remove; credit name and link shown as "Photo: …") | E2: send your photo, an admin adds it with your credit |

Not covered by any article on purpose: plan prices and exact limits (they change), GDPR data export (belongs on the privacy page).

## 8. Changed on 2026-11-22 (BC1–BC3)

**BC1, recipes and hubs**
- Every article has 2–4 indexable recipe cards (E3-BG keeps its 8 exception cards); see section 5.
- Every article links one cuisine or course hub; see section 5.
- **E3-FI:** the dev database has **0 indexable Finnish recipes**. The six Finnish dishes in the catalogue are all gotvach.bg recipes. The article is now "Nordic classics" built on 4 indexable Swedish/Nordic recipes. The database has **6 indexable Swedish recipes** (`swedish-meatballs`, `swedish-meatballs-cepi-9671`, `swedish-cardamom-rolls`, `swedish-pancakes-with-raspberries`, `pepparkakor-swedish-ginger-cookies`, `swedish-lucia-breads`) and 13 indexable recipes in the `nordic` cuisine hub. The one "Finn…" title match, Finnan Haddie Chowder, is Scottish.
- **E3-BG:** `find-bulgarian-classics.sql` re-run; all 8 recipes are still listed and not deleted. The `.out.txt` is unchanged.
- F1 added to the placement map (section 3).

**BC2, images**
- 19 CC0 Foodiesfeed photos, real photos only (AI-generated ones excluded), no identifiable people. Originals in `images/source/`, heroes and OG images in `images/`, credits in `images/CREDITS.md`.
- `image`, `ogImage` (new field) and a real `imageAlt` describing each actual photo.

**BC3, EN masters (and both market drafts)**
- New UI wording: *My fridge*, *Quick add*, *Find recipes & menus*, the *Ready to cook* and *Use these first* panels, *Suggestions*, *Ring the bell* / *Spin 3 recipes* / *Spin 3 menus* / *Rewind*, Kitchen Home at `/{lang}`, `/{lang}/shopping-list`, `/{lang}/fridge/snap`, `/{lang}/fridge/scans`, My Kitchen tabs, *Create cookbook*, *Create menu*, *Plan it*, planner views and *Add this week to shopping list*, *Move bought to my fridge*, *Copy as text*, *Print list*.
- Feature claims checked against the code: expiry dates need a free account (guests see "Expiry dates need an account"); the shopping list is free with an account; spins, saved items, cookbooks, menus you build, extra fridges, planner horizon and SnapMyFridge photos vary by plan and are never given as numbers ("see the plans page"); Premium's "no limit" on spins and photos is stated because the code has no cap.
- **B1:** S0 benchmark (240 photos, 6 models) and the 44-photo real-photo run filled in, no costs. Title now says 6 models (4 in the table, 2 dropped). The pinned models match `AiOptions.cs`.
- **B3:** matches the final privacy notice point by point: what's stored in scan history (products, what you confirmed or changed, time, model), legal basis, US transfer safeguards, no selling, GDPR rights and the Finnish Data Protection Ombudsman.
- **B2:** four `<!-- SCREENSHOT -->` markers in the editor header (not in the body).
- **A2:** the "already counted" list now matches the `IsPantryStaple` products in the catalogue.
- **E2:** dropped the "JPEG, PNG or WebP, up to 5 MB" promise for emailed photos (no user-facing rule in the code); added the confirmed-email requirement and the review statuses.
- `author: fridgefork-team` everywhere, `authors.json` proposed, dates spread from 2026-12-01 to 2027-02-04 with `updated` = `date`, `draft: true` everywhere, length checks re-run.

## 9. Facts and sources used

- Eurostat, food waste 2024: 129 kg per person in the EU; households 53%, about 69 kg per person; restaurants and food services about 12%, about 15 kg per person (C1, F1).
- Directive (EU) 2025/1892: 30% per-capita cut in household, retail and food-service food waste by 31 Dec 2030, against the 2021–2023 average (C1).
- European Commission via EFSA: up to 10% of the 88 Mt of annual EU food waste is linked to date marking (C1, C2).
- Regulation (EU) No 1169/2011, Article 24 and Annex X: use by and best before (C2).
- Finnish Food Authority: +2 to +6 °C for home fridges, as reported by Verkkouutiset (A3).
- `docs/snapmyfridge-plan.md`: S0 benchmark (12 Nov 2026) and the real-photo benchmark (13 Nov 2026) (B1); its section 13 (B3).
- The privacy notice in `web/src/i18n/en.json` (`legal.privacy.*`) and the app's `snap.privacy.*` texts (B3).
- Feature behaviour taken from the code and `web/src/i18n/en.json`:
  - 3 products give 3 recipes, 6 give 3 menus (`gates.ts`).
  - How menus are built (`MenuBuilder.cs`).
  - Pantry staples count as available (`MatchingEngine.cs`, `Products.IsPantryStaple`).
  - Who can do what (`Capabilities.cs`); plan limits are never quoted as numbers in the articles.
  - Company shopping lists: meal-plan range up to 100 days (`MealPlanRules.MaxRangeDays`).
  - Vision models: `AiOptions.cs` (`VisionModel`, `VisionFallbackModel`).
- Hero photos: Foodiesfeed, CC0 1.0, accessed 2026-11-22 (`images/CREDITS.md`).

## 10. Changed on 2026-11-22 (BC4: BG and FI adaptations)

36 new files: 17 adaptations each in `bg/` and `fi/`, plus the two market articles in their final language, also in `bg/` and `fi/`. All are `draft: true`. They pass the content validator and the frontend parser (`loadBlogContent`: 53 posts, 0 errors).

| ID | EN | BG slug | FI slug |
|---|---|---|---|
| A1 | `what-to-cook-with-whats-in-your-fridge` | `kakvo-da-sgotvya-ot-tova-v-hladilnika` | `mita-tehda-jaakaapin-ruoista` |
| C1 | `how-to-stop-wasting-food` | `kak-da-izhvarlyame-po-malko-hrana` | `nain-vahennat-ruokahavikkia-kotona` |
| C2 | `best-before-vs-use-by` | `nay-dobar-do-ili-izpolzvay-predi` | `parasta-ennen-vai-viimeinen-kayttopaiva` |
| F1 | `manage-restaurant-kitchens` | `upravlenie-na-nyakolko-restorantski-kuhni` | `useamman-ravintolakeittion-varastonhallinta` |
| A2 | `pantry-staples-list` | `osnovni-produkti-za-vseki-kiler` | `kuivakaapin-perustarvikkeet` |
| A3 | `how-to-organize-your-fridge` | `kak-da-podredim-hladilnika` | `jaakaapin-jarjestaminen` |
| B3 | `fridge-photo-privacy` | `snimkata-na-hladilnika-i-poveritelnostta` | `jaakaappikuvan-tietosuoja` |
| B1 | `ai-food-photo-test` | `testvahme-ai-modeli-na-240-snimki-na-hrana` | `testasimme-tekoalymalleja-240-ruokakuvalla` |
| B2 | `fridge-photo-tips` | `kak-da-snimash-hladilnika-za-ai` | `hyva-jaakaappikuva-tekoalylle` |
| C3 | `use-it-up-recipes` | `retsepti-za-hrana-koyato-izticha` | `ruokaa-vanhenevista-aineksista` |
| D1 | `what-should-i-eat-tonight` | `kakvo-da-hapna-dovechera` | `mita-tanaan-syotaisiin` |
| D3 | `meal-planning-for-beginners` | `planirane-na-menyuto-za-nachinaeshti` | `ateriasuunnittelu-aloittelijalle` |
| D4 | `three-course-menus-from-your-fridge` | `menyuta-ot-tri-yastiya-ot-hladilnika` | `kolmen-ruokalajin-menut-jaakaapista` |
| E1 | `organize-your-recipes` | `kak-da-podredish-retseptite-si` | `reseptien-jarjestaminen-yhteen-paikkaan` |
| D2 | `dinner-roulette-family-night` | `vecherya-ruletka-za-tsyaloto-semeystvo` | `illallisruletti-koko-perheelle` |
| D5 | `budget-meal-plan` | `byudzhetno-menyu-bez-izhvarlyane` | `edullinen-ruokalista-ilman-hukkaa` |
| E2 | `digitize-family-recipes` | `kak-da-zapazish-semeynite-retsepti` | `suvun-reseptien-tallentaminen` |
| E3-BG | – | `bulgarski-klasiki-ot-hladilnika` | – |
| E3-FI | – | – | `pohjoismaiset-klassikot-jaakaapista` |

**What was adapted**
- UI terms come from `bg.json` / `fi.json` (e.g. „Моят хладилник“, „Готово за готвене“, „Използвай първо“, „Звънни със звънеца“, „Завърти 3 рецепти“, „В килера“ / „Jääkaappini“, „Valmiina kokattavaksi“, „Käytä nämä ensin“, „Soita kelloa“, „Pyöräytä 3 reseptiä“, „Kaapissa“).
- Local sources:
  - BG date labels come from the EC leaflet with the official Annex X wording, plus the ЦОРХВ EFSA summary and BFSA as the authority.
  - BG fridge temperature uses the WHO "Five keys" in place of the Finnish source.
  - FI uses Ruokavirasto for date marks and fridge temperature.
  - No prices or currency anywhere.
- Local examples:
  - BG: лютеница, бяло сирене, миш-маш, чубрица.
  - FI: rypsiöljy, ruisleipä, puolukkasurvos, pyttipannu, köyhät ritarit, Valio as the brand example.
- B2 screenshot markers are repeated in each language's header with its own UI labels.

**Recipe cards.** Every card has Reviewed BG and FI translations (checked read-only in the dev DB). Where a Reviewed title is visibly broken in one language, that card was swapped in that language only:
- BG:
  - A2: `tomato-sauce` → `raw-tomato-sauce`
  - D4: `saffron-risotto` → `risotto-with-butternut-squash-leeks-and-basil`
  - E1: `nonna-s-biscotti` → `classic-tiramisu`, and `paprika-roast-chicken-with-sweet-onion` → `my-favorite-simple-roast-chicken`
  - E2: `grandma-s-pumpkin-pie` → `aunt-holly-s-banana-bread`
- FI:
  - F1: `back-burner-stock` → `vegetable-stock`, and `raw-tomato-sauce` → `tomato-sauce`
  - B3: `buttered-cabbage` → `braised-red-cabbage`
  - E2: `grandmother-walters-s-biscuits` → `aunt-holly-s-banana-bread`

The broken titles are listed in `REVIEW.md` for an admin fix.

**Open items added**

| Item | Owner |
|---|---|
| Native check of every BG and FI article (tone, idiom, slug) before approval | you / native readers |
| No BFSA consumer page found for date marks or home-fridge temperature; add one to C2/A3 (BG) if it exists | BG reader |
| Fix 11 Reviewed BG/FI recipe titles (list in `REVIEW.md`) | admin |
| UI label inconsistencies: BG `spin.bell.ring` is formal („Позвънете със звънчето“); BG „Частна“ vs „Лична“; FI „Illallinen“ vs „Päivällinen“; FI „Oma keittiö“ vs „Keittiööni“; FI fridge „viimeinen käyttöpäivä“ vs Snap „Parasta ennen“ | frontend |
| Remove the old English-named copies in `web/content/blog/bg/` and `web/content/blog/fi/` when copying the native-slug files | frontend |

---

## 11. Changed on 2026-12-06 (B2B round: shops, suppliers, local markets)

Three new supporting articles under F1, written straight into `web/content/blog/{lang}/` and published (`draft: false`, `date` = `updated` = 2026-12-06). Copies are kept here in `en/`, `bg/`, `fi/`. Smart Shopping Basket Phase 1 (`docs/smart-shopping-basket-plan.md`) is now in the code, so the articles describe it.

| ID | EN | BG slug | FI slug | Hub |
|---|---|---|---|---|
| G1 | `kitchen-features-for-food-businesses` | `funktsii-za-kuhnyata-na-vashiya-biznes` | `keittiotyokalut-ruoka-alan-yrityksille` | `course/main` |
| G2 | `from-shopping-list-to-local-markets-and-suppliers` | `ot-spisaka-za-pazaruvane-do-pazara-i-dostavchika` | `ostoslistasta-toreille-ja-tukkuihin` | `course/side` |
| G3 | `connect-local-food-markets-to-fridgefork` | `svarzhete-mestniya-pazar-s-fridgefork` | `lahiruokamarkkinat-fridgeforkiin` | `course/starter` |

**F1 updated (`updated: 2026-12-06`):**
- A new subsection, "From the list to your markets and suppliers": the shop handoff, private wholesale access, onboarding local markets, ordering on the roadmap.
- The FAQ answer to "Does FridgeFork order from suppliers?" now starts "Not yet …".
- One new takeaway, and "doesn't place orders yet".
- A "More for food businesses" block linking G1–G3.

**Wording agreed with the owner (2026-12-06):**
- Say:
  - FridgeFork hands the shopping list to the shops and suppliers you use: one search link per product into the shop's own site, copy and share, and private wholesale access per company.
  - "We're onboarding local markets and suppliers now."
  - "Ordering in the app is on our roadmap."
- Never:
  - say that FridgeFork orders, pays, shows prices or stock, or has partner shops;
  - name any retailer or wholesaler (written permission comes first, smart-shopping-basket-plan §9);
  - give dates for the roadmap;
  - give plan-limit numbers.

**Where they appear:** Contact `/{lang}/contact#partners` → G3 (`blogLinks.partnersMarkets`); F1 → G1–G3; `llms.txt` → G2 and G3.

**Route budget:** `_routes.json` is now at 98 of 100 rules. The next article, in any language, needs the route cap solved first (`web/scripts/prerender.ts`, section 6).

**Hero photos:** three more CC0 Foodiesfeed photos (`images/CREDITS.md`), downloaded with the owner's OK on 2026-12-06.
