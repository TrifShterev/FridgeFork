# FridgeFork SEO plan

Built with the `seo`, `seo-audit`, `seo-aeo-best-practices`, `programmatic-seo` and `ai-seo` skills, on top of a repo audit and the user's decisions below.

## Decisions (user, 2026-11-15)

| Decision | Choice |
|---|---|
| Indexable recipes | **Every listed recipe** (passes `RecipeVisibility`), photo or not, **except recipes sourced from gotvach.bg** |
| gotvach.bg recipes | Guests may see them inside the app (suggestions, recipe page). They must never be reachable from search: no indexable HTML, not in sitemaps, hubs or any crawlable link |
| Rendering | Edge render in a Cloudflare Pages Function for recipe and hub pages; marketing and blog pages prerendered at build |
| Analytics | GA4 behind a consent banner, plus Search Console |
| Blog | In scope: markdown per language in the repo, prerendered |
| SnapMyFridge landing page | In scope |
| AI bots | `/llms.txt` added; search and training AI bots stay allowed |

Assumption (not asked this round): canonical domain is `https://fridgefork.com`, the domain used by the site's mail. It is one config value (`VITE_SITE_ORIGIN`).

## Context

FridgeFork is a client-only React SPA on Vite, planned for Cloudflare Pages with the .NET API on Azure Container Apps. Every URL serves the same HTML (`<html lang="bg">`, `<title>FridgeFork</title>`): no description, OG, canonical, JSON-LD, robots.txt, sitemap or analytics. Only About and Contact set client-side meta (`web/src/app/usePageMeta.ts`). 404s are soft. Recipes are reachable only through the fridge-driven results page, so every recipe is an orphan for a crawler. The catalogue mixes gotvach.bg-sourced Bulgarian recipes, ~2,000 Kaggle (CC BY-SA 3.0, `ExternalId` `epi:*`) recipes, and Web/User recipes. The site is behind `Launch:Public=false`.

Goal: before launch, every public page except gotvach.bg recipes is crawlable with real HTML, per-language metadata, canonical and hreflang, sitemaps, structured data and internal links; gotvach.bg recipes are reliably kept out of search; measurement and CI gates are in place. No framework migration.

## Audit findings (seo-audit priority order)

| # | Issue | Impact | Fix |
|---|---|---|---|
| 1 | Crawlers get an empty shell for every URL | High | Prerender + Functions (W2) |
| 2 | Recipes are orphans (results need a fridge, `/search` is auth-only, `featured` is random) | High | Hubs + related recipes (W1, W2) |
| 3 | No sitemap, robots.txt or API feed | High | Feed + sitemap Functions (W1, W2) |
| 4 | No way to tell a gotvach.bg recipe from others at runtime; nothing stops them being indexed today once launched | High | `ContentSource` field + `IsIndexable` (W1) |
| 5 | Soft 404s | High | Real 404 (W2) |
| 6 | No canonical/hreflang on most pages; origin from `window.location` | High | `SeoHead` (W1) |
| 7 | Private areas carry no `noindex`; `/pro?gate=&next=` duplicates | Medium | (W1) |
| 8 | Kaggle CC BY-SA attribution only on the photo; gotvach.bg source link not rendered | High (legal, E-E-A-T) | Attribution block (W1) |
| 9 | Empty `alt`, no `width`/`height` | Medium | (W1) |
| 10 | No structured data | Medium | (W4) |
| 11 | Static `<html lang>`; no `content-language` | Low | (W2) |
| 12 | Problem Details URIs use `fridgefork.app` | Low | (W1) |
| 13 | Four font families, no chunk splitting | Medium (CWV) | (W4) |

## Comparison: pasted spec vs this plan

| Topic | Pasted spec | This plan | Why |
|---|---|---|---|
| Rendering | Hybrid; evaluate SSR layer | Prerender marketing + blog; edge Function for recipes and hubs | Pages 20k-file cap; fresh as Web/User recipes arrive; no new infra |
| Indexing scope | "Only recipes with enough original content" | All listed recipes except gotvach.bg | User decision. Risk noted below |
| Excluding a content source | Not covered | `ContentSource` on `Recipe`; one server-side `IsIndexable` rule drives robots, sitemaps, hubs and related links | Exclusion must be decided in one place or it leaks |
| Metadata library | Helmet or equivalent | React 19 native head tags in one `SeoHead` | No dependency |
| JSON-LD | `dangerouslySetInnerHTML` | `textContent` on client, safe string on server | `react/no-danger` rule |
| Content model | New `PublicContent*` tables | Reuse recipes; blog is files | Fewer moving parts |
| Categories | Listed | Cuisine and course hubs with localized intros | programmatic-seo hub-and-spoke |
| Localized path slugs | Proposed | Not done | Marginal gain, high churn |
| `x-default` | Where appropriate | Root `/` (302 by `Accept-Language`, `Vary`) | Reference: root as x-default |
| Hreflang | HTML | HTML + sitemap from one function | Methods must agree |
| Sitemaps | Per language | By content type, 5,000 URLs per file, `lastmod` only | Reciprocity, size limits |
| Analytics | GA4 | GA4 + consent, Consent Mode v2 | GDPR |
| AI/AEO | Not covered | Answer-first copy, FAQ, dates, `llms.txt` | ai-seo |
| E2E | Playwright | Cypress | `AGENTS.md` |
| Infra | In scope | Code + headers in scope; deploy pipeline is the separate CI/CD task | User decision 2026-11-13 |

Adopted unchanged: canonical rules, reciprocal hreflang, robots semantics, private-area noindex, CWV targets, staging noindex, acceptance criteria, CI gates, no invented ratings or nutrition.

## How gotvach.bg recipes are kept out of search

Best practice: use `noindex`, not `robots.txt` `Disallow`. A disallowed URL can still be indexed from links without content, and Google can't see a `noindex` it isn't allowed to fetch.

1. **One rule, server-side.** `Recipe.ContentSource` (`Gotvach`, `Kaggle`, `Web`, `User`, `Admin`) set by the importer, backfilled by migration. `IsIndexable = listed && ContentSource != Gotvach`. Exposed on `RecipeDetailDto` and used by every feed.
2. **No content in crawlable HTML.** The recipe Function, for a non-indexable recipe, returns the plain SPA shell (no recipe text, no JSON-LD, no seed) with `X-Robots-Tag: noindex, nofollow, noarchive` and `<meta name="robots" content="noindex, nofollow">` added to the shell. Guests in a browser still see the recipe because the SPA fetches it from the API.
3. **API responses for them are never indexable.** `GET /recipes/{slug}` adds `X-Robots-Tag: noindex` for non-indexable recipes (the API host also gets a global `X-Robots-Tag: noindex` since nothing under `/api` should rank). The client-side `SeoHead` also renders `noindex` for them.
4. **No discovery path.** Excluded from sitemaps, hubs, related-recipe lists, blog links and `llms.txt`. The in-app guest results page links to them, but that page is client-rendered from a POST, has no crawlable HTML, and carries `noindex`.
5. **No canonical or hreflang** on them, so nothing points search engines at them.
6. **Monitoring.** A CI check asserts that no gotvach.bg slug appears in any sitemap or rendered hub. Post-launch, Search Console is checked for any indexed gotvach.bg URL and the Removals tool is used if one slips through.

Limit, stated plainly: anyone can still paste a gotvach.bg recipe URL or share it. These measures stop search engines, not people.

**One exception, approved by the owner on 2026-11-19:** the Bulgarian-only blog article `bulgarian-classics-from-your-fridge` (E3-BG) may link gotvach.bg recipes. It does this through the frontmatter flag `allowNonIndexableRecipes: true`.
- **frontend:** render these as `rel="nofollow"` cards showing only the title, time and source link. No photo and no schema.
- **qa-test:** the "no gotvach.bg in blog links" check skips this article id only.

## Architecture

```
Cloudflare Pages (fridgefork.com)
  ├─ static prerendered   /{lang}, /about, /contact, /pro, /diets, /terms, /privacy, /snap-my-fridge,
  │                       /blog, /blog/{slug}, 404.html, robots.txt, llms.txt, sitemaps/static.xml, sitemaps/blog.xml
  ├─ Function  /{lang}/recipes/{slug}               indexable → full HTML + JSON-LD, cache 1 d
  │                                                 gotvach.bg → SPA shell + X-Robots-Tag noindex
  ├─ Function  /{lang}/recipes/cuisine/{c}[?page=]  /{lang}/recipes/course/{c}[?page=]  → cache 6 h
  ├─ Function  /sitemap.xml, /sitemaps/recipes-N.xml, /sitemaps/hubs.xml → cache 6 h
  ├─ Function  /  → 302 /{lang} by Accept-Language, Vary: Accept-Language
  └─ SPA fallback (_redirects) → index.html; app routes carry noindex
```

- Client keeps `createRoot().render()`. Edge HTML embeds `<script id="ff-seed" type="application/json">`; the SPA seeds TanStack Query from it. No `hydrateRoot`.
- Pre-launch: API returns 403 `prelaunch`; Functions render Coming Soon with `noindex`; sitemaps list only static open pages and the blog.
- Staging: `VITE_SEO_INDEXABLE=false` → `robots.txt` disallows all, `X-Robots-Tag: noindex`, canonicals point to production.
- No trailing slashes. Prerender writes `dist/en/about.html`.
- One `buildAlternates(path, languages)` feeds `SeoHead`, sitemaps and the language switcher.

## Wave 1 — Data rule, metadata core, marketing pages, API feeds

**domain-data**
1. `Recipe.ContentSource` enum + migration `AddRecipeContentSource`. Backfill: `ExternalId LIKE 'epi:%'` → `Kaggle`; other `Origin=Catalogue` rows imported from the source DB → `Gotvach`; admin-created catalogue → `Admin`; `Origin=Web` → `Web`; `Origin=User` → `User`. Importer sets it on every load path (`CatalogueLoader`, `CsvLoadPlanner`, `E2eSeeder`). Reserve slugs `cuisine`, `course` in `Slug.cs`. Apply to the E2E DB (memory: E2E DB needs migrations).

**application-api**
2. `RecipeIndexing.IsIndexable(recipe)` in `Application/Recipes/` next to `RecipeVisibility`; `CatalogueIndex` carries the flag.
3. `GET /api/v1/recipes/sitemap-feed?page=&pageSize=1000` (anonymous, `.RequireLaunched()`, `public, max-age=3600`): indexable recipes only, `{slug, languages[], updatedAt}`.
4. `GET /api/v1/recipes/browse?cuisine=&course=&page=&pageSize=24` and `GET /api/v1/recipes/facets`: indexable recipes only, served from `CatalogueIndex`.
5. `RecipeDetailDto`: add `UpdatedAt`, `IsIndexable`, `ContentSource`, `Related[]` (6 indexable recipes, same cuisine then course).
6. `X-Robots-Tag: noindex` on all API responses (`SecurityHeadersMiddleware`).
7. Problem Details base URI from `App:PublicWebBaseUrl`.
8. Regenerate `openapi/v1.json`. Handlers get validators; endpoints stay thin.

**frontend**
9. `web/src/seo/`: `siteConfig.ts`, `meta.ts` (`buildPageMeta`, `buildAlternates`), `SeoHead.tsx`, `JsonLd.tsx` + `serializeJsonLd()`, `schema.ts` builders (`organization`, `webSite`, `webPage`, `collectionPage`, `breadcrumbList`, `recipe`, `faqPage`, `blogPosting`). Remove `usePageMeta.ts` after migration.
10. `SeoHead` on every public page, with `seo.*` strings in all three JSON files (title ≤ 60 chars, primary phrase first, brand last; description 150–160). Pro canonical strips the query. `<NoIndexHead/>` on NotFound, ComingSoon, `recipes` (results), `login`, `signup`, `forgot/reset-password`, `confirm-email`, `account`, `dashboard`, `my-recipes/**`, `shopping-list/**`, `fridge/scans`, `search`, `admin/**`. RecipePage renders `noindex` when `!isIndexable`.
11. **SnapMyFridge landing** `/:lang/snap-my-fridge`: definition first, numbered "How it works", "What it recognises and what it doesn't" with dated beta precision, FAQ with `FAQPage`, screenshots with real `alt`, CTA to `/fridge`. In `OPEN_WHILE_CLOSED`; linked from Landing, Pro, footer.
12. Landing: H1 is the value proposition; H2s match query intents; links to hubs, SnapMyFridge, blog.
13. Recipe page: attribution block (Kaggle: "Recipe from a dataset licensed CC BY-SA 3.0" with licence link; gotvach.bg: followed source link, shown to whoever can see the recipe); visible "Updated {date}"; breadcrumb nav; related recipes; `width`/`height` and `alt={title}` on hero and `RecipeCard` images. Placeholder-photo recipes keep the placeholder but no `og:image`/schema image (falls back to the default OG image).
14. `index.html`: default description, `og:site_name`, `apple-touch-icon`, PNG favicon, `manifest.webmanifest`; `public/images/og-default.png`; `public/llms.txt`.

## Wave 2 — Edge rendering, hubs, sitemaps, robots, 404 (frontend)

1. **Prerender** `web/scripts/prerender.tsx` after `vite build`: static router + `renderToString`, per language; writes pages, `404.html`, `_redirects`, `sitemaps/static.xml`. Build gate on title, description, canonical, self hreflang, duplicate head tags.
2. **Recipe Function** `web/functions/[lang]/recipes/[slug].ts`: indexable → `RecipeArticle` + `SeoHead` + `@graph`(Recipe, BreadcrumbList, Organization), hreflang for `recipe.languages`, `s-maxage=86400, stale-while-revalidate=604800`; not indexable (gotvach.bg or served language ≠ requested) → SPA shell with `noindex` meta + `X-Robots-Tag: noindex, nofollow, noarchive`, no content, `private, no-store`; 404 → NotFound with status 404; 403 prelaunch → Coming Soon `noindex`.
3. **Hub Functions** `.../recipes/cuisine/[cuisine].ts`, `.../course/[course].ts`: H1, localized intro per cuisine/course, 24 cards, `?page=N` with self-canonical per page, sibling links, `CollectionPage` + `ItemList` + `BreadcrumbList`. Empty → 404. Hubs linked from Landing and footer so every indexable recipe is ≤ 3 clicks from home. Matching SPA routes.
4. **Sitemap Functions**: index → `static.xml`, `blog.xml`, `hubs.xml`, `recipes-{n}.xml` (5,000 `<loc>`, `<xhtml:link>` alternates incl. self and `x-default`, `<lastmod>`).
5. **Root Function**: `/` → 302 by `Accept-Language` (default `bg`), `Vary`, `no-store`.
6. `robots.txt` at build: `Allow: /`; `Disallow:` private app paths and `/api/`; `Sitemap:` line. No AI-bot groups. No `Disallow` for gotvach.bg recipes (they rely on `noindex`). Staging `Disallow: /`.
7. `_headers`: sitemap caching, `/*.html` `no-cache`, staging `X-Robots-Tag`.
8. `vite.functions.config.ts` bundles the Function code; `wrangler pages dev dist` locally.

## Wave 3 — Markdown blog (frontend)

1. `web/content/blog/{lang}/{slug}.md` with frontmatter `id`, `title`, `description`, `date`, `updated`, `author`, `image`, `tags`.
2. Vite plugin `web/scripts/blogContent.ts` (gray-matter) → `virtual:blog`; render with `react-markdown` + `remark-gfm`, `skipHtml` (rule 8).
3. `/:lang/blog` (12 per page) and `/:lang/blog/:slug`: H1, author, dates, sized hero image, related posts, links to hubs and SnapMyFridge; `BlogPosting`/`CollectionPage` + `BreadcrumbList`; hreflang only where the `id` exists; in `OPEN_WHILE_CLOSED`. Posts never link to gotvach.bg recipes (build check).
4. Prerender writes post pages and `sitemaps/blog.xml`.
5. `authors.json` (name, role, bio, About link) with `Person` schema. Three starter outlines per language; the user writes the copy.

## Wave 4 — Structured data, CWV, AEO (frontend)

1. JSON-LD per page in one `@graph`, matching visible content. `Recipe`: name, image (real photos only), description, ingredients, `HowToStep`s, ISO 8601 times, yield, cuisine, category, `suitableForDiet`, `inLanguage`, `dateModified`, author (FridgeFork `Organization`, or `Person` for user recipes), `license` + `isBasedOn` for Kaggle. No ratings, no nutrition.
2. CWV: trim fonts, `font-display: swap`, `manualChunks`, LCP image preload, sized images, no shift from `ColdStartNotice`. Lighthouse CI on mobile: LCP ≤ 2.5 s, INP ≤ 200 ms, CLS ≤ 0.1, SEO ≥ 95.
3. Per-page `<html lang>`; switcher links only to existing languages.

## Wave 5 — GA4 with consent (frontend, application-api)

1. `ConsentBanner` + `useConsent()`, analytics off by default, rendered after mount.
2. `ga.ts`: `gtag.js` only after consent, Consent Mode v2 defaults denied, id from `VITE_GA_MEASUREMENT_ID`, off when empty.
3. Events: `sign_up_started`, `sign_up_completed`, `onboarding_completed`, `snap_my_fridge_started`, `snap_my_fridge_completed`, `recipe_saved`, `meal_plan_created`, `shopping_list_created`, `subscription_started`, `page_view` with `language`. No PII.
4. CSP additions for `googletagmanager.com` and `google-analytics.com`.
5. Privacy text for GA4; `LegalDocuments.History` entry, version bump, E2E re-seed (application-api).
6. Search Console set-up steps in `docs/seo.md` (domain property, sitemap submission, per-locale properties, gotvach.bg URL check).

## Tests (qa-test, after each wave; runs alone)

- **xUnit**: `ContentSource` backfill mapping; `IsIndexable` truth table; sitemap feed, browse, facets and `Related` never return gotvach.bg, unlisted or deleted recipes; API sends `X-Robots-Tag`; 403 pre-launch.
- **Cypress component**: `SeoHead` single tags, reciprocal self-referencing hreflang, `noindex` variants; `serializeJsonLd` escaping; schema builders; `buildAlternates` equals sitemap output; markdown renders no raw HTML.
- **Cypress E2E**: direct open of home pages, a Kaggle recipe, a hub, a blog post; a gotvach.bg recipe opens for a guest in the app and its document has `noindex`; client navigation leaves no stale tags; private routes `noindex`; unknown slug → NotFound; consent blocks `gtag`.
- **SEO HTML checks** (`cy.request` against `wrangler pages dev dist`): indexable recipe HTML has content and valid JSON-LD; a gotvach.bg recipe returns the shell with `X-Robots-Tag: noindex` and no recipe text; hubs and sitemaps contain no gotvach.bg slug; sitemap URLs all on `SITE_ORIGIN`, no private routes; `robots.txt` and `llms.txt` parse; no staging origins.
- **CI gates** (for the CI/CD task): prerender validation; SEO spec; "no gotvach.bg URL in sitemaps or hubs"; no `noindex` on an indexable production page.

## Ownership and dispatch

| Owner | Work |
|---|---|
| domain-data | `ContentSource` + migration + importer + E2E seeder, reserved slugs |
| application-api | `IsIndexable`, feeds, `RecipeDetailDto`, API `X-Robots-Tag`, Problem Details URI, OpenAPI, privacy version bump |
| frontend | `web/src/seo/**`, `web/functions/**`, `web/scripts/**`, `web/content/**`, pages, hubs, blog, consent + GA, headers, robots, llms.txt, i18n |
| qa-test | Tests, after each wave |
| orchestrator | `docs/seo.md`, `.gitignore` for the Functions build output |

Order in Wave 1: domain-data → application-api → frontend (frontend's `web/src/seo/` core can start in parallel). One dotnet agent at a time, main checkout; qa-test alone at wave end.

## Dependencies, assumptions, risks

- New web dev dependencies: `wrangler`, `@lhci/cli`, `gray-matter`. Runtime: `react-markdown`, `remark-gfm`.
- Assumes Cloudflare Pages Functions with an `API_ORIGIN` variable. Deploy wiring and env vars are the CI/CD task; `docs/seo.md` lists them.
- **Thin-content risk (from programmatic-seo and seo-audit):** indexing placeholder-photo recipes adds pages with weaker signals, and the helpful-content system is site-wide. Mitigation: full translated content on each page, attribution, related links, and a Search Console review four weeks after launch. If many show "Crawled – currently not indexed", revisit the rule.
- Kaggle recipes are a public dataset copied elsewhere on the web, so some pages may be clustered as duplicates. EN/FI translations and FridgeFork-specific elements (servings scaling, diet tags, fridge matching CTA) add unique value.
- Backfill accuracy for `ContentSource` depends on `ExternalId` patterns; domain-data confirms the mapping on the dev DB before the migration is applied elsewhere.
- Keyword research for titles, hub intros and blog topics is content work; strings are editable without code changes.

## Verification (end to end)

1. `dotnet ef database update ...` on dev and E2E DBs; spot-check `ContentSource` counts per value with `sqlcmd`.
2. `npm --prefix web run build`: prerendered pages each have one title, description, self-canonical, hreflang with self + x-default, JSON-LD, `<html lang>`; `404.html`, `robots.txt`, `llms.txt`, `_redirects`, static and blog sitemaps exist.
3. `npx wrangler pages dev web/dist` with the API on :5180: a Kaggle recipe returns full HTML and `Recipe` JSON-LD; a gotvach.bg recipe returns the shell with `X-Robots-Tag: noindex` and loads in a browser; unknown slug → 404; a hub paginates; no gotvach.bg slug in any sitemap.
4. `npm --prefix web run lint && npm --prefix web run typecheck`; `dotnet build FridgeFork.sln`; `git diff --exit-code openapi web/src/api/generated`.
5. `dotnet test FridgeFork.sln` (Docker on); Cypress via `e2e-local.ps1 -Configuration QA -ApiPort 5190`.
6. Lighthouse CI on home, SnapMyFridge, a hub, a recipe, a post.
7. Rich Results Test and Schema Markup Validator on a recipe, a hub, a post and the home page (manual).
8. Consent: no `googletagmanager.com` request before accept; `sign_up_completed` fires after.
9. Post-deploy monitoring: sitemaps accepted; `site:fridgefork.com` and Search Console show no gotvach.bg URL.
