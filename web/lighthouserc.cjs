// Lighthouse CI (mobile, Lighthouse's default emulation and simulated slow 4G): `npm run lighthouse` after a build.
//
// Budgets: LCP <= 2.5 s, TBT <= 200 ms (the lab proxy for INP), CLS <= 0.1, SEO >= 95, accessibility >= 95.
//
// By default it serves dist/ with `vite preview` (port 4173), which is enough for the static pages (landing, SnapMyFridge,
// the blog). The recipe and the hub pages are rendered by the edge Functions and need the API, so they are measured against
// `wrangler pages dev` instead:
//   npm run preview:edge -- --binding API_ORIGIN=http://localhost:5190      (in another terminal)
//   LHCI_BASE_URL=http://localhost:8788 LHCI_RECIPE_SLUG=<slug> npm run lighthouse
//
// Environment:
//   LHCI_BASE_URL     use this server and do not start `vite preview`.
//   LHCI_RECIPE_SLUG  a recipe slug (indexable, English): adds the recipe page. Without it the recipe page is not measured.
//   LHCI_HUB_PATH     hub path (default /en/recipes/course/main). Set to "none" to skip it (it needs the API).
//   LHCI_BLOG_PATH    blog article path (default: the first published English article, else the first English one).
//   LHCI_RUNS         runs per page (default 1; use 3 for a stable median).
//   LHCI_STATIC_ONLY  "1": landing, SnapMyFridge and the blog article only (no API needed).
// A build with VITE_SEO_INDEXABLE=true is required for the SEO score: a staging build is noindex, which fails the SEO audit.
const { readdirSync, readFileSync } = require('node:fs');
const { join } = require('node:path');

const base = (process.env.LHCI_BASE_URL ?? 'http://localhost:4173').replace(/\/+$/, '');

function blogPath() {
  if (process.env.LHCI_BLOG_PATH) return process.env.LHCI_BLOG_PATH;
  const dir = join(__dirname, 'content', 'blog', 'en');
  const files = readdirSync(dir).filter((file) => file.endsWith('.md'));
  const published = files.find((file) => !/^draft:\s*true\s*$/m.test(readFileSync(join(dir, file), 'utf8')));
  const chosen = published ?? files[0];
  return chosen ? `/en/blog/${chosen.replace(/\.md$/, '')}` : undefined;
}

const staticOnly = process.env.LHCI_STATIC_ONLY === '1';
const hub = process.env.LHCI_HUB_PATH ?? '/en/recipes/course/main';
const paths = [
  '/en',
  '/en/snap-my-fridge',
  blogPath(),
  ...(staticOnly || hub === 'none' ? [] : [hub]),
  ...(!staticOnly && process.env.LHCI_RECIPE_SLUG ? [`/en/recipes/${encodeURIComponent(process.env.LHCI_RECIPE_SLUG)}`] : []),
].filter(Boolean);

module.exports = {
  ci: {
    collect: {
      url: paths.map((path) => `${base}${path}`),
      numberOfRuns: Number(process.env.LHCI_RUNS ?? 1),
      ...(process.env.LHCI_BASE_URL
        ? {}
        : { startServerCommand: 'npm run preview', startServerReadyPattern: 'Local', startServerReadyTimeout: 60000 }),
      settings: {
        // Mobile is Lighthouse's default form factor (Moto G Power, slow 4G, 4x CPU slowdown). Only the browser flags are set here.
        chromeFlags: '--headless=new --no-sandbox --disable-gpu',
        onlyCategories: ['performance', 'accessibility', 'seo'],
      },
    },
    assert: {
      assertions: {
        'largest-contentful-paint': ['error', { maxNumericValue: 2500, aggregationMethod: 'median-run' }],
        'total-blocking-time': ['error', { maxNumericValue: 200, aggregationMethod: 'median-run' }],
        'cumulative-layout-shift': ['error', { maxNumericValue: 0.1, aggregationMethod: 'median-run' }],
        'categories:seo': ['error', { minScore: 0.95, aggregationMethod: 'median-run' }],
        'categories:accessibility': ['error', { minScore: 0.95, aggregationMethod: 'median-run' }],
      },
    },
    upload: { target: 'filesystem', outputDir: join(__dirname, '..', '.local', 'lighthouse') },
  },
};
