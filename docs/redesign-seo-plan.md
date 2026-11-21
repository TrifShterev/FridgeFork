# FridgeFork: Kitchen redesign + SEO, one combined round

## Context
The user wants two pieces of work done in one go, before the mobile (React Native) app starts:
- **The "FridgeFork Kitchen" redesign:**
  - the design system at https://claude.ai/artifact/Qsm78aemKvk7diTAsFii77 (tokens, a brand book and 14 component specs);
  - 17 screens, each at desktop and 390px mobile, from the "FridgeFork — Design template" canvas at https://claude.ai/artifact/89hCAZ2HhJGrmLbQvXDiaz.
  - The look: blush and cream surfaces, navy ink, one berry action colour, and pastel job cards. Fonts are Nunito, Nunito Sans, Caveat and IBM Plex Mono. Desktop gets a 256px sidebar and mobile a floating tab bar. The signature moment is "ring the bell → spin the fork → the printer prints → tickets drop onto a rail".
- **The SEO plan** at `C:\Users\tshte_tfrr2hc\.claude\plans\lets-make-a-seo-lucky-cupcake.md`, with decisions from 2026-11-15. Nothing in it is built yet. Only the blog drafts exist, in `docs/blog-drafts/`, and their `README.md` defines the article template and where articles are placed.

**Why one round:**
- Both pieces rebuild the same surfaces: the landing page, the recipe page, the public layout and footer, `RecipeDetailDto`, the fonts and CWV, `index.html`, and the 404 and coming-soon pages.
- Merging them means each screen and the backend are touched **once**.
- Prerendering is built on top of the finished new layouts.

The SEO plan file is still the detailed spec for every SEO item. This plan sets the order of work and the points where the two pieces meet.

**Current state:**
- The colours are already centralised: every colour lives in `web/src/ui/tokens.css`, there are 0 hex values anywhere else, and stylelint enforces this. Changing the token values alone moves most of the app to the new look.
- The app is a client-only SPA that serves the same empty shell for every URL. It has no sitemap, robots file, metadata or analytics, and the site is closed (`Launch:Public=false`).

## Decisions

**Redesign (user, 2026-11-20)**
1. **API gaps:** add only the cheap read-only fields: comment count, diets on cards, 3 cookbook cover URLs, the saved-menu `missing` list, the menu name on list sources, and `createdAt`.
2. **Product photos:** show a **category tile** wherever the design shows a product photo.
3. **Shell:** the **sidebar is for everyone** on app pages, and items a guest can't use show a lock. Public pages (landing, auth, legal, about, contact, blog, hubs, SnapMyFridge landing) use a top header and a footer.
4. **Spin show:** at least **2.5s**, or the response time if longer. A click or key skips it. Reduced motion means no show at all.
5. **Routes:**
   - `/:lang` shows the landing page to guests and **Kitchen Home** to signed-in users.
   - There is a new `/:lang/shopping-list` page, and the old `#shopping-list` anchor redirects to it.
   - `/dashboard` stays as My Kitchen.
6. **Fidelity:** follow the design's layout and keep every existing feature. Two moves are deliberate:
   - the time and diet filters move from Fridge to Suggestions;
   - the shopping list becomes a flat list with source lines.
7. **Auth:** `/login` and `/signup` share the two-column bell layout and a tab strip. The sign-up wizard keeps its steps, and "Continue as guest" is added.
8. **Git:** the admin-photos round is already committed (`263d2e6`). Work on a new branch, `redesign-kitchen`.

**SEO (user, 2026-11-15, unchanged)**
- **Indexing:** every listed recipe is indexable **except gotvach.bg recipes**. Those are kept out of search with `noindex`, are never in sitemaps or hubs, and get no crawlable links.
- **Rendering:** prerender the marketing and blog pages, and edge-render recipe and hub pages in Cloudflare Pages Functions.
- **Blog** (markdown) and the **SnapMyFridge landing page** are in scope.
- **Analytics:** GA4 behind a consent banner, plus Search Console.
- **AI:** add `llms.txt`; AI bots stay allowed.
- **E3-BG exception (2026-11-19):** that one Bulgarian article may link gotvach.bg recipes as nofollow cards (`allowNonIndexableRecipes`).

**Blog articles (user, 2026-11-21)**
- **Scope:** all 21 drafts ship in this round: 19 EN masters, including the newer `manage-restaurant-kitchens`, plus the FI-only and BG-only market articles.
- **BG and FI versions:** an agent adapts every EN master into BG and FI (38 articles), each with its own slug and its own seoTitle and description. Each language version goes live **only after the user approves it**.
  - Until then it carries `draft: true`: built, but not listed, not in sitemaps and without hreflang.
  - Progress is tracked in `docs/blog-drafts/REVIEW.md`.
- **Hero images:** CC0 stock food photos (FoodiesFeed, like the placeholders), cropped to 1200px WebP, plus 1200×630 OG images. Credits go in `web/public/images/blog/CREDITS.md`. Staged food only, no identifiable people.
- **Blockers are cleared:**
  - **B1:** the AI benchmark is done; update the article with its results.
  - **B3:** the privacy blocker is solved.
  - **E3-FI:** use the traditional Finnish recipes in the database (the user expects at least 3). If there aren't enough indexable ones, fill with **Swedish** recipes.
- **UI wording:** after the screens are rebuilt, the articles are **rewritten to the new UI labels and paths**. B2's screenshots come from the new UI.

**Defaults I chose (say if you want any of them changed):**
- **Snap** gets its own app route, `/fridge/snap`. This is separate from the public `/snap-my-fridge` marketing page.
- **Sidebar breakpoints:** a full sidebar at ≥1024px, an icon rail from 769 to 1023px, and the tab bar at ≤768px.
- **Admin and company pages** live inside the sidebar shell and keep their own sub-navs.
- **Selectors:** existing `data-cy` ids are kept wherever the meaning is the same.
- **Prerendered `/:lang` and signed-in users.** That URL is prerendered as the landing page, so a signed-in user would see it flash first. To avoid this:
  - a non-secret localStorage flag, `ff-session-hint`, is set at login and cleared at logout;
  - while the flag is set, `/:lang` shows the Kitchen skeleton until `/me` resolves, instead of the landing page.
- **Footer and sidebar links:** the public footer gets Blog and the recipe hubs, and the sidebar footer gets Blog. This gives crawlers the internal links they need.

## Joint constraints (applied from W1 on)
- **SSR-safe components.** Every new UI component must render under `renderToString`, because prerendering and the Functions reuse them.
  - No `window`, `document` or `matchMedia` at import or while rendering. Put those in effects.
  - `useSpinShow` and the animations read `prefers-reduced-motion` only on the client.
- **Fonts, sized for CWV:**
  - Use `@fontsource-variable/nunito` and `@fontsource-variable/nunito-sans`, plus `@fontsource/caveat` (700) and `@fontsource/ibm-plex-mono` (600), in Latin and Cyrillic subsets.
  - Self-host them: the CSP is `font-src 'self'`.
  - Use `font-display: swap`, and preload only the Nunito Sans Latin file.
  - Caveat and Mono download only on pages that use them, because of their `unicode-range`.
- **Images:** every new image gets `width`/`height` and a real `alt`. Placeholder photos never become `og:image` or schema images.
- **Copy:** all new copy goes in `bg`, `en` and `fi`. SEO strings use `seo.*` keys and blog link texts use `blogLinks.*` keys.
- **Untrusted text:** no `dangerouslySetInnerHTML` anywhere. JSON-LD goes through `serializeJsonLd()`, and markdown is rendered with `skipHtml`.

## Waves
Agents run in the main checkout because of the worktree problem, with **at most one dotnet agent at a time**. A frontend wave may run alongside one dotnet agent. qa-test runs **alone, on Sonnet, only its own specs**, at the two checkpoints QA-1 and QA-2.

### W0: Housekeeping (orchestrator)
- `git checkout -b redesign-kitchen` from `phase-1`. The uncommitted `docs/blog-drafts/` changes come along; they are this round's content.
- Copy the design into `docs/design/kitchen/`: the brand book `README.md`, `tokens.json`, the component READMEs and previews, and the 34 `*.dc.html` screens.
- Add a pointer to it in `AGENTS.md`, next to "source of truth".
- Copy the SEO plan to `docs/seo-plan.md`.
- Add `.gitignore` entries for the Functions build output and `.wrangler/`.
- Add the gotvach.bg E3-BG exception to the SEO plan's gotvach.bg section.

### W1: Backend, all API changes in one pass (domain-data and application-api, in sequence)
1. **application-api: ports and DTOs**
   - **Redesign fields:**
     - `RecipeCardDto`: `diets`, `commentCount`
     - `RecipeDetailDto`: `commentCount`
     - `CookbookSummaryDto`: `coverImageUrls` (up to 3)
     - `SavedMenuDto` and `KitchenMenuDto`: `missing`, computed against the active fridge
     - `ShoppingListSourceDto`: `menuName`
     - `CurrentUserDto`: `createdAt`
   - **SEO fields and rules:**
     - `RecipeDetailDto`: `updatedAt`, `isIndexable`, `contentSource`, `related[]` (6 indexable recipes)
     - `RecipeIndexing.IsIndexable` lives next to `RecipeVisibility`.
2. **domain-data**
   - Add `Recipe.ContentSource` with migration `AddRecipeContentSource` and a backfill. The mapping is in SEO plan W1-1; confirm the counts on the dev DB first.
   - The importer sets `ContentSource` on every load path (`CatalogueLoader`, `CsvLoadPlanner`, `E2eSeeder`).
   - Reserve the slugs `cuisine` and `course`.
   - Project all the new fields in the stores.
   - E2E seed: classify product diets as well, so cards show diet chips in E2E. This also closes deferred issue #5.
   - Migrate the dev and E2E databases.
3. **application-api: handlers and endpoints**
   - `CatalogueIndex` carries the indexable flag.
   - New endpoints: `GET /recipes/sitemap-feed`, `/recipes/browse`, `/recipes/facets`. They return indexable recipes only and serve from `CatalogueIndex`.
   - `X-Robots-Tag: noindex` on every API response.
   - Problem Details URIs use `App:PublicWebBaseUrl`.
   - Validators for the new queries.
   - Regenerate `openapi/v1.json`.
4. **frontend:** run `generate:api`.

**Gate:** `dotnet build` passes, ArchitectureTests are green, and there is no drift between `openapi` and the generated client.

### W1-F: Frontend foundation (alongside W1)
- **Tokens:** remap `web/src/ui/tokens.css` to the Kitchen tokens, keeping the existing `--ff-*` names and adding the new ones.
  - Berry family, the pastel ground and ink pairs (lavender, mint, peach, rose), and the blush, side and ticket surfaces.
  - `line`, `control-border` `#9a8a90`, `ticket-dash`, gold, rail and LED.
  - Radii 10, 14, 20, 24, 28 and pill; berry-tinted shadows.
  - Display, body, script and mono fonts, and the type scale from `tokens.json`.
- **Global files:** fonts as described above in `web/src/ui/fonts.ts`, `global.css`, theme-color `#fbf5f3`, and the new favicon and Logo (chef-hat fork mark).
- **UI kit restyle:**
  - `Button`: pill shape; variants primary (berry), ghost, tint and dark; sizes 40, 48 and 54px.
  - `Input`, `Select`, `Textarea`, `DateInput`: 48px tall, `radius-md`, a 1.5px control border.
  - Restyle `Tag`, `Chip`, `Tabs`, `Modal`, `Toast`, `Checkbox`, `Stepper`, `ProgressBar`, `Skeleton`, `Avatar` (with a plan badge) and `CategoryDot`.
  - New icons: dice, cart, cloche, heart, comment, bell, shield, chef-hat, drag.
- **New UI kit components:** `ui/Card` (tones), `ui/SummaryCard`, `ui/CategoryTile`.
- **SEO core in `web/src/seo/`:**
  - `siteConfig.ts`, `meta.ts` (`buildPageMeta`, `buildAlternates`), `SeoHead.tsx`, `NoIndexHead`, `JsonLd.tsx` with `serializeJsonLd`, and the `schema.ts` builders.
  - Remove `usePageMeta.ts` once everything uses `SeoHead`.
- **`index.html` and `public/`:** a default description, `og:site_name`, `apple-touch-icon`, a PNG favicon, `manifest.webmanifest` in the new colours, `og-default.png` in the Kitchen style, and `llms.txt`.

### W2: Shell and routes (frontend)
- **Layouts:**
  - **AppLayout:** SidebarNav, TopBar, `main` and the mobile TabBar.
  - **PublicLayout:** a top header and a footer that links Diets, the recipe hubs, Blog, SnapMyFridge, About, Contact, Partners, Terms and Privacy.
  - The router picks the layout per route group.
- **SidebarNav:**
  - The 9 destinations in design order, with guest locks and staff entries.
  - The SnapCard teaser (hidden on the Snap pages) and the Caveat quote card.
  - Footer links: Plans · Account · About · Contact · Blog.
- **TopBar:** a global search pill that goes to `/search?q=`, the language switcher, the avatar with its menu (Log out moves here), and Log in / Sign up for guests.
- **TabBar:** floating and 68px tall. The More sheet holds My Kitchen, Planner, Cookbooks, Shopping list, Account, Plans, My recipes, Scan history, Diets, About and Blog, plus Company and Admin where they apply, and Log out.
- **Routes:**
  - The `/:lang` switch by auth, using the session hint.
  - New app routes: `shopping-list` (with the anchor redirect) and `fridge/snap`.
  - New public routes as stubs: `snap-my-fridge`, `recipes/cuisine/:c`, `recipes/course/:c`, `blog`, `blog/:slug`. Add all of them to `OPEN_WHILE_CLOSED`.
- **Indexing:**
  - `NoIndexHead` on every private route (the full list is in SEO plan W1-10).
  - Strip the query from the Pro page's canonical.
  - Set `<html lang>` per page.

**Gate:** every route renders in the right layout at 1280, 900 and 390px, including admin and company.

### W3: Signature components (frontend)
- **`features/spin/`:** `HandBell` (a real button), `ForkLoader` (`role="status"`), `TicketPrinter` (`aria-hidden`; it prints the real titles and the user's name), `TicketRail` and `useSpinShow`.
- **`ui/RecipeTicket`:** clip, mono header, zigzag edge, tilt and drop-in; diets, uses and missing; a footer with the Fork-o-meter score, the comment count, save and "Cook this →". It keeps the `footerAction` slot.
- **`ui/MenuTicket`.**
- **Snap loader pieces.**
- **RecipeCard:** restyled for compact lists. It gets image `width`/`height` and `alt={title}`.
- **i18n strings** for the loader and printer copy.

### W4: Core flow screens, with the SEO work on the same screens (frontend)
- **Landing:**
  - From the design: the hero with an inline product field, quick chips and the bell; How it works as tickets; dishes on the rail; diets as chip links; and the guest vs account cards. The price tiers stay.
  - **SEO additions:**
    - The H1 states the value proposition, and the H2s match search intents.
    - A "Browse recipes" section linking the cuisine and course hubs.
    - Links to SnapMyFridge.
    - A "From the blog" slot, filled in W9.
    - `SeoHead` with `seo.landing.*`.
- **Fridge:**
  - An add card with an optional expiry date, ProductRows with a CategoryTile and a stepper, and items grouped by category.
  - "Ready to cook" and "Use these first" panels.
  - The page head holds the switcher, Snap and New fridge.
  - The filters move to Suggestions.
- **Suggestions:**
  - A single spin hero with the bell and the show, filter chips, the ticket rail and MenuTickets.
  - All existing states stay.
  - Fix the deferred issue where a spin before `/me` loads does nothing, if it still happens.
- **Recipe:**
  - From the design: a two-column hero, a Fork-o-meter / Your rating card, Save / Add to cookbook / Plan it / Print, Ingredients with status chips, Method, "Comments · N", and the mobile top bar.
  - **SEO additions:**
    - An attribution block: CC BY-SA for Kaggle, and a source link for gotvach.bg.
    - A visible "Updated {date}".
    - Breadcrumbs.
    - Related recipes as a ticket row.
    - Sized hero images.
    - `noindex` when `!isIndexable`.
  - Pull the page body into a `RecipeArticle` component that the edge Function can reuse.

**Gate:** the guest flow works by hand at desktop and mobile: landing → fridge → spin → recipe.

### W5: My Kitchen (frontend)
- **Kitchen Home** (`features/home`): the spin hero and rail, 4 SummaryCards, and on mobile the greeting, stat tiles and "Tonight".
- **My Kitchen tabs:** horizontal saved cards, saved menus as MenuTickets with "Nothing missing", and my-recipes rows with status chips.
- **Cookbooks:** a 3-photo collage and an upsell tile. `CookbookPage` is styled as the open-cookbook section and keeps the ↑/↓ reorder.
- **Planner:** the week as a slot × day matrix, the "reaches N days ahead" footer, and on mobile a day strip.
- **Shopping list page:** a flat list with sources, the "Done shopping?" and "Fill from planner" cards, and on mobile a ⋯ menu and a sticky CTA.

### W6: Snap, search and account, plus the new public pages (frontend)
- **Snap:**
  - `/fridge/snap`: a two-column review page (polaroid panel, 3 groups) and the new loader. All existing states stay.
  - **Scan history:** sentence-style rows, a quota card and a "photos never kept" aside.
- **Search:** cooking time as chips, numbered pages, horizontal cards with diet chips, and a mobile filter sheet.
- **Diets:** icons and an active-state toggle.
- **Auth:** the shared bell layout and tab strip. Social sign-in, 2FA, lockout and the wizard all stay.
- **Plans:** a Monthly/Yearly toggle, 3 cards, a comparison table, mobile tabs and the VAT note.
- **Account:** an overview layout with a section nav, usage meters and "Member since". All current fields stay.
- **Editor:** course and difficulty as chips, a live RecipeTicket preview, the "How publishing works" aside, and a sticky bar on mobile.
- **New public pages in the Kitchen style:**
  - **SnapMyFridge landing** `/:lang/snap-my-fridge`, as in SEO plan W1-11: definition first, numbered "How it works", "What it recognises", an FAQ with `FAQPage`, and a CTA. It reuses the SnapCard and polaroid visuals.
  - **Recipe hubs** `cuisine/:c` and `course/:c`: an H1, a localized intro, a grid of 24 cards, `?page=`, and sibling links. They read from `browse` and `facets`.

### W7: Pages with no design, plus consent UI (frontend)
- **Kit and token pass:** admin and company pages, about, contact and legal, 404, error, coming-soon and cold-start, the print pages, and all modals. Remove the old parchment and course tints.
- **ConsentBanner** in the Kitchen style, with `useConsent` and analytics off by default. It's rendered after mount; GA itself is wired in W11.

### QA-1: qa-test (alone, Sonnet), for the redesign and W1
- Update the shell selectors and copy assertions:
  - `HeaderBottomTabBar.cy.ts`
  - `guest-a11y-mobile.cy.ts`
  - `guest-navigation.cy.ts`
  - the shopping-list sticky assertions
- Refresh the ~126 visual baselines.
- New component and visual specs: HandBell, ForkLoader (reduced motion), TicketPrinter, RecipeTicket, MenuTicket, SidebarNav, TabBar and More, SummaryCard, CategoryTile, `useSpinShow`, `SeoHead`, `serializeJsonLd` and the schema builders.
- E2E:
  - The guest flow and the spin with skip.
  - Kitchen Home at `/:lang`.
  - `/shopping-list` and its redirect, and `/fridge/snap`.
  - `noindex` on private routes.
  - A gotvach.bg recipe opens for a guest in the app and its document has `noindex`.
- Re-run the 6 stale E2E specs that were fixed on 2026-11-20 but never run: account, guest-plan-gates, guest-recipe, print-rules, shopping-list, shopping-list-float.
- xUnit:
  - The `ContentSource` backfill and the `IsIndexable` truth table.
  - The feeds, browse, facets and `related` never return gotvach.bg, unlisted or deleted recipes.
  - `X-Robots-Tag` is sent.
  - The 6 redesign fields.

**Gate:** all touched specs are green. The redesign is complete and usable at this point.

### W8: SEO rendering (frontend)
Built on the finished layouts; the details are in SEO plan W2.
- **Prerender:** `web/scripts/prerender.tsx` prerenders the landing, About, Contact, Pro, Diets, Terms, Privacy, SnapMyFridge landing and 404 pages, per language, using PublicLayout. It also writes `_redirects` and `sitemaps/static.xml`, and runs the build checks.
- **Functions:**
  - **Recipe:** an indexable recipe gets AppLayout + `RecipeArticle` + JSON-LD and the seed script. A gotvach.bg recipe gets the shell with `noindex`. A missing recipe gets a 404, and a pre-launch site gets Coming Soon.
  - **Hubs:** the cuisine and course hub pages.
  - **Sitemaps:** the index, `hubs` and `recipes-N` files.
  - **Root:** a 302 by `Accept-Language`.
- **Robots and headers:** `robots.txt` (staging variant), the `_headers` caching rules, `vite.functions.config.ts`, and `wrangler pages dev`.
- **Client seeding:** the SPA seeds TanStack Query from `ff-seed`, with no hydration.

### W9: Blog (frontend)
- **Pipeline:** a `virtual:blog` Vite plugin (gray-matter), and rendering with `react-markdown` + `remark-gfm` with `skipHtml`.
- **Pages, in the Kitchen style:**
  - The blog index `/:lang/blog`: main articles first, then the rest, 12 per page.
  - The article template, using **the slot order in `docs/blog-drafts/README.md` §2**: breadcrumbs, H1, summary, meta, hero, takeaways, contents, body, inline and end feature cards, recipe cards, FAQ, related posts, and the mobile "Open in FridgeFork" bar.
  - The pre-launch rule: `cta.href` is rewritten to `/snap-my-fridge`.
  - The E3-BG `allowNonIndexableRecipes` exception.
- **Content:**
  - Support `draft: true`.
  - Move the finished articles from the content track into `web/content/blog/{lang}/`.
  - Add `authors.json` and write `sitemaps/blog.xml`.
- **Links into the blog:**
  - On public pages: the landing page's "From the blog", the SnapMyFridge landing, the Plans "Learn more" links, About, Privacy, Diets and the hubs (README §3).
  - The **in-app blog links sweep** in README §4, using the `blogLinks.*` keys on the screens rebuilt in W4–W6.
- **Build check:** no gotvach.bg recipe is linked from any post except E3-BG.

### Blog content track (runs alongside the code waves)
The orchestrator assigns this track to a general-purpose content agent. It owns `docs/blog-drafts/**`; `frontend` places the files under `web/`. The track has no dotnet work, so it never collides with the one-dotnet-agent rule.
- **BC1 (after W1): pick recipes.** This can run alongside W2–W5.
  - Use the new `browse` endpoint, or read-only `sqlcmd`, to pick 2–4 **indexable** recipe slugs per article. Prefer recipes with a real photo and reviewed EN and FI translations; never gotvach.bg recipes, except in E3-BG.
  - **E3-FI:** find the traditional Finnish recipes in the database. If fewer than the article needs are indexable, fill with Swedish recipes, and adjust the text ("Nordic classics" where needed).
  - Re-run `find-bulgarian-classics.sql` for E3-BG and confirm those recipes are still listed.
  - Add the cuisine and course hub links using the slugs from `facets`.
  - Add `manage-restaurant-kitchens` to the README placement map. Its links go to Contact, Pro, the company area help link, C1 and `llms.txt`.
- **BC2 (alongside W3–W6): images.**
  - Pick, crop and convert the 21 CC0 hero images and their OG images, and record the credits.
  - `frontend` places them in `web/public/images/blog/`.
- **BC3 (after W6, when the UI is final): EN masters.**
  - Rewrite all 21 articles to the new UI wording and paths: Ring the bell / Spin 3 recipes, Kitchen Home, `/shopping-list`, `/fridge/snap`, the readiness panel, and so on.
  - **B1:** fill in the completed benchmark results from `docs/snapmyfridge-plan.md` S0. Leave costs out.
  - **B3:** match the final privacy policy (blocker cleared).
  - **B2:** add screenshots of the new Snap review step, taken with Cypress by qa-test at QA-1 and placed by `frontend`.
  - Set `authors.json`, the dates, and the length checks (seoTitle ≤ 60 characters, description 150–160).
  - Check every feature claim against the code.
- **BC4 (after BC3): BG and FI adaptations.**
  - Write 38 adapted articles with their own slugs, local sources and units: BFSA for BG, Ruokavirasto for FI, and replace the Finnish fridge-temperature source in A3 for BG.
  - Use the app's glossary terms, so the articles match the BG and FI UI labels.
  - All of them start as `draft: true`. Write `docs/blog-drafts/REVIEW.md` with a checklist per article and language.
- **BC5: user review.**
  - The user approves articles in `REVIEW.md`.
  - The orchestrator flips `draft: false` on the approved ones and re-runs the build checks.
  - Articles that aren't approved stay as drafts and don't block the round.

### W10: Structured data, CWV and AEO (frontend)
- **JSON-LD:** one `@graph` per page that matches the visible content. Recipe pages use `Recipe` with `license` / `isBasedOn` for Kaggle recipes, and no ratings or nutrition. Other page types use the Hub, Blog and FAQ schemas.
- **CWV:** `manualChunks`, an LCP image preload, no layout shift from `ColdStartNotice` or the consent banner, and the spin/ticket animation kept out of the LCP path.
- **Lighthouse CI** on mobile: LCP ≤ 2.5s, INP ≤ 200ms, CLS ≤ 0.1, SEO ≥ 95.
- **Language switcher:** links only to languages that exist.

### W11: GA4 and consent (frontend, then application-api)
- **frontend:**
  - `ga.ts` loads `gtag.js` only after consent, with Consent Mode v2 defaults set to denied.
  - Events: `sign_up_*`, `snap_my_fridge_*`, `recipe_saved`, `meal_plan_created`, `shopping_list_created`, `subscription_started`, `page_view` with the language, `blog_cta_click`, plus **`spin_started` and `spin_skipped`** for the new show. No PII.
  - Add the GA domains to the CSP.
- **application-api:** the GA4 privacy text, a `LegalDocuments.History` version bump, and an E2E re-seed.
- **orchestrator:** `docs/seo.md`, covering Search Console set-up, the env vars (`VITE_SITE_ORIGIN`, `VITE_GA_MEASUREMENT_ID`, `API_ORIGIN`, `VITE_SEO_INDEXABLE`) and the gotvach.bg monitoring.

### QA-2: qa-test (alone, Sonnet), for SEO, blog and GA
- **SEO HTML checks** with `cy.request` against `wrangler pages dev dist`:
  - An indexable recipe's HTML has content and valid JSON-LD.
  - A gotvach.bg recipe returns the shell with `X-Robots-Tag` and no recipe text.
  - Hubs and sitemaps contain no gotvach.bg slug, and the sitemap URLs are all on the site origin.
  - `robots.txt` and `llms.txt` parse.
- **E2E:**
  - Opening the landing, a Kaggle recipe, a hub and a blog post directly.
  - Client navigation leaves no stale head tags.
  - Consent blocks `gtag`.
  - Blog posts link no gotvach.bg recipe except E3-BG.
  - Every `recipes[]` slug is indexable.
  - Draft articles are absent from the index, the sitemaps and hreflang.
  - Every article has a hero image with `alt` and `width`/`height`.
- **Component tests:** markdown renders no raw HTML, the article template slots, and the ConsentBanner.
- **Visual baselines** for the blog, hub and SnapMyFridge landing pages.

### W12: Review and close
- Run the `ui-ux-design-review` skill against `docs/design/kitchen/` at 1280 and 390px.
- Re-run the `seo-audit` skill on the built site.
- Fix the findings, re-run the touched specs, and update memory.

## Backlog (out of scope)
- **Product photos:** a catalogue image field and the content to fill it.
- **Account and recipes:** user-recipe photos, change email and password, recipe drafts, and the diets field in the editor.
- **Search and suggestions:** a web-search toggle, and expiry-ranked suggestions.
- **Interaction:** drag-and-drop reordering, and a menu detail route.
- **Other:** dark mode, localized path slugs, and the CI/CD deploy wiring (a separate task).

## Critical files
- **Frontend:**
  - Tokens, fonts and app shell: `web/src/ui/tokens.css`, `web/src/ui/fonts.ts`, `web/src/app/{AppShell.tsx,router.ts,paths.ts,global.css}`
  - UI kit: `web/src/ui/**`
  - Features: `web/src/features/**`
  - New folders: `web/src/seo/**`, `web/functions/**`, `web/scripts/prerender.tsx`, `web/content/blog/**`
  - i18n and static files: `web/src/i18n/{bg,en,fi}.json`, `web/index.html`, `web/public/{_headers,llms.txt,favicon.svg}`
- **Backend:**
  - Domain and data: `src/FridgeFork.Domain/Recipes/*` (`ContentSource`), `src/FridgeFork.Infrastructure/Persistence/{Migrations,Stores}`, `src/FridgeFork.Importer/**`
  - Application: `src/FridgeFork.Application/Recipes/{RecipeVisibility,RecipeIndexing}.cs` and the Recipes, Saved and Users DTOs
  - API and contract: `src/FridgeFork.Api/Endpoints/*` and `openapi/v1.json`
- **Docs:** `docs/design/kitchen/**`, `docs/seo-plan.md`, `docs/seo.md`, `docs/blog-drafts/**` (the source for W9)

## Verification
- **Each frontend wave:**
  - `npm --prefix web run lint` (ts, stylelint with no hex outside tokens, i18n parity) and `npm --prefix web run typecheck`.
  - A manual check in `npm --prefix web run dev` at 1280, 900 and 390px against the matching `docs/design/kitchen/*.dc.html` screen.
- **Backend:**
  - `dotnet build FridgeFork.sln`; `dotnet ef database update` on the dev and E2E databases.
  - `sqlcmd` counts of `ContentSource` per value.
  - `git diff --exit-code openapi web/src/api/generated`.
- **Build and edge:**
  - `npm --prefix web run build`: the prerender checks pass (one title, description and canonical each, hreflang with self and x-default, `<html lang>`).
  - `npx wrangler pages dev web/dist` with the API on :5180: a Kaggle recipe returns full HTML; a gotvach.bg recipe returns the shell with `noindex` but still loads in a browser; an unknown slug returns 404; the hubs paginate; and no gotvach.bg slug appears in any sitemap.
- **Tests:**
  - QA-1 and QA-2 suites green: xUnit, Cypress component, visual and E2E via `e2e-local.ps1 -Configuration QA -ApiPort 5190`, with `ELECTRON_RUN_AS_NODE` cleared first.
  - Lighthouse CI on the home page, SnapMyFridge, a hub, a recipe and a blog post.
- **Manual:**
  - The Rich Results Test on a recipe, a hub and a blog post.
  - Consent: no Google request before Accept.
  - Reduced motion: no animation, and results appear at once.
  - Full guest and signed-in flows.
