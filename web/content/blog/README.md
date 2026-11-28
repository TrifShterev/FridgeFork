# Blog content

Articles are Markdown files with YAML front-matter. The build turns them into pages: nothing here is HTML, and raw HTML in a body is refused.

```
web/content/blog/
├─ authors.json              author id -> { type, name, role{bg,en,fi}, bio{bg,en,fi}, href }
├─ en/{slug}.md              one file per article and language; the file name is the URL slug
├─ bg/{slug}.md              use a transliterated, lower-case ASCII slug (bulgarski-klasiki-ot-hladilnika)
└─ fi/{slug}.md              each language version has its own slug
web/public/images/blog/      hero images (served as /images/blog/{file})
```

The URL is `/{lang}/blog/{slug}`. The `id` in the front-matter links the language versions (hreflang); every language of one article uses the same `id` (the English slug). A market-only article (Bulgaria or Finland) simply has one file and no sibling.

## Front-matter

| Field | Rule |
|---|---|
| `id` | Same in every language of the article. One article per `id` and language. |
| `title` | The H1. |
| `seoTitle` | At most 60 characters, brand last (`... \| FridgeFork`). |
| `description` | 150 to 160 characters. Shown under the H1 and used as the meta description. |
| `date`, `updated` | `YYYY-MM-DD`. `updated` is the sitemap `lastmod`. |
| `author` | A key of `authors.json`. |
| `image`, `imageAlt` | `image` is a path under `public/` (`/images/blog/{file}.webp`); the file must exist for a published article. WebP, PNG and JPEG sizes are read from the file (1200 x 630 is the plan); a localized `imageAlt` is required. |
| `tags`, `features` | Lists of strings. `tags` pick related posts and the tag labels (`blog.tag.*` in i18n); `features` name the product features the call to action points at. |
| `pillar` | `true` for a main article, the main article's `id` for a supporting one, `false` for a loose one. |
| `takeaways` | The "Key takeaways" box (at least one). |
| `faq` | `[{ q, a }]`. Rendered as an accordion and as `FAQPage` JSON-LD from the same strings. |
| `recipes` | Up to 8 recipe slugs for the recipe cards. See "Recipe slugs" below. |
| `cta` | `{ feature, label, href }`. The body link whose URL equals `cta.href` becomes the inline feature card; the same CTA fills the end card, the side card and the mobile "Open in FridgeFork" bar. |
| `draft` | `true`: built and reachable by URL, but `noindex`, no hreflang, not listed in the index, related posts, landing page, hubs or links, and not in `sitemaps/blog.xml` or `llms.txt`. Remove it (or set `false`) to publish. |
| `allowNonIndexableRecipes` | Owner exception for the Bulgarian classics article only: its recipe cards may link gotvach.bg recipes (nofollow, title and time and source link, no photo, no schema). |

The `# ── PLACEMENT ──` comment block at the top of the drafts is a set of YAML comments and is ignored.

Internal links in the body use the language prefix of the article (`/en/blog/other-slug`). Before launch (build without `VITE_SEO_INDEXABLE=true`) every link and `cta.href` that points into the closed app (`/fridge`, `/dashboard`, `/my-recipes`, `/shopping-list`, ...) is rewritten to `/{lang}/snap-my-fridge`. A published article must only link published articles: the prerender fails on a link to a draft or a missing article.

## Adding a finished article

1. Put the image at `web/public/images/blog/{file}.webp` (1200 px wide, staged food, no identifiable people).
2. Copy the final file to `web/content/blog/{lang}/{slug}.md`, replacing the placeholder copy of the same article (the placeholders are English drafts in all three languages). Keep the same `id`, set `date` and `updated`, and remove `draft: true`.
3. `npm --prefix web run build` (with `VITE_SEO_INDEXABLE=true` for the launch build). The Vite plugin checks the front-matter (lengths, author, image, dates) and the prerender gate checks the generated pages (one title, description and canonical, hreflang, JSON-LD, image sizes, working internal links).
4. A published article appears in the blog index (main articles first, then newest first, 12 per page), in related posts, in `sitemaps/blog.xml`, and in the places that link it (the landing page, the SnapMyFridge landing, the plan rows, the hubs and the in-app help links, see `docs/blog-drafts/README.md` sections 3 and 4). A link is shown only in a language where the article exists and is published; otherwise it is hidden (there is no fallback to another language).

## Figures (images in the body)

A Markdown image on its own line becomes a `<figure>` with the image:

```
![What the screenshot shows, in the article's language](/images/blog/{article}/{lang}/{name}.webp)
```

- Only local paths under `/images/blog/` are accepted (no external URLs, no `..`). Raw HTML is still refused.
- The file must exist under `web/public/`. The build reads width and height from the WebP, PNG or JPEG file and renders `width`, `height`, `loading="lazy"` and `decoding="async"`, so nothing shifts while it loads.
- The alt text is required and must be in the article's language. A missing file, a bad path or an empty alt fails the build (`loadBlogContent` reports it per article).
- Use WebP, 1200 px wide at most. Keep a folder per article and language, for example `public/images/blog/fridge-photo-tips/en/check-these-row.webp`.

## Recipe slugs

Every slug in `recipes` and every `/{lang}/recipes/{slug}` link in a body must be an indexable recipe shown in the article's language. The build checks them against `GET /api/v1/recipes/sitemap-feed` of the API named by `FRIDGEFORK_API_URL` (for example `http://localhost:5180`):

- With nothing to check (no published article links a recipe) no request is made.
- Without `FRIDGEFORK_API_URL`, or with the API unreachable, the check is skipped with a warning. Set `BLOG_REQUIRE_API=1` (CI and the launch build) to make that a failure.
- This is also what keeps gotvach.bg recipes out of the blog: they are never in the feed. Only an article with `allowNonIndexableRecipes: true` is skipped.
