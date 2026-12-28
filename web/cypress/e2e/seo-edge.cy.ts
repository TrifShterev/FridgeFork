// The Cloudflare Pages Functions (recipe pages, hubs, sitemaps, the root redirect) end to end. They run only under
// `wrangler pages dev`, not under `vite preview`, so this spec needs the edge base URL:
//   powershell -File web/cypress/scripts/e2e-local.ps1 -Edge -Spec cypress/e2e/seo-edge.cy.ts
// (-Edge starts wrangler on 8788 with API_ORIGIN pointing at the E2E API and uses it as the Cypress baseUrl). Against any other
// base URL the spec skips itself. Everything is cy.request on strings: nothing here renders the app. No slug is hard-coded
// except the three gotvach.bg ones of the E2E seed (E2eSeedData.cs); the indexable recipe and the hub are found in the sitemaps.
// Owner: qa-test.
import { LANGS } from '../support/i18n';

const GOTVACH_SLUGS = ['roasted-pepper-salad', 'stuffed-peppers', 'baked-apples'] as const;
const SITE_ORIGIN = 'https://fridgefork.com';

type Res = Cypress.Response<string>;
// Chainables are invariant in their subject; a recursive probe returns "some chain".
// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Chain = Cypress.Chainable<any>;

const get = (path: string, headers: Record<string, string> = {}): Cypress.Chainable<Res> =>
  cy.request<string>({ url: path, headers, followRedirect: false, failOnStatusCode: false });

const dom = (res: Res): Document => new DOMParser().parseFromString(res.body, 'text/html');
const xml = (res: Res): Document => new DOMParser().parseFromString(res.body, 'application/xml');

const header = (res: Res, name: string): string => {
  const value = res.headers[name.toLowerCase()];
  return Array.isArray(value) ? value.join(', ') : (value ?? '');
};

const locs = (res: Res): string[] => Array.from(xml(res).getElementsByTagName('loc')).map((node) => node.textContent ?? '');

interface SitemapUrl {
  loc: string;
  alternates: { hreflang: string; href: string }[];
}

const urlsOf = (res: Res): SitemapUrl[] =>
  Array.from(xml(res).getElementsByTagName('url')).map((node) => ({
    loc: node.getElementsByTagName('loc')[0]?.textContent ?? '',
    alternates: Array.from(node.getElementsByTagName('xhtml:link')).map((link) => ({
      hreflang: link.getAttribute('hreflang') ?? '',
      href: link.getAttribute('href') ?? '',
    })),
  }));

const pathOf = (loc: string): string => new URL(loc).pathname;

/** The JSON-LD scripts of the head, parsed. */
const headJsonLd = (doc: Document): unknown[] =>
  Array.from(doc.head.querySelectorAll('script[type="application/ld+json"]')).map((script) => JSON.parse(script.textContent ?? 'null') as unknown);

const graphTypes = (graph: unknown): string[] => {
  const nodes = (graph as { '@graph'?: { '@type'?: string | string[] }[] })['@graph'] ?? [];
  return nodes.flatMap((node) => (Array.isArray(node['@type']) ? node['@type'] : node['@type'] ? [node['@type']] : []));
};

/** The recipe sitemaps (recipes-1.xml, recipes-2.xml, ... until one is not a sitemap), read directly: the index is tested on its own. */
function recipeSitemaps(): Cypress.Chainable<{ file: string; res: Res }[]> {
  const found: { file: string; res: Res }[] = [];
  const next = (n: number): Chain =>
    get(`/sitemaps/recipes-${String(n)}.xml`).then((res): Chain | undefined => {
      if (res.status !== 200 || !header(res, 'content-type').includes('xml') || n > 50) return undefined;
      found.push({ file: `/sitemaps/recipes-${String(n)}.xml`, res });
      return next(n + 1);
    });
  return next(1).then(() => found);
}

/** Every recipe URL of every recipes-N.xml. */
function recipeUrls(): Cypress.Chainable<SitemapUrl[]> {
  return recipeSitemaps().then((sitemaps) => {
    expect(sitemaps, 'recipe sitemaps').to.not.be.empty;
    return sitemaps.flatMap((sitemap) => urlsOf(sitemap.res));
  });
}

describe('The edge Functions (wrangler pages dev)', () => {
  before(function () {
    get('/sitemaps/hubs.xml').then((res) => {
      if (!header(res, 'content-type').includes('xml')) {
        cy.log('Not running against wrangler pages dev (no /sitemaps/hubs.xml Function): skipping the edge tests');
        this.skip();
      }
    });
  });

  describe('An indexable recipe', () => {
    let kaggle: { url: SitemapUrl; res: Res } | undefined;

    before(() => {
      // The first recipe of the sitemaps whose page carries a licence (a Kaggle recipe).
      recipeUrls().then((urls) => {
        expect(urls.length, 'indexable recipe URLs').to.be.greaterThan(0);
        const probe = (index: number): Chain | undefined => {
          const url = urls[index];
          if (kaggle || !url || index >= 40) return undefined;
          return get(pathOf(url.loc)).then((res): Chain | undefined => {
            if (res.status === 200 && res.body.includes('"license"')) {
              kaggle = { url, res };
              return undefined;
            }
            return probe(index + 1);
          });
        };
        probe(0);
      });
    });

    it('is full HTML, indexable, with one JSON-LD graph (Recipe, license, BreadcrumbList)', () => {
      expect(kaggle, 'a Kaggle recipe with a licence in the sitemap').to.not.be.undefined;
      const res = kaggle!.res;
      expect(res.status).to.eq(200);
      expect(header(res, 'content-type')).to.contain('text/html');
      const doc = dom(res);
      const robots = doc.head.querySelector('meta[name="robots"]')?.getAttribute('content') ?? '';
      expect(robots).to.contain('index');
      expect(robots).not.to.contain('noindex');
      expect(header(res, 'x-robots-tag')).not.to.contain('noindex');
      expect(doc.querySelector('[data-cy="recipe-title"], h1'), 'recipe heading in the HTML').to.not.be.null;

      const graphs = headJsonLd(doc);
      expect(graphs, 'one JSON-LD script in the head').to.have.length(1);
      expect(doc.body.querySelectorAll('script[type="application/ld+json"]')).to.have.length(0);
      expect(graphTypes(graphs[0])).to.include.members(['Recipe', 'BreadcrumbList']);
      const recipe = ((graphs[0] as { '@graph': Record<string, unknown>[] })['@graph'] as Record<string, unknown>[]).find((node) => node['@type'] === 'Recipe');
      expect(recipe?.license, 'Recipe.license').to.be.a('string').and.to.match(/^https:\/\//);
    });

    it('seeds the client: ff-seed parses and holds the recipe as guest data', () => {
      const raw = dom(kaggle!.res).getElementById('ff-seed')?.textContent;
      expect(raw, 'ff-seed script').to.be.a('string');
      const seed = JSON.parse(raw ?? '[]') as { k: unknown[]; d: { slug?: string; languages?: string[] } }[];
      expect(seed).to.be.an('array').and.not.empty;
      const entry = seed.find((item) => item.d?.slug !== undefined);
      expect(entry, 'seed entry with the recipe').to.not.be.undefined;
      expect(pathOf(kaggle!.url.loc)).to.contain(encodeURIComponent(entry!.d.slug!));
      // The query key is the guest key (the last element, `false`, is the signed-in flag).
      expect(JSON.stringify(entry!.k)).to.contain('false');
    });

    it('has hreflang equal to recipe.languages plus x-default, and a self canonical', () => {
      const doc = dom(kaggle!.res);
      const seed = JSON.parse(doc.getElementById('ff-seed')?.textContent ?? '[]') as { d: { languages?: string[] } }[];
      const languages = seed.find((item) => item.d?.languages)?.d.languages ?? [];
      expect(languages).to.not.be.empty;
      const alternates = Array.from(doc.head.querySelectorAll('link[rel="alternate"][hreflang]')).map((link) => link.getAttribute('hreflang'));
      expect([...alternates].sort()).to.deep.eq([...languages, 'x-default'].sort());
      // The same set the sitemap lists for this URL.
      expect(kaggle!.url.alternates.map((alt) => alt.hreflang).sort()).to.deep.eq([...languages, 'x-default'].sort());
      const canonical = doc.head.querySelector('link[rel="canonical"]')?.getAttribute('href');
      expect(canonical).to.eq(kaggle!.url.loc);
    });

    it('preloads the hero image before the first script', () => {
      const html = kaggle!.res.body;
      const head = html.slice(0, html.indexOf('</head>'));
      const preload = head.search(/<link[^>]*rel="preload"[^>]*as="image"/);
      const firstScript = head.indexOf('<script');
      expect(preload, 'image preload in the head').to.be.greaterThan(-1);
      expect(firstScript, 'a script in the head').to.be.greaterThan(-1);
      expect(preload).to.be.lessThan(firstScript);
    });
  });

  describe('A gotvach.bg recipe', () => {
    GOTVACH_SLUGS.forEach((slug) => {
      it(`${slug}: the plain shell, noindex header, no-store, no recipe text, JSON-LD, seed or canonical`, () => {
        get(`/bg/recipes/${slug}`).then((res) => {
          expect(res.status).to.eq(200);
          expect(header(res, 'x-robots-tag')).to.eq('noindex, nofollow, noarchive');
          expect(header(res, 'cache-control')).to.contain('no-store');
          const doc = dom(res);
          expect(doc.getElementById('root'), 'the SPA shell root').to.not.be.null;
          expect(doc.getElementById('ff-seed')).to.be.null;
          expect(doc.querySelectorAll('script[type="application/ld+json"]')).to.have.length(0);
          expect(doc.querySelector('link[rel="canonical"]')).to.be.null;
          expect(doc.querySelector('link[rel="alternate"][hreflang]')).to.be.null;
          expect(doc.querySelector('[data-cy="recipe-title"]'), 'no recipe content').to.be.null;
          expect(doc.querySelector('[data-cy="recipe-ingredients"], [data-cy="recipe-steps"]')).to.be.null;
        });
      });
    });
  });

  describe('Unknown recipes and trailing slashes', () => {
    LANGS.forEach((lang) => {
      it(`/${lang}/recipes/<unknown>: 404 with the shell and noindex`, () => {
        get(`/${lang}/recipes/no-such-recipe-qa-edge`).then((res) => {
          expect(res.status).to.eq(404);
          expect(res.body).to.contain('id="root"');
          expect(`${header(res, 'x-robots-tag')} ${dom(res).querySelector('meta[name="robots"]')?.getAttribute('content') ?? ''}`).to.contain('noindex');
          expect(dom(res).getElementById('ff-seed')).to.be.null;
        });
      });
    });

    it('a trailing slash is a 301 to the slash-less URL', () => {
      get('/en/recipes/no-such-recipe-qa-edge/').then((res) => {
        expect(res.status).to.eq(301);
        expect(header(res, 'location')).to.match(/\/en\/recipes\/no-such-recipe-qa-edge$/);
      });
    });
  });

  describe('Recipe hubs', () => {
    let hubPath = '';

    before(() => {
      get('/sitemaps/hubs.xml').then((res) => {
        expect(res.status).to.eq(200);
        const first = urlsOf(res).find((url) => pathOf(url.loc).startsWith('/en/') && !url.loc.includes('?'));
        expect(first, 'an English hub in hubs.xml').to.not.be.undefined;
        hubPath = pathOf(first!.loc);
      });
    });

    it('is self-canonical, indexable, and its first ticket image is eager with fetchpriority=high', () => {
      get(hubPath).then((res) => {
        expect(res.status).to.eq(200);
        const doc = dom(res);
        expect(doc.head.querySelector('link[rel="canonical"]')?.getAttribute('href')).to.eq(`${SITE_ORIGIN}${hubPath}`);
        expect(doc.head.querySelector('meta[name="robots"]')?.getAttribute('content') ?? '').not.to.contain('noindex');
        const first = doc.querySelector('main img, #root img');
        expect(first, 'first image of the hub').to.not.be.null;
        expect(first!.getAttribute('loading')).to.eq('eager');
        expect(first!.getAttribute('fetchpriority')).to.eq('high');
      });
    });

    it('?page=1 canonicalises to the plain URL and an out-of-range ?page is a 404', () => {
      get(`${hubPath}?page=1`).then((res) => {
        if (res.status === 200) {
          expect(dom(res).head.querySelector('link[rel="canonical"]')?.getAttribute('href')).to.eq(`${SITE_ORIGIN}${hubPath}`);
        } else {
          expect([301, 404]).to.include(res.status);
        }
      });
      get(`${hubPath}?page=9999`).then((res) => {
        expect(res.status).to.eq(404);
        expect(res.body).to.contain('id="root"');
      });
    });
  });

  describe('Sitemaps', () => {
    const MAX_LOCS = 5000;
    it('/sitemap.xml is the sitemap index: static, hubs, recipes and blog files', () => {
      get('/sitemap.xml').then((res) => {
        expect(res.status, '/sitemap.xml status').to.eq(200);
        expect(header(res, 'content-type')).to.contain('application/xml');
        const files = locs(res).map(pathOf);
        expect(files).to.include('/sitemaps/static.xml');
        expect(files).to.include('/sitemaps/hubs.xml');
        expect(files).to.include('/sitemaps/blog.xml');
        expect(files.some((file) => /\/sitemaps\/recipes-\d+\.xml$/.test(file))).to.eq(true);
      });
    });

    it('/sitemaps/hubs.xml is 200', () => {
      get('/sitemaps/hubs.xml').then((res) => expect(res.status).to.eq(200));
    });

    it('every file: no gotvach.bg slug, every URL on the site origin, self + x-default alternates, fewer than 5000 <loc>', () => {
      const check = (file: string, res: Res): void => {
        expect(res.status, file).to.eq(200);
        expect(header(res, 'content-type'), file).to.contain('xml');
        const all = locs(res);
        expect(all.length, `${file} <loc> count`).to.be.lessThan(MAX_LOCS);
        all.forEach((loc) => {
          expect(loc.startsWith(`${SITE_ORIGIN}/`), `${file}: ${loc} on the site origin`).to.eq(true);
          GOTVACH_SLUGS.forEach((slug) => expect(loc, `${file} lists a gotvach.bg recipe`).not.to.contain(`/${slug}`));
        });
        urlsOf(res).forEach((url) => {
          if (url.alternates.length === 0) return;
          expect(url.alternates.map((alt) => alt.href), `${file} ${url.loc} alternates include self`).to.include(url.loc);
          expect(url.alternates.map((alt) => alt.hreflang), `${file} ${url.loc} has x-default`).to.include('x-default');
        });
      };
      recipeSitemaps().then((sitemaps) => {
        sitemaps.forEach((sitemap) => check(sitemap.file, sitemap.res));
      });
      ['/sitemaps/static.xml', '/sitemaps/hubs.xml', '/sitemaps/blog.xml'].forEach((file) => {
        get(file).then((res) => check(file, res));
      });
    });
  });
  describe('The root and the app routes', () => {
    it('/ with Accept-Language: fi is a 302 to /fi, Vary and no-store', () => {
      get('/', { 'Accept-Language': 'fi' }).then((res) => {
        expect(res.status).to.eq(302);
        expect(header(res, 'location')).to.match(/\/fi$/);
        expect(header(res, 'vary').toLowerCase()).to.contain('accept-language');
        expect(header(res, 'cache-control')).to.contain('no-store');
      });
    });

    it('/ without a supported language goes to the default language home', () => {
      get('/', { 'Accept-Language': 'de' }).then((res) => {
        expect(res.status).to.eq(302);
        expect(header(res, 'location')).to.match(/\/(bg|en)$/);
      });
    });

    ['/en/dashboard/cookbooks/1', '/en/fridge/snap', '/fi/shopping-list'].forEach((path) => {
      it(`${path}: 200 with the shell`, () => {
        get(path).then((res) => {
          expect(res.status).to.eq(200);
          expect(res.body).to.contain('id="root"');
        });
      });
    });

    it('/en/about is a static page, not the shell with a fallback', () => {
      get('/en/about').then((res) => {
        expect(res.status).to.eq(200);
        expect(dom(res).querySelector('h1')?.textContent ?? '').to.not.be.empty;
      });
    });

    it('/foo is a 404 with the default-language 404 page', () => {
      get('/foo').then((res) => {
        expect(res.status).to.eq(404);
        expect(dom(res).documentElement.getAttribute('lang') ?? '').to.match(/^(bg|en)$/);
      });
    });

    LANGS.forEach((lang) => {
      it(`/${lang}/nope-404 is a 404 in <html lang="${lang}">`, () => {
        get(`/${lang}/nope-404`).then((res) => {
          expect(res.status).to.eq(404);
          expect(dom(res).documentElement.getAttribute('lang')).to.eq(lang);
        });
      });
    });
  });

  describe('Blog paging', () => {
    it('/en/blog?page=2 is a 301 to the path form /en/blog/page/2', () => {
      get('/en/blog?page=2').then((res) => {
        expect(res.status).to.eq(301);
        expect(header(res, 'location')).to.match(/\/en\/blog\/page\/2$/);
      });
    });

    it('/en/blog/page/2 is a 200 with a self-canonical', () => {
      get('/en/blog/page/2').then((res) => {
        expect(res.status).to.eq(200);
        expect(dom(res).head.querySelector('link[rel="canonical"]')?.getAttribute('href')).to.eq(`${SITE_ORIGIN}/en/blog/page/2`);
      });
    });
  });

  describe('robots.txt and llms.txt', () => {
    it('robots.txt allows crawling, points at /sitemap.xml and has no AI-bot groups', () => {
      get('/robots.txt').then((res) => {
        expect(res.status).to.eq(200);
        expect(res.body).to.match(/^User-agent: \*$/m);
        expect(res.body).to.match(/^Allow: \/$/m);
        expect(res.body).to.match(/^Sitemap: https:\/\/[^\s/]+\/sitemap\.xml$/m);
        const agents = Array.from(res.body.matchAll(/^User-agent:\s*(.+)$/gim)).map((match) => match[1]!.trim());
        expect(agents, 'only the wildcard group').to.deep.eq(['*']);
        expect(res.body).not.to.match(/GPTBot|ClaudeBot|CCBot|Google-Extended|PerplexityBot|anthropic-ai|Bytespider/i);
      });
    });

    it('llms.txt is a markdown index: a # title, a > summary and https links', () => {
      get('/llms.txt').then((res) => {
        expect(res.status).to.eq(200);
        const lines = res.body.split(/\r?\n/);
        expect(lines[0]).to.match(/^# \S/);
        expect(res.body).to.match(/^> \S/m);
        const links = Array.from(res.body.matchAll(/https?:\/\/[^\s)]+/g)).map((match) => match[0]);
        expect(links).to.not.be.empty;
        links.forEach((link) => expect(link.startsWith('https://'), link).to.eq(true));
      });
    });
  });
});

// Build artifacts: no server needed, but they describe the same deploy, so they live here.
describe('The web build (web/dist)', () => {
  const PAGES = ['en', 'bg', 'fi', 'en/about', 'en/blog', 'bg/blog', 'fi/blog'];

  PAGES.forEach((page) => {
    it(`prerendered ${page}.html loads no Google Tag Manager`, () => {
      cy.readFile(`dist/${page}.html`, 'utf8').should('not.contain', 'googletagmanager');
    });
  });

  it('the shell (index.html) loads no Google Tag Manager without an id', () => {
    cy.readFile('dist/index.html', 'utf8').should('not.contain', 'googletagmanager');
  });

  // Cloudflare keeps one rule per path: a second block for a path replaces the first (it once dropped every security header
  // of a staging build).
  it('dist/_headers has each path once: one /* block with the CSP, and noindex in it exactly on a non-indexable build', () => {
    cy.readFile('dist/_headers', 'utf8').then((text: string) => {
      const blocks: { path: string; headers: string[] }[] = [];
      text.split(/\r?\n/).forEach((line) => {
        if (/^[^\s#]/.test(line)) blocks.push({ path: line.trim(), headers: [] });
        else if (/^\s+\S/.test(line)) blocks[blocks.length - 1]?.headers.push(line.trim());
      });
      const paths = blocks.map((block) => block.path);
      expect(paths, 'no path appears twice').to.deep.eq([...new Set(paths)]);
      const all = blocks.filter((block) => block.path === '/*');
      expect(all, '/* blocks').to.have.length(1);
      const names = all[0]!.headers.map((header) => header.split(':')[0]!.toLowerCase());
      expect(names).to.include('content-security-policy');
      // robots.txt is written from the same build flag, independently of _headers.
      cy.readFile('dist/robots.txt', 'utf8').then((robots: string) => {
        const nonIndexable = /^Disallow: \/\s*$/m.test(robots);
        expect(names.includes('x-robots-tag'), 'X-Robots-Tag in the /* block').to.eq(nonIndexable);
      });
    });
  });

  it('dist/_headers CSP has the three GA additions and no unsafe-inline', () => {
    cy.readFile('dist/_headers', 'utf8').then((text) => {
      const csp = /Content-Security-Policy:\s*(.+)/.exec(text)?.[1] ?? '';
      expect(csp, 'a CSP line').to.not.be.empty;
      const directive = (name: string): string => new RegExp(`${name}\\s+([^;]+)`).exec(csp)?.[1] ?? '';
      expect(directive('script-src')).to.contain('https://www.googletagmanager.com');
      expect(directive('img-src')).to.contain('https://*.google-analytics.com');
      expect(directive('connect-src')).to.contain('https://*.google-analytics.com');
      expect(csp).not.to.contain("'unsafe-inline'");
    });
  });
});
