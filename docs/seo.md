# FridgeFork SEO and analytics: operations guide

Plans: `docs/seo-plan.md` (spec) and `docs/redesign-seo-plan.md` (waves W8 to W12). This file is what you do by hand: set-up, environment variables, monitoring and the launch checklist.

## Environment variables

`VITE_*` values are read at **build** time (they are baked into the bundle and the prerendered HTML). `API_ORIGIN` is read at **runtime** by the Cloudflare Pages Functions.

| Variable | When | Where to set it | What it does |
|---|---|---|---|
| `VITE_SITE_ORIGIN` | build | Pages build environment | Public origin without a trailing slash (`https://fridgefork.com`). Used for canonical, hreflang, Open Graph, JSON-LD and the sitemaps. Defaults to `https://fridgefork.com`. Staging builds must set their own origin, or leave the default and stay `noindex`. |
| `VITE_SEO_INDEXABLE` | build | Pages build environment (production only) | `true` lets search engines index: real `robots.txt`, no `noindex`, no staging header. Anything else (the default) renders `noindex` on every page, `Disallow: /` and an `X-Robots-Tag: noindex, nofollow` header. Never set it on staging. |
| `VITE_GA_MEASUREMENT_ID` | build | Pages build environment (production only) | GA4 id (`G-XXXXXXXXXX`). Unset or malformed: analytics is a no-op everywhere (dev, E2E, staging). It only ever loads after the visitor accepts. |
| `VITE_API_BASE_URL` | build | Pages build environment | API origin for the browser and for the CSP `connect-src` and `img-src`. |
| `VITE_IMG_ORIGIN` | build | Pages build environment | Photo CDN origin, added to the CSP `img-src`. |
| `API_ORIGIN` | runtime | Pages project: Settings, Variables (also for Preview) | Origin the edge Functions call for recipes, hubs and sitemap feeds. Without it the Functions cannot render recipe pages. |
| `FRIDGEFORK_API_URL` | build | Pages build environment (and CI) | Lets the prerender read the API: it verifies that every blog `recipes[]` slug is indexable, bakes the blog recipe cards into the HTML, and reads the hub list (`GET /recipes/facets`) so the static landing, header and footer link real cuisine and course hubs (and `llms.txt` lists them). **Required for a production build**: unset, the pages still build but crawlers see no hub links and no blog recipe cards (only plain slug links), and the build logs a warning for each. |
| `BLOG_REQUIRE_API` | build | `1` in CI and in the launch build | Turns the missing or unreachable `FRIDGEFORK_API_URL` above into a build failure, so the blog recipe check can never be skipped silently. |

The CSP (`web/public/_headers`) is a template: the build fills in the API and image origins. The Functions copy the security headers of the built shell (`src/edge/respond.ts`), so `_headers` is the single source and the edge copy cannot drift.

## Search Console

1. Add a **Domain property** for `fridgefork.com` (DNS TXT verification at the registrar or Cloudflare DNS). A domain property covers `www`, every protocol and all of `/bg`, `/en` and `/fi`: no per-locale properties are needed.
2. Optionally add URL-prefix properties for `https://fridgefork.com/bg/`, `/en/` and `/fi/` to get a per-language performance view and per-language URL inspection.
3. **Sitemaps:** submit `https://fridgefork.com/sitemap.xml` (the index; it lists the static, blog and recipe sitemaps). Check Sitemaps shows Success and that the discovered URL count is close to the page count the build log prints.
4. **Launch day only:** deploy the production build with `VITE_SEO_INDEXABLE=true`, run URL inspection on `/en`, one recipe, one hub and one blog post, then use Request indexing for those.
5. Under Settings, Crawl stats, check later that crawl requests are answered 200 and the host status is healthy.

## GA4 property set-up

Create the property in the Google Analytics admin, then:

- **Data stream:** Web, `https://fridgefork.com`. Turn **Enhanced measurement page changes on browser history events off** (the app sends its own `page_view`). Leave the other enhanced measurements off unless needed: the app already reports the events it cares about.
- **Data collection:** do **not** turn on Google signals. Do not enable advertising features, user-ID or User-provided data collection.
- **Data retention:** event data retention **2 months** (the minimum; 14 months is the maximum and not needed), "Reset user data on new activity" off.
- **IP and location:** GA4 does not log or store IP addresses; nothing to switch on. Region data is derived from the request and is the only location signal.
- **Data sharing settings:** switch off Google products and services, benchmarking and technical support sharing. Keep modelling off.
- **Data processing terms:** accept the Data Processing Amendment (Admin, Account settings). The processor is Google Ireland Limited.
- **Consent Mode:** the site sets the four signals to denied before anything else and grants only `analytics_storage` after acceptance. In GA4 the Consent settings page may show the status after the first accepted visits.
- Mark `sign_up_complete`, `snap_my_fridge_confirmed` and `subscription_started` as key events if conversions are needed.
- Verify with Admin, DebugView on a production build after accepting: `page_view` should arrive with `page_location` free of query strings.

What the app sends is listed in the privacy policy and, for engineering, in the handoff of wave W11: event names `sign_up_start`, `sign_up_complete`, `snap_my_fridge_start`, `snap_my_fridge_reviewed`, `snap_my_fridge_confirmed`, `recipe_saved`, `meal_plan_created`, `shopping_list_created`, `subscription_started`, `blog_cta_click`, `spin_started`, `spin_skipped` and `page_view`; parameters are plan or feature names, counts (capped at 50), a language, a method or a kind. Never an e-mail, a name, an id of a person, text a person typed or a search query.

## gotvach.bg monitoring

gotvach.bg recipes may open for a guest inside the app but must never reach a search engine (`noindex` and `X-Robots-Tag`, no sitemap or hub entry, no crawlable link; the one exception is the blog article `bulgarian-classics-from-your-fridge`, whose cards are `nofollow`). These checks watch for a leak.

- **CI:** a check fails the build if a gotvach.bg slug appears in any sitemap or rendered hub.
- **Search Console, URL inspection:** inspect a known gotvach.bg recipe URL. Expected: "URL is not on Google", reason "Excluded by `noindex` tag" (or "Crawled, not indexed").
- **Search Console, Pages report:** after the first crawl, open Not indexed and filter by "Excluded by noindex tag". A gotvach.bg URL under Indexed is a leak.
- **`site:` queries (weekly for the first month, then monthly):**
  - `site:fridgefork.com inurl:/recipes/ gotvach` and a few known gotvach.bg recipe titles in Bulgarian (`site:fridgefork.com "<title>"`). Zero results expected.
  - `site:fridgefork.com` count versus the Search Console indexed count.
- **Sitemaps:** open `/sitemaps/recipes-*.xml` and spot-check ten slugs: each is indexable and none is a gotvach.bg recipe.
- **If one slips through:** make sure the page returns `noindex`, then use the Removals tool in Search Console (temporary removal of the URL) and keep it in the report until it drops.
- **Four weeks after launch:** review "Crawled, currently not indexed" for thin-content signals (see the risk in `docs/seo-plan.md`).

## Launch checklist

Before:
- [ ] Privacy policy and consent copy approved (GA4 text and version bump are live in all three languages).
- [ ] `VITE_SITE_ORIGIN`, `VITE_API_BASE_URL`, `VITE_IMG_ORIGIN`, `API_ORIGIN`, `FRIDGEFORK_API_URL` and `BLOG_REQUIRE_API=1` set on the production Pages project; `VITE_GA_MEASUREMENT_ID` set only there.
- [ ] Staging has no `VITE_SEO_INDEXABLE` and no `VITE_GA_MEASUREMENT_ID`.
- [ ] 100 percent of recipe translations reviewed (EN and FI); `Launch:Public` ready to switch.
- [ ] `npm --prefix web run lint` and `typecheck` pass; the indexable build passes the prerender gates; no `googletagmanager` in any prerendered HTML.
- [ ] Lighthouse (`npm --prefix web run lighthouse`) meets the targets on the landing, a recipe and a blog post.

Launch:
- [ ] Deploy with `VITE_SEO_INDEXABLE=true`; flip `Launch:Public`.
- [ ] `curl -I` a page: no `X-Robots-Tag: noindex`; `/robots.txt` allows and lists the sitemap; `/sitemap.xml` and its children return 200 on the site origin.
- [ ] Search Console: domain verified, sitemap submitted, request indexing for the key pages.
- [ ] GA4: accept the banner on production, see `page_view` in DebugView, reject and confirm no more hits and no `_ga` cookies.
- [ ] A gotvach.bg recipe returns `noindex` and is in no sitemap.

After:
- [ ] Week 1: Pages report, sitemap status, Crawl stats, `site:` checks.
- [ ] Week 4: thin-content review and the gotvach.bg audit above.
