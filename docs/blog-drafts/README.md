# FridgeFork blog — article drafts and placement map

Working drafts for the blog planned in the SEO plan (Wave 3). English drafts are the master copies. The Bulgarian and Finnish versions are written from them by native writers. They are adapted rather than translated word for word, and each gets its own slug. The two market-only articles are drafted in English but are published in one language only.

```
docs/blog-drafts/
├─ README.md                      this file: where every article appears
├─ en/{slug}.md                   17 English masters (each one becomes en/bg/fi)
├─ market-fi/{slug}.md            Finland-only article (written in Finnish)
└─ market-bg/{slug}.md            Bulgaria-only article (written in Bulgarian) + find-bulgarian-classics.sql
```

When the blog code exists (SEO plan Wave 3), `frontend` moves each file to `web/content/blog/{lang}/{slug}.md`. The `# PLACEMENT` block at the top of each file is a set of YAML comments, which gray-matter ignores. It doesn't need to be removed.

---

## 1. Article list and waves

The waves are updated from the spreadsheet. A code check showed that **Spin the Fork, the Meal planner, Cookbooks, custom menus and auto-built menus are already built**, so D1, D3, D4 and E1 move up to Wave 2.

| ID | Slug (EN) | Main? | Wave | Feature(s) |
|---|---|---|---|---|
| C2 | `best-before-vs-use-by` | – | **Starter 3** | Expiry dates |
| C1 | `how-to-stop-wasting-food` | **Main** | **Starter 3** | Fridge, expiry, shopping list, planner |
| A1 | `what-to-cook-with-whats-in-your-fridge` | **Main** | **Starter 3** | Fridge, recipes, menus |
| A2 | `pantry-staples-list` | – | Wave 1 | Fridge (pantry staples) |
| A3 | `how-to-organize-your-fridge` | – | Wave 1 | Fridge, expiry |
| B3 | `fridge-photo-privacy` | – | Wave 1 | SnapMyFridge |
| B1 | `ai-food-photo-test` | – | Wave 2 | SnapMyFridge |
| B2 | `fridge-photo-tips` | – | Wave 2 | SnapMyFridge |
| C3 | `use-it-up-recipes` | – | Wave 2 | Expiry, recipes |
| D1 | `what-should-i-eat-tonight` | – | Wave 2 | Spin the Fork |
| D3 | `meal-planning-for-beginners` | **Main** | Wave 2 | Meal planner, shopping list |
| D4 | `three-course-menus-from-your-fridge` | – | Wave 2 | Auto-built menus, custom menus |
| E1 | `organize-your-recipes` | – | Wave 2 | My Kitchen, Cookbooks |
| D2 | `dinner-roulette-family-night` | – | Wave 3 | Spin the Fork, menus |
| D5 | `budget-meal-plan` | – | Wave 3 | Shopping list, planner |
| E2 | `digitize-family-recipes` | – | Wave 3 | My recipes |
| E3-FI | `market-fi/finnish-classics-from-your-fridge` | – | Wave 3 | Recipes (FI only) |
| F1 | `manage-restaurant-kitchens` | **Main** (new group "For business") | Business (can go live before launch) | Company accounts |
| E3-BG | `market-bg/bulgarian-classics-from-your-fridge` | – | Wave 3 | Recipes (BG only), **gotvach.bg exception** |

**Change from the plan:** "My Kitchen" in the app is the personal area with **Recipes, Menus, Cookbooks and Planner** tabs, not the pantry. So:
- A2 is now about pantry staples. It explains that FridgeFork treats common pantry staples as available and marks them **Pantry** on recipes.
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

**Before launch**, every `cta.href` that points into the closed app (`/fridge`, `/dashboard`, `/my-recipes/...`) is rewritten by the template to `/{lang}/snap-my-fridge`. After launch, the real link is used.

### Metadata fields

| Field | From | Notes |
|---|---|---|
| `id`, `title`, `description`, `date`, `updated`, `author`, `image`, `tags` | SEO plan | `id` links the language versions (hreflang) |
| `seoTitle` | **new** | ≤ 60 characters, brand last. `title` is the H1 and can be longer |
| `imageAlt` | **new** | Localized |
| `features[]` | **new** | Chooses the CTA card and is sent with `blog_cta_click` in GA |
| `pillar` | **new** | `true` for a main article; otherwise the main article's `id`. `false` for articles that sit outside the groups |
| `takeaways[]`, `faq[]` | **new** | Rendered in slots 6 and 11 |
| `recipes[]` | **new** | Indexable recipe slugs only; the SEO HTML check verifies them |
| `cta { feature, label, href }` | **new** | Slots 9, 12 and the mobile bar |

All 18 drafts pass the length checks: `seoTitle` ≤ 60 characters ending in "| FridgeFork", and `description` 150–160 characters.

---

## 3. Where articles appear on the public site

These pages are prerendered and crawlable, so the links pass ranking value.

| Place | What appears | Articles |
|---|---|---|
| **Landing page** `/{lang}`, new "From the blog" section after "How it works" | 3 cards | Before launch: A1, C1, C2. At launch: swap C2 for D3 |
| **Footer**, every public page | "Blog" link | `/{lang}/blog` |
| **Blog index** `/{lang}/blog` | Main articles featured at the top, then all posts newest first, 12 per page | all |
| **SnapMyFridge landing** `/{lang}/snap-my-fridge` | "How accurate is it?" → B1 · FAQ "What happens to my photo?" → B3 · "Tips" → B2 · "Before you scan" → A3 | B1, B2, B3, A3 |
| **Pro / plans page** `/{lang}/pro` | Small "Learn more" link per comparison row: Meal planner → D3, Cookbooks → E1, Menus you build → D4, SnapMyFridge photos → B1, Extra fridges → A3. Line under the table: "Running restaurant kitchens? Company accounts" → F1 | D3, E1, D4, B1, A3, F1 |
| **About page** | Mission section: one link | C1 |
| **Contact page** `/{lang}/contact#partners` | Partners block, item "Restaurants and professional kitchens": "How company accounts work" | F1 |
| **Footer** (optional) | "For business" | F1 (later: a /for-business landing page) |
| **Privacy page** | SnapMyFridge section: "In plain words" | B3 |
| **Diets page** `/{lang}/diets` | Under the diet cards: "Not sure what to cook?" | A1 |
| **Recipe hubs** (cuisine/course) | One "From the blog" card per hub, chosen by topic | C3 (soups, egg dishes), E3-FI (Finnish cuisine, FI only), E3-BG (Bulgarian cuisine, BG only) |
| **`llms.txt`** | Main articles plus B1, C2 | A1, C1, D3, F1, B1, C2 |

---

## 4. Where articles appear inside the app

The app's screens are `noindex`, so these links don't help ranking. They help users at the moment they need the answer, and they bring readers to the blog. Use plain `<a>` links to the prerendered article (full page load is fine). The i18n key shows where in the UI each link goes.

| Screen | When it shows | Link text (EN) | Article |
|---|---|---|---|
| Fridge | Fridge is empty (`fridge.empty`) | "Not sure where to start?" | A1 |
| Fridge | Expiry date editor open (`fridge.expiry.add`) | "What do these dates mean?" | C2 |
| Fridge | Any product shows "Expired" (`fridge.expiry.expired`) for the first time | "How to waste less" | C1 |
| Fridge | A product expires within 2 days | "Ideas for food that needs using" | C3 |
| Fridge | Help next to the expiry feature | "Keep food fresh longer" | A3 |
| Results | Empty (`results.emptyTitle`) | "How to cook from what you have" | A1 |
| Results | Fewer than 6 products (`results.menusHint`) | "Which basics are worth keeping?" | A2 |
| Results | Under the menu list (`results.menusSub`) | "How menus are built" | D4 |
| Results | Next to "Spin the Fork!" (`results.spinRecipes/spinMenus`) | "How spinning works" | D1 |
| Results | Spin used up (`results.spinExhausted`) | "Out of ideas? Try this" | D1 |
| Sign-in gate | Spinning needs an account (`proGate.reason.spin`) | "What is Spin the Fork?" | D1 |
| Recipe page | Tooltip on the "Pantry" ingredient label | "What counts as pantry?" | A2 |
| SnapMyFridge | First-use notice (`snap.privacy.*`), next to the privacy policy link | "Your photo and your privacy" | B3 |
| SnapMyFridge | "Photo tips" panel (`snap.tips.*`) | "Read the full guide" | B2 |
| SnapMyFridge | `snap.nothingFound`, `snap.quality.blurry/tooDark/partlyVisible` | "How to take a better photo" | B2 |
| SnapMyFridge | Review step, next to "Best before (optional)" | "What do these dates mean?" | C2 |
| My Kitchen | Nothing saved (`dashboard.emptyTitle`) | "How to organize your recipes" | E1 |
| My Kitchen → Cookbooks | Locked or empty (`kitchen.cookbooks.lockedTitle`, `.empty`) | "Ideas for your cookbooks" | E1 |
| My Kitchen → Menus | Locked (`kitchen.menus.lockedTitle`) | "How menus work" | D4 |
| My Kitchen → Planner | Locked or nothing planned (`kitchen.planner.lockedTitle`, `.slotEmpty`) | "Meal planning for beginners" | D3 |
| Shopping list | Empty (`shoppingList.emptyTitle`) | "Plan a budget week" | D5 |
| My recipes | Empty (`userRecipes.page.emptyTitle`) and new-recipe form help | "Save your family's recipes" | E2 |
| My recipes | Visibility choice in the form (`userRecipes.form.visibility.legend`) | "Private or public?" | E2 |
| Recipe page | Under the Fork-o-meter when nobody has rated yet (`recipe.rating.none`) | "How cooks use ratings" | D2 |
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
   │                       └── D5 Budget meal plan
D3 Meal planning (MAIN) ── D1 What to eat tonight ── D2 Dinner roulette
                        ├── D4 Three-course menus
                        └── D5 Budget meal plan
/snap-my-fridge (landing) ── B1 AI photo test ── B2 Photo tips ── B3 Photo privacy
E1 Organize your recipes ── E2 Family recipes · D3 · D4
F1 Restaurant kitchens (MAIN, For business) ── C1 · A3 · /contact#partners
```

Rules:
- Main articles link to each other (A1 ↔ C1 ↔ D3).
- No article targets "fridge scanner app": the `/snap-my-fridge` landing page owns that search.
- **Still to add:** each article needs at least one link to a recipe hub (`/{lang}/recipes/cuisine/{c}` or `/course/{c}`). Add these once the hub slugs exist (SEO plan Wave 2).

---

## 6. Before publishing: open items

| Item | Articles | Owner |
|---|---|---|
| Pick 2–4 **indexable** recipe slugs per article (Kaggle, Web, User or Admin; **never gotvach.bg**) | all with `recipes: []` | content + qa-test check |
| Add recipe hub links once hub slugs exist | all | content |
| Hero images (1200 px wide, WebP/AVIF) and localized OG images; staged food only, no identifiable people | all | design |
| Create `authors.json` and replace `author: fridgefork-team` | all | content |
| Confirm the pantry staple list (`IsPantryStaple`) matches A2 | A2, A1 | domain-data |
| **Legal review** against the final privacy policy and the GDPR review | B3 | legal |
| Re-run the benchmark with 30–50 real open-fridge photos; approve publishing model names (costs are left out) | B1 | ai-integration + you |
| Screenshots of the live SnapMyFridge review step | B2 | design |
| Confirm whether user recipes can stay private (E2 assumes all are published) | E2 | application-api |
| BG: exact pack wording for both date labels, cite BFSA; replace the Finnish fridge-temperature source in A3 | C2, A3 (BG) | BG writer |
| FI: check the dishes exist as indexable Finnish recipes | E3-FI | content |
| **Exception (owner, 2026-11-19):** E3-BG may link gotvach.bg recipes. `frontend`: honour `allowNonIndexableRecipes` (nofollow cards, title + time + source link, no photo, no schema); `qa-test`: the "no gotvach.bg in blog links" check skips this article id only. Update the SEO plan's gotvach.bg section to note the exception | E3-BG | frontend, qa-test, orchestrator |
| BG recipes chosen 2026-11-19 (8 dishes, all listed). Re-run `market-bg/find-bulgarian-classics.sql` before publishing to confirm they're still listed | E3-BG | content |
| Set real `date`/`updated` on publish | all | content |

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

## 8. Facts and sources used

- Eurostat, food waste 2024: 129 kg per person in the EU; households 53%, about 69 kg per person (C1).
- Directive (EU) 2025/1892: 30% per-capita cut in household, retail and food-service food waste by 31 Dec 2030, against the 2021–2023 average (C1).
- European Commission via EFSA: up to 10% of the 88 Mt of annual EU food waste is linked to date marking (C1, C2).
- Regulation (EU) No 1169/2011, Article 24 and Annex X: use by and best before (C2).
- Finnish Food Authority: +2 to +6 °C for home fridges, as reported by Verkkouutiset (A3).
- `docs/snapmyfridge-plan.md` S0 benchmark, 12 Nov 2026 (B1); its section 13 and the app's `snap.privacy.*` texts (B3).
- Feature behaviour taken from the code and `web/src/i18n/en.json`:
  - 3 products give 3 recipes, 6 give 3 menus (`gates.ts`).
  - How menus are built (`MenuBuilder.cs`).
  - Pantry staples count as available (`MatchingEngine.cs`).
  - Plan limits are never quoted as numbers in the articles.
