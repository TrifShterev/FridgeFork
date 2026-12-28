import { createHash } from 'node:crypto';
import { copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, statSync } from 'node:fs';
import path from 'node:path';
import { defineConfig } from 'cypress';
import matter from 'gray-matter';
import { generate } from 'otplib';
import { initPlugin as initVisualRegressionPlugin } from '@pixsame/cypress-plugin-visual-regression-diff/plugins';
import { blogContent } from './scripts/blogContent.ts';
import { i18nBundles } from './scripts/i18nBundles.ts';

const usedTotpCodes = new Set<string>();

interface BlogFact {
  id: string;
  lang: string;
  slug: string;
  title: string;
  pillar: boolean;
  draft: boolean;
  /** The body has a Markdown table / a list / a paragraph that is only the call-to-action link (the inline card). */
  table: boolean;
  list: boolean;
  inlineCta: boolean;
  faq: number;
  /** Front matter `date` / `updated` (YYYY-MM-DD) and a `pillar: <id>` (the id of the main article this one belongs to). */
  date: string;
  updated: string;
  pillarOf: string;
}

/**
 * The blog articles on disk (web/content/blog/{lang}/*.md), read at config time and handed to the specs as
 * `Cypress.expose("blogFacts")`, so no spec hard-codes the article list. Owner: qa-test.
 */
/** A front-matter date (YAML parses it to a Date) as YYYY-MM-DD. */
function isoDay(value: unknown): string {
  return value instanceof Date ? value.toISOString().slice(0, 10) : String(value ?? '').slice(0, 10);
}

function readBlogFacts(): BlogFact[] {
  const root = path.resolve(process.cwd(), 'content', 'blog');
  const out: BlogFact[] = [];
  for (const lang of ['bg', 'en', 'fi']) {
    const dir = path.join(root, lang);
    if (!existsSync(dir)) continue;
    for (const file of readdirSync(dir).filter((name) => name.endsWith('.md'))) {
      const parsed = matter(readFileSync(path.join(dir, file), 'utf8'));
      const data = parsed.data as Record<string, unknown>;
      const cta = (data.cta as { href?: string } | undefined)?.href ?? '';
      const lines = parsed.content.split(/\r?\n/).map((line) => line.trim());
      out.push({
        id: String(data.id ?? ''),
        lang,
        slug: file.replace(/\.md$/, ''),
        title: String(data.title ?? ''),
        pillar: data.pillar === true,
        pillarOf: typeof data.pillar === 'string' ? data.pillar : '',
        date: isoDay(data.date),
        updated: isoDay(data.updated ?? data.date),
        draft: data.draft === true,
        table: lines.some((line) => /^\|.*\|$/.test(line)),
        list: lines.some((line) => /^([-*]|\d+\.)\s+\S/.test(line)),
        inlineCta: cta !== '' && lines.some((line) => line.startsWith('[') && line.endsWith('](' + cta + ')') && !line.slice(1, line.length - cta.length - 3).includes('](')),
        faq: Array.isArray(data.faq) ? data.faq.length : 0,
      });
    }
  }
  return out;
}

/** A guid's 16 bytes in .NET's `Guid.TryWriteBytes` layout (the first three fields little-endian). */
function dotnetGuidBytes(guid: string): Buffer {
  const big = Buffer.from(guid.replace(/-/g, ''), 'hex');
  const out = Buffer.alloc(16);
  big.subarray(0, 4).reverse().copy(out, 0);
  big.subarray(4, 6).reverse().copy(out, 4);
  big.subarray(6, 8).reverse().copy(out, 6);
  big.subarray(8, 16).copy(out, 8);
  return out;
}

/**
 * The id of a saved menu made of three catalogue recipes: the API's `MenuKey.From` (SHA-256 of the three ids in .NET's byte
 * layout, the first 16 bytes with version 8 and the RFC 9562 variant). The API refuses a PUT /me/saved-menus/{menuId} whose
 * id is not this one, so the E2E specs compute it here instead of hard-coding it. Owner: qa-test.
 */
function savedMenuKey(ids: string[]): string {
  const digest = createHash('sha256')
    .update(Buffer.concat(ids.slice(0, 3).map(dotnetGuidBytes)))
    .digest();
  const bytes = Buffer.from(digest.subarray(0, 16));
  bytes[6] = (bytes[6]! & 0x0f) | 0x80;
  bytes[8] = (bytes[8]! & 0x3f) | 0x80;
  const hex = bytes.toString('hex');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/**
 * The e-mail pickup folder the E2E API writes to (web/cypress/scripts/e2e-local.ps1 sets FRIDGEFORK_E2E_MAIL_DIR and the
 * API's Email__Mode=Pickup). Default: <repo>/.local/e2e/mail.
 */
const MAIL_DIR = process.env.FRIDGEFORK_E2E_MAIL_DIR ?? path.resolve(process.cwd(), '..', '.local', 'e2e', 'mail');

interface PickedMail {
  to: string;
  subject: string;
  /** The decoded plain-text body. */
  body: string;
}

/** RFC 2047 encoded words (`=?utf-8?B?...?=`) of a header, decoded; plain text is returned as it is. */
function decodeEncodedWords(value: string): string {
  return value
    .replace(/=\?utf-8\?([BQ])\?([^?]*)\?=/gi, (_match, kind: string, text: string) =>
      kind.toUpperCase() === 'B'
        ? Buffer.from(text, 'base64').toString('utf8')
        : Buffer.from(
            text.replace(/_/g, ' ').replace(/=([0-9A-F]{2})/gi, (_m, hex: string) => String.fromCharCode(parseInt(hex, 16))),
            'latin1',
          ).toString('utf8'),
    )
    .replace(/\s+/g, ' ');
}

/** Reads one .eml of the pickup folder: the To header and the base64 text body (see MimeMessageWriter in the API). */
function readMail(file: string): PickedMail | null {
  const raw = readFileSync(file, 'utf8');
  const split = raw.search(/\r?\n\r?\n/);
  if (split < 0) return null;
  const headers = raw.slice(0, split);
  const to = /^To:\s*(?:.*<)?([^<>\s]+)>?\s*$/im.exec(headers)?.[1];
  const subject = decodeEncodedWords(/^Subject:\s*(.*)$/im.exec(headers)?.[1] ?? '');
  const body = Buffer.from(raw.slice(split).replace(/\s+/g, ''), 'base64').toString('utf8');
  return to ? { to, subject, body } : null;
}

// The smoke test of a deployed environment (cypress/e2e/prod-smoke.cy.ts) runs only with SMOKE=1, and then alone. Its
// run command is documented at the top of the spec.
const SMOKE = process.env.SMOKE === '1';
const SMOKE_SPEC = 'cypress/e2e/prod-smoke.cy.ts';

interface SmokeRequest {
  url: string;
  method: string;
  body?: unknown;
}

/**
 * One HTTP request of the smoke spec, made here so the Cloudflare Access service token never reaches the command log: the two
 * headers are added only when the URL is on one of the two configured hosts, redirects are not followed (so they are never
 * carried to another host) and an error message never quotes them.
 */
async function smokeHttp({ url, method, body }: SmokeRequest) {
  const origins = [process.env.SMOKE_WEB_URL, process.env.SMOKE_API_URL].map((value) => new URL(value ?? '').origin);
  if (!origins.includes(new URL(url).origin)) throw new Error(`smokeHttp: ${url} is not on a configured host`);
  const headers: Record<string, string> = {};
  const { CF_ACCESS_CLIENT_ID: id, CF_ACCESS_CLIENT_SECRET: secret } = process.env;
  if (id && secret) {
    headers['CF-Access-Client-Id'] = id;
    headers['CF-Access-Client-Secret'] = secret;
  }
  if (body !== undefined) headers['Content-Type'] = 'application/json';
  let response: Response;
  try {
    response = await fetch(url, {
      method,
      headers,
      redirect: 'manual',
      body: body === undefined ? undefined : JSON.stringify(body),
      signal: AbortSignal.timeout(60_000),
    });
  } catch (error) {
    throw new Error(`smokeHttp: ${method} ${url} failed (${error instanceof Error ? error.name : 'error'})`);
  }
  return { status: response.status, headers: Object.fromEntries(response.headers), body: (await response.text()).slice(0, 500_000) };
}

// Cypress is the only UI test tool (AGENTS.md). Owner: qa-test.
//
// E2E runs against `vite preview` (port 4173), which proxies /api to the API started in the Testing environment
// (web/cypress/scripts/e2e-local.ps1 does all of it). The API runs with the fake Gemini and fake Turnstile, so a
// run makes zero real external calls. Override the origin with CYPRESS_BASE_URL or `--config baseUrl=...`.
export default defineConfig({
  allowCypressEnv: false,
  e2e: {
    // Smoke: no baseUrl (the spec visits absolute URLs; Cypress must not ping a host without the Access headers).
    baseUrl: SMOKE ? null : (process.env.CYPRESS_BASE_URL ?? 'http://localhost:4173'),
    specPattern: SMOKE ? SMOKE_SPEC : 'cypress/e2e/**/*.cy.ts',
    excludeSpecPattern: SMOKE ? [] : [SMOKE_SPEC],
    supportFile: 'cypress/support/e2e.ts',
    fixturesFolder: false,
    viewportWidth: 1280,
    viewportHeight: 800,
    video: false,
    trashAssetsBeforeRuns: false,
    screenshotOnRunFailure: true,
    defaultCommandTimeout: 8000,
    requestTimeout: 10000,
    retries: { runMode: 1, openMode: 0 },
    setupNodeEvents(on, config) {
      // `cy.matchImage()` for the page-level baselines (cypress/e2e/visual-cooking-time.cy.ts).
      // The plugin registers its own `after:screenshot` hook: it moves a matchImage capture next to its baseline, which is what
      // gets compared. Cypress keeps one handler per event, so ours below would replace it and the committed baselines were never
      // compared (a capture was compared with the leftovers of an earlier run, and a diff passed on a retry). Capture the plugin's
      // handler here and call it first from ours.
      let visualAfterScreenshot: ((details: Cypress.ScreenshotDetails) => unknown) | undefined;
      initVisualRegressionPlugin(((event: string, handler: never) => {
        if (event === 'after:screenshot') visualAfterScreenshot = handler;
        else (on as (name: string, fn: never) => void)(event, handler);
      }) as unknown as typeof on, config);
      config.expose = { ...config.expose, blogFacts: readBlogFacts() };
      if (SMOKE) {
        config.expose.smoke = {
          web: process.env.SMOKE_WEB_URL,
          api: process.env.SMOKE_API_URL,
          target: process.env.SMOKE_TARGET,
          mode: process.env.SMOKE_MODE,
          indexable: process.env.SMOKE_INDEXABLE,
        };
        // Read with cy.env() only (the browser needs them to add the headers to the app's own requests).
        config.env = { ...config.env, SMOKE_CF_ID: process.env.CF_ACCESS_CLIENT_ID, SMOKE_CF_SECRET: process.env.CF_ACCESS_CLIENT_SECRET };
        on('task', { smokeHttp });
      }
      // Screenshots named `b2/<lang>/<file>` (cypress/e2e/b2-screenshots.cy.ts) are also copied to the folder the frontend
      // reads them from: <repo>/.local/redesign/b2-screenshots/<lang>/<file>.png.
      on('after:screenshot', async (details): Promise<Cypress.AfterScreenshotReturnObject> => {
        const moved = (await visualAfterScreenshot?.(details)) as Cypress.AfterScreenshotReturnObject | undefined;
        if (moved) return moved;
        const match = /[\\/]b2[\\/]([a-z]{2})[\\/]([^\\/]+\.png)$/i.exec(details.path);
        if (!match?.[1] || !match[2]) return { path: details.path };
        const target = path.resolve(process.cwd(), '..', '.local', 'redesign', 'b2-screenshots', match[1]);
        mkdirSync(target, { recursive: true });
        copyFileSync(details.path, path.join(target, match[2]));
        return { path: details.path };
      });
      on('task', {
        // Prints accessibility violations (and other diagnostics) to the terminal.
        log(messages: string | string[]) {
          for (const message of Array.isArray(messages) ? messages : [messages]) {
            console.log(message);
          }
          return null;
        },

        // A TOTP code for the seeded admin's base32 key. The API accepts each code once (replay guard, 2 minutes), so
        // hand out the code of the CURRENT 30-second step only if this run has not used it yet; otherwise wait for the
        // next step. The previous/next step codes are not used: they sit on the edge of the API's tolerance and are
        // rejected when the step changes between this task and the submit. With the several admin logins of the suite
        // a login may wait up to ~30 s. Also wait out the last seconds of a step (the submit would cross the boundary).
        // The newest e-mail sent to `to` that holds a confirm-email link: waits (up to 15 s) for the file to appear in the
        // pickup folder, decodes its base64 body and returns the link's path and query (ready for cy.visit) and its parts.
        async mailLink(to: string): Promise<{ path: string; uid: string; token: string; subject: string }> {
          const deadline = Date.now() + 15_000;
          for (;;) {
            if (existsSync(MAIL_DIR)) {
              const files = readdirSync(MAIL_DIR)
                .filter((name) => name.endsWith('.eml'))
                .map((name) => path.join(MAIL_DIR, name))
                .sort((a, b) => statSync(b).mtimeMs - statSync(a).mtimeMs);
              for (const file of files) {
                const mail = readMail(file);
                if (mail?.to.toLowerCase() !== to.toLowerCase()) continue;
                const link = /https?:\/\/[^\s/]+(\/[a-z]{2}\/confirm-email\?uid=([0-9a-f-]{36})&token=(\S+))/i.exec(mail.body);
                if (link?.[1] && link[2] && link[3]) {
                  return { path: link[1], uid: link[2], token: decodeURIComponent(link[3]), subject: mail.subject };
                }
              }
            }
            if (Date.now() > deadline) throw new Error(`No confirmation e-mail for ${to} in ${MAIL_DIR} after 15 s`);
            await new Promise((resolve) => setTimeout(resolve, 300));
          }
        },

        // A set-up scan (SnapMyFridge): posts one PNG to POST /me/fridge/scans the way the browser does (multipart field
        // `file`, Idempotency-Key). Used only to spend quota or create history before a UI step; the spec under test
        // never goes through here. Owner: qa-test.
        async snapScanPost(input: { baseUrl: string; token: string; key: string; fileName: string; pngBase64: string }) {
          const form = new FormData();
          form.append('file', new Blob([Buffer.from(input.pngBase64, 'base64')], { type: 'image/png' }), input.fileName);
          const response = await fetch(`${input.baseUrl}/api/v1/me/fridge/scans`, {
            method: 'POST',
            headers: { Authorization: `Bearer ${input.token}`, 'Idempotency-Key': input.key },
            body: form,
          });
          const text = await response.text();
          return { status: response.status, body: text === '' ? null : JSON.parse(text) };
        },

        // The saved-menu id for three catalogue recipe ids (see savedMenuKey). Used by the Kitchen E2E specs.
        savedMenuKey(ids: string[]): string {
          return savedMenuKey(ids);
        },

        async totp(secret: string): Promise<string> {
          const STEP_SECONDS = 30;
          const SAFETY_SECONDS = 3;
          for (;;) {
            const now = Math.floor(Date.now() / 1000);
            const secondsLeft = STEP_SECONDS - (now % STEP_SECONDS);
            if (secondsLeft > SAFETY_SECONDS) {
              const code = await generate({ secret, strategy: 'totp', epoch: now });
              const key = `${secret}:${code}`;
              if (!usedTotpCodes.has(key)) {
                usedTotpCodes.add(key);
                return code;
              }
            }
            await new Promise((resolve) => setTimeout(resolve, 1000 * (secondsLeft + 1)));
          }
        },
      });
      // Same as the component block: a long E2E run (the story specs run 20-40 tests on one browser) keeps every test's
      // command-log snapshot in memory by default (50), and the Electron renderer died on the long manual runs. Run mode
      // keeps none; interactive (`cypress open`) keeps 50 so time-travel still works.
      return { ...config, numTestsKeptInMemory: config.isInteractive ? 50 : 0 };
    },
  },
  component: {
    // Its own optimized-deps cache: the component dev server must never re-optimize node_modules/.vite, the cache the
    // developer's `vite` dev server (:5173) serves from. Re-optimizing there changes the chunk hashes of an open tab and
    // breaks its lazy imports ("Failed to fetch dynamically imported module"). cacheDir is relative to the Vite root (web/).
    devServer: {
      framework: 'react',
      bundler: 'vite',
      // strictPort false: if :5173 (the developer's dev server) is taken, Vite moves to the next free port instead of failing.
      // Project plugins the app needs: `virtual:blog/links` (blogContent) and the i18n group bundles (i18nBundles).
      // A dummy GA id switches the analytics module on for component specs only: nothing is sent until a spec grants
      // consent, and those specs stub every Google host. The E2E build is configured by e2e-local.ps1 (analytics-free by default).
      viteConfig: {
        cacheDir: 'node_modules/.vite-cypress',
        server: { strictPort: false },
        plugins: [blogContent(), i18nBundles()],
        define: { 'import.meta.env.VITE_GA_MEASUREMENT_ID': JSON.stringify('G-TEST000000') },
      },
    },
    // Specs beside the components (src) and the ones qa-test owns (cypress/component).
    specPattern: ['src/**/*.cy.{ts,tsx}', 'cypress/component/**/*.cy.{ts,tsx}'],
    supportFile: 'cypress/support/component.ts',
    indexHtmlFile: 'cypress/support/component-index.html',
    // Same retry policy as e2e. A long run (81 specs) in Electron used to fail a visual `cy.screenshot` step with a
    // 30 s timeout that passed on a re-run; one retry in run mode absorbs that flake. Open mode keeps no retries.
    retries: { runMode: 1, openMode: 0 },
    // cy.screenshot() waits on responseTimeout (30 s by default). Under a long run the screenshot step of a visual spec
    // hit that limit with 0 pixels of diff; 60 s covers the slow capture. Only affects waits that would otherwise fail.
    responseTimeout: 60000,
    setupNodeEvents(on, config) {
      initVisualRegressionPlugin(on, config);
      // Run mode keeps no per-test snapshots in memory: a long component run otherwise grows the Electron heap (every
      // test's command-log snapshot stays alive) and the screenshot step starts to time out. Interactive (`cypress open`)
      // keeps the default so time-travel still works while debugging.
      return { ...config, numTestsKeptInMemory: config.isInteractive ? 50 : 0 };
    },
    viewportWidth: 800,
    viewportHeight: 600,
    video: false,
  },
});
