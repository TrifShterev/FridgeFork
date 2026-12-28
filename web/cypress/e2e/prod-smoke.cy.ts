// Smoke test of a DEPLOYED stage or production (docs/deployment-plan.md T1.5, B5). Owner: qa-test.
//
// Read-only: no sign-up, no sign-in (the real Turnstile widget blocks automation and is not worked around), no form
// submission, no AI call, no write. The only non-GET calls are POST /api/v1/suggestions (a computation) and the refused
// calls of the closed mode and the ops jobs (without a key). The browser part fails on any other write.
//
// It is NOT part of the normal suite: without SMOKE=1 the config excludes it (cypress.config.ts) and
// tests/env/e2e/shards.mjs never lists it. With SMOKE=1 it is the only spec.
//
// Run (PowerShell, from the repo root):
//   $env:SMOKE='1'
//   $env:SMOKE_TARGET='stage'                        # stage | production | local
//   $env:SMOKE_MODE='launched'                       # launched | closed (Launch:Public=false)
//   $env:SMOKE_WEB_URL='https://stage.fridgefork.com'
//   $env:SMOKE_API_URL='https://stage-api.fridgefork.com'
//   # behind Cloudflare Access only (both or neither); sent to the two hosts above and nowhere else, never logged:
//   $env:CF_ACCESS_CLIENT_ID='...'; $env:CF_ACCESS_CLIENT_SECRET='...'
//   Remove-Item Env:ELECTRON_RUN_AS_NODE -ErrorAction SilentlyContinue
//   npm --prefix web run cy:run:e2e
// (`npm --prefix web exec cypress` would run in the repo root, on the unrelated example project there.)
//
// SMOKE_TARGET=local (localhost URLs only, the web served by `wrangler pages dev` so that _headers applies) skips what a
// Testing stack over http cannot show: HSTS from the API and the hidden OpenAPI document. SMOKE_INDEXABLE=true|false says
// how the local web build was made (VITE_SEO_INDEXABLE); stage is never indexable, production only when launched.
//
// Cypress removes Content-Security-Policy from the pages it loads, so the policy is checked as a header, not enforced.

type Target = 'stage' | 'production' | 'local';
type Mode = 'launched' | 'closed';

interface SmokeConfig {
  web: string;
  api: string;
  target: Target;
  mode: Mode;
  indexable: boolean;
}

interface HttpAnswer {
  status: number;
  headers: Record<string, string>;
  body: string;
}

const RAW = (Cypress.expose('smoke') ?? {}) as Partial<Record<'web' | 'api' | 'target' | 'mode' | 'indexable', string>>;
const LANGS = ['bg', 'en', 'fi'] as const;
const OPS_JOBS = ['billing', 'scan-retention', 'ai-log-retention', 'nutrition-recalc'];
const ZERO_ID = '00000000-0000-0000-0000-000000000000';

function readConfig(): SmokeConfig {
  const problems: string[] = [];
  const origin = (name: string, value: string | undefined): string => {
    if (!value) {
      problems.push(`${name} is not set`);
      return '';
    }
    try {
      return new URL(value).origin;
    } catch {
      problems.push(`${name} is not an absolute URL`);
      return '';
    }
  };
  const web = origin('SMOKE_WEB_URL', RAW.web);
  const api = origin('SMOKE_API_URL', RAW.api);
  const target = RAW.target as Target;
  const mode = RAW.mode as Mode;
  if (!['stage', 'production', 'local'].includes(target)) problems.push('SMOKE_TARGET must be stage, production or local');
  if (!['launched', 'closed'].includes(mode)) problems.push('SMOKE_MODE must be launched or closed');
  const local = (url: string): boolean => /^https?:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/.test(url);
  if (web && api && target === 'local' && !(local(web) && local(api))) problems.push('SMOKE_TARGET=local is only for localhost URLs');
  if (web && api && target !== 'local' && !(web.startsWith('https://') && api.startsWith('https://')))
    problems.push('stage and production URLs must be https');
  if (target === 'local' && !['true', 'false'].includes(RAW.indexable ?? '')) problems.push('SMOKE_INDEXABLE must be true or false for a local target');
  if (problems.length > 0) throw new Error(`prod-smoke is not configured: ${problems.join('; ')}. See the top of prod-smoke.cy.ts.`);
  const indexable = target === 'local' ? RAW.indexable === 'true' : target === 'production' && mode === 'launched';
  return { web, api, target, mode, indexable };
}

const IS_LOCAL = RAW.target === 'local';
const IS_LAUNCHED = RAW.mode === 'launched';
/** Checks a local http Testing stack cannot show are reported as pending, not silently passed. */
const deployedOnly = IS_LOCAL ? it.skip : it;

describe('Smoke test of a deployed FridgeFork (read-only)', () => {
  let config: SmokeConfig;
  let accessHeaders: Record<string, string> = {};
  let problems: string[] = [];
  let sent: string[] = [];

  /** A request from Node (the Access headers are added there, only for the two hosts). Redirects are not followed. */
  function http(url: string, method = 'GET', body?: unknown): Cypress.Chainable<HttpAnswer> {
    return cy.task<HttpAnswer>('smokeHttp', { url, method, body }, { log: false }).then((answer) => {
      Cypress.log({ name: 'smoke', message: `${method} ${url} -> ${String(answer.status)}` });
      return cy.wrap(answer, { log: false });
    });
  }

  const apiGet = (path: string): Cypress.Chainable<HttpAnswer> => http(`${config.api}${path}`);
  const json = <T>(answer: HttpAnswer): T => JSON.parse(answer.body) as T;

  const escape = (text: string): string => text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

  /** Opens a page of the web host; console errors, failed requests and writes are collected. */
  function visit(path: string): void {
    cy.visit(`${config.web}${path}`, {
      headers: accessHeaders,
      log: false,
      onBeforeLoad: (win) => {
        const original = win.console.error.bind(win.console);
        win.console.error = (...args: unknown[]) => {
          problems.push(`console.error: ${args.map(String).join(' ').slice(0, 300)}`);
          original(...args);
        };
      },
    });
  }

  before(() => {
    config = readConfig();
    cy.env(['SMOKE_CF_ID', 'SMOKE_CF_SECRET'], { log: false }).then((env) => {
      const id = env.SMOKE_CF_ID as string | undefined;
      const secret = env.SMOKE_CF_SECRET as string | undefined;
      if (Boolean(id) !== Boolean(secret)) throw new Error('Set both CF_ACCESS_CLIENT_ID and CF_ACCESS_CLIENT_SECRET, or neither.');
      if (id && secret) accessHeaders = { 'CF-Access-Client-Id': id, 'CF-Access-Client-Secret': secret };
    });
  });

  beforeEach(() => {
    problems = [];
    sent = [];
    // Both hosts and only them: add the Access headers, refuse writes, note failed requests.
    for (const origin of new Set([config.web, config.api])) {
      cy.intercept({ url: new RegExp(`^${escape(origin)}/`), middleware: true }, (req) => {
        Object.entries(accessHeaders).forEach(([name, value]) => {
          req.headers[name.toLowerCase()] = value;
        });
        const path = new URL(req.url).pathname;
        const readOnly = ['GET', 'HEAD', 'OPTIONS'].includes(req.method) || (req.method === 'POST' && path === '/api/v1/suggestions');
        if (!readOnly) {
          problems.push(`write attempted: ${req.method} ${path}`);
          req.destroy();
          return;
        }
        sent.push(`${req.method} ${path}`);
        req.on('after:response', (res) => {
          if (res.statusCode === 404 || res.statusCode >= 500) problems.push(`${String(res.statusCode)} for ${path}`);
        });
      });
    }
  });

  afterEach(function () {
    if (this.currentTest?.state === 'passed') expect(problems, 'console errors, failed requests and writes').to.deep.equal([]);
  });

  describe('API', () => {
    it('/health/ready is 200', () => {
      apiGet('/health/ready').then((res) => expect(res.status, '/health/ready').to.equal(200));
    });

    it(`site-status says ${IS_LAUNCHED ? 'public' : 'not public'} and the catalogue is ready`, () => {
      apiGet('/api/v1/site-status').then((res) => {
        expect(res.status).to.equal(200);
        expect(json<object>(res)).to.deep.include({ isPublic: config.mode === 'launched', catalogueReady: true });
      });
    });

    it('anonymous /me is 401', () => {
      apiGet('/api/v1/me').then((res) => expect(res.status).to.equal(401));
    });

    it('the ops job endpoints are 401 without a key', () => {
      OPS_JOBS.forEach((job) => {
        http(`${config.api}/api/v1/ops/jobs/${job}`, 'POST').then((res) => expect(res.status, job).to.equal(401));
      });
    });

    it('Scalar is not exposed', () => {
      ['/scalar', '/scalar/v1'].forEach((path) => {
        apiGet(path).then((res) => expect(res.status, path).to.equal(404));
      });
    });

    deployedOnly('the OpenAPI document is not exposed', () => {
      apiGet('/openapi/v1.json').then((res) => expect(res.status).to.equal(404));
    });

    it('sends the security headers', () => {
      apiGet('/api/v1/site-status').then((res) => {
        expect(res.headers['x-content-type-options']).to.equal('nosniff');
        expect(res.headers['x-frame-options']).to.equal('DENY');
        expect(res.headers['referrer-policy']).to.equal('no-referrer');
        expect(res.headers['content-security-policy']).to.contain("default-src 'none'");
        expect(res.headers['x-robots-tag']).to.contain('noindex');
        expect(res.headers['server'] ?? '', 'no server product name').not.to.match(/kestrel/i);
      });
    });

    deployedOnly('sends HSTS', () => {
      apiGet('/api/v1/site-status').then((res) => expect(res.headers['strict-transport-security']).to.match(/max-age=\d{7,}/));
    });
  });

  describe('Web host', () => {
    it('sends the security headers', () => {
      http(`${config.web}/en`).then((res) => {
        expect(res.status, 'status of /en (a redirect here usually means Cloudflare Access refused the token)').to.equal(200);
        const csp = res.headers['content-security-policy'] ?? '';
        expect(csp, 'Content-Security-Policy of the web host').to.contain("default-src 'self'");
        if (config.api !== config.web) expect(csp, 'the policy allows the API').to.contain(config.api);
        expect(res.headers['x-content-type-options']).to.equal('nosniff');
        expect(res.headers['x-frame-options']).to.equal('DENY');
        expect(res.headers['referrer-policy']).to.equal('strict-origin-when-cross-origin');
        expect(res.headers['strict-transport-security']).to.match(/max-age=\d{7,}/);
      });
    });

    it('robots.txt and X-Robots-Tag match the environment', () => {
      http(`${config.web}/robots.txt`).then((res) => {
        expect(res.status).to.equal(200);
        const lines = res.body.split(/\r?\n/);
        if (config.indexable) {
          expect(lines).to.include('Allow: /').and.not.include('Disallow: /');
          expect(res.body).to.match(/^Sitemap: https:\/\//m);
        } else {
          expect(lines).to.include('Disallow: /').and.not.include('Allow: /');
        }
      });
      LANGS.forEach((lang) => {
        http(`${config.web}/${lang}`).then((res) => {
          const tag = res.headers['x-robots-tag'] ?? '';
          if (config.indexable) expect(tag, `/${lang}`).not.to.contain('noindex');
          else expect(tag, `/${lang}`).to.contain('noindex');
        });
      });
    });
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the home page renders (${IS_LAUNCHED ? 'landing' : 'coming soon'}) with the right robots meta`, () => {
      visit(`/${lang}`);
      cy.get('html').should('have.attr', 'lang', lang);
      cy.get(`[data-cy="${config.mode === 'launched' ? 'landing' : 'coming-soon'}"]`).should('be.visible');
      cy.get('head meta[name="robots"]').should(($metas) => {
        const content = $metas.toArray().map((meta) => meta.getAttribute('content') ?? '').join(' ');
        if (config.indexable) expect(content).to.contain('index').and.not.to.contain('noindex');
        else expect(content).to.contain('noindex');
      });
      cy.wrap(null).should(() => expect(sent, 'the app reached the API').to.include('GET /api/v1/site-status'));
    });
  });

  (IS_LAUNCHED ? describe : describe.skip)('Launched: the guest can use it', () => {
    LANGS.forEach((lang) => {
      it(`/${lang}: searches products, gets recipes and opens one`, () => {
        apiGet(`/api/v1/products?limit=30&lang=${lang}`).then((res) => {
          expect(res.status).to.equal(200);
          const names = json<{ items: { name: string; isPantryStaple: boolean }[] }>(res)
            .items.filter((item) => !item.isPantryStaple)
            .slice(0, 6)
            .map((item) => item.name);
          expect(names.length, 'products to search for').to.be.at.least(3);

          visit(`/${lang}`);
          cy.get('[data-cy="landing"]').should('be.visible');
          names.forEach((name, index) => {
            cy.get('[data-cy="landing-product-input"]').clear();
            cy.get('[data-cy="landing-product-input"]').type(`${name}{enter}`);
            cy.get('[data-cy="landing-fridge-count"]').should('contain.text', String(index + 1));
          });
          cy.get('[data-cy="landing-cta"]').click();
          cy.get('[data-cy="fridge-item"]').should('have.length', names.length);
          cy.get('[data-cy="fridge-find"]').click();
          cy.get('[data-cy="results-recipe-link"]').should('have.length.at.least', 1);
          cy.get('[data-cy="results-recipe-link"]').first().click();
          cy.get('[data-cy="recipe-page"]').should('be.visible');
          cy.get('[data-cy="recipe-ingredient"]').should('have.length.greaterThan', 0);
          cy.get('[data-cy="recipe-step"]').should('have.length.greaterThan', 0);
        });
      });

      it(`/${lang}: a recipe page shows its photo`, () => {
        apiGet(`/api/v1/recipes/featured?count=1&lang=${lang}`).then((res) => {
          expect(res.status).to.equal(200);
          const [recipe] = json<{ items: { slug: string }[] }>(res).items;
          expect(recipe, 'a featured recipe with a photo').to.not.equal(undefined);
          visit(`/${lang}/recipes/${encodeURIComponent(recipe!.slug)}`);
          cy.get('[data-cy="recipe-photo"]').should('be.visible').and(($img) => {
            expect(($img[0] as HTMLImageElement).naturalWidth, 'the photo loaded').to.be.greaterThan(0);
          });
        });
      });
    });
  });

  (IS_LAUNCHED ? describe.skip : describe)('Closed: the guest endpoints refuse', () => {
    it('products, suggestions, recipes and featured are 403 prelaunch', () => {
      const refused = (answer: HttpAnswer, what: string): void => {
        expect(answer.status, what).to.equal(403);
        expect(json<{ type: string }>(answer).type, what).to.match(/\/problems\/prelaunch$/);
      };
      apiGet('/api/v1/products?search=tom').then((res) => refused(res, 'products'));
      apiGet('/api/v1/recipes/no-such-recipe').then((res) => refused(res, 'recipe'));
      apiGet('/api/v1/recipes/featured').then((res) => refused(res, 'featured'));
      http(`${config.api}/api/v1/suggestions`, 'POST', { items: [{ productId: ZERO_ID }] }).then((res) => refused(res, 'suggestions'));
    });

    it('a guest deep link shows coming soon', () => {
      visit('/en/fridge');
      cy.get('[data-cy="coming-soon"]').should('be.visible');
    });
  });
});
