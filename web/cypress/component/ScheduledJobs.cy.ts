/// <reference types="vite/client" />
// The Cloudflare Worker that runs the API's scheduled jobs (web/workers/scheduled-jobs). runScheduledJobs() runs against a fake
// fetch and a fake clock: sleep advances the clock, nothing waits and nothing reaches the network. The settings of wrangler.jsonc
// are read as text (a Vite ?raw import); its JSONC is stripped by a small tokenizer, so the "//" inside a URL survives.
// No DOM is mounted. Owner: qa-test.
import { runScheduledJobs, type JobName, type JobsConfig, type JobsRuntime } from '../../workers/scheduled-jobs/jobs';
import * as workerModule from '../../workers/scheduled-jobs/worker';
import wranglerText from '../../workers/scheduled-jobs/wrangler.jsonc?raw';

const SECOND = 1000;
const MINUTE = 60 * SECOND;
const RUN_LIMIT = 14 * MINUTE;
const CALL_TIMEOUT = 230 * SECOND;

const API = 'https://api.example.test';
const PING = 'https://hc.example.test/ping/weekly-check';
const OPS_KEY = 'OPS-KEY-secret-111';
const ACCESS = { id: 'ACCESS-ID-secret-222', secret: 'ACCESS-SECRET-secret-333' };
const JOBS: JobName[] = ['billing', 'scan-retention', 'ai-log-retention', 'nutrition-recalc'];
const PATH: Record<JobName, string> = {
  billing: '/api/v1/ops/jobs/billing',
  'scan-retention': '/api/v1/ops/jobs/scan-retention',
  'ai-log-retention': '/api/v1/ops/jobs/ai-log-retention',
  'nutrition-recalc': '/api/v1/ops/jobs/nutrition-recalc',
};

/** What the fake API or Healthchecks.io answers: a status and a body, or no answer at all. */
type Outcome = { status: number; body: string } | 'offline' | 'timeout';

const json = (status: number, value: unknown): Outcome => ({ status, body: JSON.stringify(value) });
const text = (status: number, body: string): Outcome => ({ status, body });

type StepStatus = 'done' | 'failed' | 'outOfTime';
interface StepSpec {
  step: string;
  status?: StepStatus;
  processed?: number;
  failed?: number;
}

function stepList(steps: StepSpec[]) {
  return steps.map((s) => ({ step: s.step, status: s.status ?? 'done', processed: s.processed ?? 0, failed: s.failed ?? 0 }));
}

/** A 200 answer of OpsEndpoints (the status enum is camelCase on the wire). */
function answer(job: JobName, over: { enabled?: boolean; moreRemains?: boolean; steps?: StepSpec[] } = {}): Outcome {
  return json(200, {
    job,
    enabled: over.enabled ?? true,
    moreRemains: over.moreRemains ?? false,
    elapsedMs: 1200,
    steps: stepList(over.steps ?? [{ step: 'main', processed: 2 }]),
  });
}

/** The 500 `job-failed` answer (Result() in OpsEndpoints.cs). */
function failure(job: JobName, steps: StepSpec[], extra: Record<string, unknown> = {}): Outcome {
  return json(500, { code: 'job-failed', job, moreRemains: false, elapsedMs: 900, steps: stepList(steps), ...extra });
}

const PREPAID_FAILED: StepSpec[] = [
  { step: 'prepaid-end', status: 'failed' },
  { step: 'confirmations', processed: 1 },
];

interface Call {
  method: string;
  url: string;
  /** The URL without the API origin (or the whole URL for Healthchecks.io). */
  path: string;
  headers: Record<string, string>;
  redirect: unknown;
  body: unknown;
  /** Fake milliseconds when the call started. */
  at: number;
}

interface Script {
  health?: Outcome[];
  healthDefault?: Outcome;
  jobs?: Partial<Record<JobName, Outcome[]>>;
  /** Answer of a job once its queue in `jobs` is empty. */
  jobDefault?: (job: JobName) => Outcome;
  ping?: Outcome[];
  pingDefault?: Outcome;
  /** Fake milliseconds one call of a job takes. */
  cost?: Partial<Record<JobName, number>>;
}

/** The fake API and Healthchecks.io. Every fetch is recorded; the clock moves only by sleep and by job cost. */
class World {
  clock = 0;
  readonly calls: Call[] = [];
  readonly sleeps: number[] = [];
  readonly logs: string[] = [];
  readonly script: Script;
  private readonly queues = new Map<string, Outcome[]>();

  constructor(script: Script) {
    this.script = script;
    this.queues.set('health', [...(script.health ?? [])]);
    this.queues.set('ping', [...(script.ping ?? [])]);
    for (const job of JOBS) this.queues.set(job, [...(script.jobs?.[job] ?? [])]);
  }

  private next(key: string, fallback: () => Outcome): Outcome {
    return this.queues.get(key)?.shift() ?? fallback();
  }

  readonly fetch = async (url: string, init: RequestInit): Promise<Response> => {
    const isPing = url === PING || url.startsWith(`${PING}/`);
    const path = url.startsWith(`${API}/`) ? url.slice(API.length) : url;
    const call: Call = {
      method: init.method ?? 'GET',
      url,
      path,
      headers: { ...(init.headers as Record<string, string> | undefined) },
      redirect: init.redirect,
      body: init.body,
      at: this.clock,
    };
    this.calls.push(call);

    let outcome: Outcome;
    if (isPing) {
      outcome = this.next('ping', () => this.script.pingDefault ?? text(200, 'OK'));
    } else if (path === '/health/ready') {
      outcome = this.next('health', () => this.script.healthDefault ?? text(200, 'Healthy'));
    } else {
      const job = JOBS.find((name) => PATH[name] === path);
      if (!job) throw new Error(`unexpected request to ${path}`);
      this.clock += this.script.cost?.[job] ?? 0;
      outcome = this.next(job, () => this.script.jobDefault?.(job) ?? answer(job));
    }

    if (outcome === 'offline') throw new TypeError('Failed to fetch');
    if (outcome === 'timeout') throw new DOMException('The operation timed out.', 'TimeoutError');
    return new Response(outcome.body, { status: outcome.status });
  };

  readonly runtime: JobsRuntime = {
    fetch: (url, init) => this.fetch(url, init),
    sleep: async (ms) => {
      this.sleeps.push(ms);
      this.clock += ms;
    },
    now: () => this.clock,
    log: (line) => {
      this.logs.push(line);
    },
  };
}

function config(overrides: Partial<JobsConfig> = {}): JobsConfig {
  return { apiOrigin: API, opsKey: OPS_KEY, access: { ...ACCESS }, jobs: JOBS, checkUrl: PING, ...overrides };
}

async function execute(script: Script, cfg: JobsConfig = config()) {
  const world = new World(script);
  const ok = await runScheduledJobs(cfg, world.runtime);
  return { ok, world };
}

/** The call names in order: start, health, the job names, ping (success), fail. */
function label(call: Call): string {
  if (call.url === `${PING}/start`) return 'start';
  if (call.url === `${PING}/fail`) return 'fail';
  if (call.url === PING) return 'ping';
  if (call.path === '/health/ready') return 'health';
  return call.path.split('/').at(-1) ?? call.path;
}

const labels = (world: World) => world.calls.map(label);
const jobCalls = (world: World, job: JobName) => world.calls.filter((call) => call.path === PATH[job]);
const pingCalls = (world: World) => world.calls.filter((call) => call.url === PING || call.url.startsWith(`${PING}/`));
const finalCall = (world: World) => world.calls.at(-1);

/** The JSONC of wrangler.jsonc: comments removed outside strings, then strict JSON. */
function parseJsonc(source: string): unknown {
  let out = '';
  let i = 0;
  let inString = false;
  while (i < source.length) {
    const ch = source.charAt(i);
    const next = source.charAt(i + 1);
    if (inString) {
      out += ch;
      if (ch === '\\') {
        out += next;
        i += 2;
        continue;
      }
      if (ch === '"') inString = false;
      i += 1;
      continue;
    }
    if (ch === '"') {
      inString = true;
      out += ch;
      i += 1;
    } else if (ch === '/' && next === '/') {
      while (i < source.length && source.charAt(i) !== '\n') i += 1;
    } else if (ch === '/' && next === '*') {
      const end = source.indexOf('*/', i + 2);
      if (end < 0) throw new Error('wrangler.jsonc: unterminated comment');
      i = end + 2;
    } else {
      out += ch;
      i += 1;
    }
  }
  return JSON.parse(out);
}

interface Wrangler {
  compatibility_flags: string[];
  workers_dev: boolean;
  preview_urls: boolean;
  env: Record<
    string,
    {
      name: string;
      triggers: { crons: string[] };
      vars: { API_ORIGIN: string; SCHEDULES: Record<string, { jobs: string[]; check: string }> };
      secrets: { required: string[] };
    }
  >;
}

/** Every job name the Worker may be given; a new JobName without an entry here is a type error. */
const KNOWN: Record<JobName, true> = {
  billing: true,
  'scan-retention': true,
  'ai-log-retention': true,
  'nutrition-recalc': true,
};
const isKnownJob = (name: string): boolean => Object.hasOwn(KNOWN, name);

const WEEKDAYS = ['sun', 'mon', 'tue', 'wed', 'thu', 'fri', 'sat'];

/** The message of a rejected promise, or '' when it resolves. */
async function rejectionOf(promise: Promise<unknown>): Promise<string> {
  try {
    await promise;
    return '';
  } catch (error) {
    return error instanceof Error ? error.message : String(error);
  }
}

describe('runScheduledJobs: a whole run', () => {
  it('all OK: start ping, health check, the four jobs in order, then the success ping with one line per job; returns true', () => {
    cy.then(async () => {
      const { ok, world } = await execute({});
      expect(ok).to.equal(true);
      expect(labels(world)).to.deep.equal(['start', 'health', ...JOBS, 'ping']);
      const lines = JOBS.map((job) => `OK ${job}: 2 done`).join('\n');
      expect(finalCall(world)?.body).to.equal(lines);
      expect(world.logs).to.deep.equal([lines]);
      expect(world.sleeps, 'no pause when nothing fails').to.deep.equal([]);
    });
  });

  it('the start ping carries no text', () => {
    cy.then(async () => {
      const { world } = await execute({});
      expect(world.calls[0]?.url).to.equal(`${PING}/start`);
      expect(world.calls[0]?.body).to.equal('');
    });
  });
});

describe('the API is asleep', () => {
  it('503, then no connection, then 200: it waits 10 s between the checks and the jobs then run; returns true', () => {
    cy.then(async () => {
      const { ok, world } = await execute({ health: [text(503, 'Not ready'), 'offline'] });
      expect(ok).to.equal(true);
      expect(labels(world)).to.deep.equal(['start', 'health', 'health', 'health', ...JOBS, 'ping']);
      expect(world.sleeps).to.deep.equal([10 * SECOND, 10 * SECOND]);
    });
  });

  // Each row: the answer that never changes, and the reason the report gives.
  const neverReady: [string, Outcome, string][] = [
    ['503 every time', text(503, 'Not ready'), 'answer 503'],
    ['no connection every time', 'offline', 'no connection'],
  ];
  neverReady.forEach(([name, outcome, lastAnswer]) => {
    it(`never ready (${name}): no job is called, the fail ping is sent, returns false, after about 4 minutes of fake time`, () => {
      cy.then(async () => {
        const { ok, world } = await execute({ healthDefault: outcome });
        expect(ok).to.equal(false);
        for (const job of JOBS) expect(jobCalls(world, job), job).to.have.length(0);
        expect(finalCall(world)?.url).to.equal(`${PING}/fail`);
        expect(world.logs).to.deep.equal([
          `FAILED: the API was not ready after 4 minutes (last answer: ${lastAnswer})`,
        ]);
        expect(world.clock).to.be.within(4 * MINUTE, 4 * MINUTE + 10 * SECOND);
      });
    });
  });
});

describe('moreRemains', () => {
  it('still asking after three calls: exactly three calls, the processed counts summed, a success with the "more remains" note', () => {
    cy.then(async () => {
      const { ok, world } = await execute({
        jobDefault: (job) =>
          job === 'billing'
            ? answer(job, {
                moreRemains: true,
                steps: [
                  { step: 'prepaid-start', processed: 2 },
                  { step: 'confirmations', processed: 3 },
                ],
              })
            : answer(job),
      });
      expect(ok).to.equal(true);
      expect(jobCalls(world, 'billing')).to.have.length(3);
      expect(world.logs[0]).to.include('OK billing: 15 done, more remains for the next run');
      expect(finalCall(world)?.url).to.equal(PING);
      expect(finalCall(world)?.body).to.include('OK billing: 15 done, more remains for the next run');
    });
  });

  it('more remains once, then done: two calls, processed counts summed over both, no note', () => {
    cy.then(async () => {
      const { ok, world } = await execute({
        jobs: {
          billing: [
            answer('billing', {
              moreRemains: true,
              steps: [
                { step: 'prepaid-start', processed: 3 },
                { step: 'confirmations', processed: 4 },
              ],
            }),
            answer('billing', { steps: [{ step: 'prepaid-start', processed: 1 }] }),
          ],
        },
      });
      expect(ok).to.equal(true);
      expect(jobCalls(world, 'billing')).to.have.length(2);
      expect(world.logs[0]).to.equal(
        ['OK billing: 8 done', ...JOBS.slice(1).map((job) => `OK ${job}: 2 done`)].join('\n'),
      );
    });
  });
});

describe('a job answers 500 job-failed', () => {
  // Each row: the first answer of billing, which the retry must recover from.
  const transient: [string, Outcome][] = [
    ['500 job-failed', failure('billing', PREPAID_FAILED)],
    ['no connection', 'offline'],
    ['no answer in time', 'timeout'],
    ['503', text(503, 'busy')],
    ['429', text(429, '')],
  ];
  transient.forEach(([name, first]) => {
    it(`${name} once, then success: one retry, the job is OK "after a retry"`, () => {
      cy.then(async () => {
        const { ok, world } = await execute({ jobs: { billing: [first, answer('billing')] } });
        expect(ok).to.equal(true);
        expect(jobCalls(world, 'billing')).to.have.length(2);
        expect(world.sleeps).to.deep.equal([15 * SECOND]);
        expect(world.logs[0]).to.include('OK billing: 2 done, after a retry');
      });
    });
  });

  it('failing twice: FAILED with the failed step name; the other jobs still run; returns false', () => {
    cy.then(async () => {
      const { ok, world } = await execute({
        jobs: { billing: [failure('billing', PREPAID_FAILED), failure('billing', PREPAID_FAILED)] },
      });
      expect(ok).to.equal(false);
      expect(jobCalls(world, 'billing')).to.have.length(2);
      for (const job of JOBS.slice(1)) expect(jobCalls(world, job), job).to.have.length(1);
      expect(world.logs[0]).to.equal(
        [
          'FAILED billing: answer 500 (failed: prepaid-end), twice',
          ...JOBS.slice(1).map((job) => `OK ${job}: 2 done`),
        ].join('\n'),
      );
      expect(finalCall(world)?.url).to.equal(`${PING}/fail`);
    });
  });
});

describe('409 job-already-running', () => {
  it('waits a minute and tries again: 409, 409, then 200 is OK (three calls, two waits)', () => {
    cy.then(async () => {
      const busy = json(409, { code: 'job-already-running' });
      const { ok, world } = await execute({ jobs: { billing: [busy, busy, answer('billing')] } });
      expect(ok).to.equal(true);
      expect(jobCalls(world, 'billing')).to.have.length(3);
      expect(world.sleeps).to.deep.equal([MINUTE, MINUTE]);
      expect(world.logs[0]).to.include('OK billing: 2 done');
    });
  });

  it('409 three times: FAILED after the third call; the other jobs still run', () => {
    cy.then(async () => {
      const busy = json(409, { code: 'job-already-running' });
      const { ok, world } = await execute({ jobs: { billing: [busy, busy, busy] } });
      expect(ok).to.equal(false);
      expect(jobCalls(world, 'billing')).to.have.length(3);
      expect(world.sleeps).to.deep.equal([MINUTE, MINUTE]);
      expect(world.logs[0]).to.equal(
        ['FAILED billing: 409, an earlier call of this job is still running', ...JOBS.slice(1).map((job) => `OK ${job}: 2 done`)].join('\n'),
      );
    });
  });
});

describe('answers that another call would not change are not retried', () => {
  // Each row: the answer, and the words of the report. A 302 is the Cloudflare Access login page, with a JSON body on top.
  const refused: [string, Outcome, string][] = [
    ['401', text(401, 'unauthorized'), 'the ops key or the service token was refused'],
    ['403', text(403, 'forbidden'), 'the ops key or the service token was refused'],
    ['302 with a success body', json(302, { job: 'billing', enabled: true, moreRemains: false, steps: [] }), 'Cloudflare Access did not accept the service token'],
    ['404', text(404, 'not found'), 'unexpected answer 404'],
  ];
  refused.forEach(([name, outcome, reason]) => {
    it(`${name}: one call, no pause, FAILED with the reason; the other jobs still run; returns false`, () => {
      cy.then(async () => {
        const { ok, world } = await execute({ jobs: { billing: [outcome] } });
        expect(ok).to.equal(false);
        expect(jobCalls(world, 'billing')).to.have.length(1);
        expect(world.sleeps).to.deep.equal([]);
        expect(world.logs[0]).to.include(`FAILED billing: `);
        expect(world.logs[0]).to.include(reason);
        for (const job of JOBS.slice(1)) expect(jobCalls(world, job), job).to.have.length(1);
      });
    });
  });

  it('every call to the API asks for redirect: manual, so a login page behind a redirect is never read as 200', () => {
    cy.then(async () => {
      const { world } = await execute({});
      const api = world.calls.filter((call) => call.url.startsWith(`${API}/`));
      expect(api.length).to.be.greaterThan(0);
      for (const call of api) expect(call.redirect, call.url).to.equal('manual');
    });
  });
});

describe('a 200 that is not this job\'s answer', () => {
  const notTheAnswer: [string, Outcome][] = [
    ['an HTML page', text(200, '<!doctype html><html><body>Sign in</body></html>')],
    ['null', json(200, null)],
    ['another job\'s answer', answer('scan-retention')],
  ];
  notTheAnswer.forEach(([name, outcome]) => {
    it(`${name} is FAILED without a retry`, () => {
      cy.then(async () => {
        const { ok, world } = await execute({ jobs: { billing: [outcome] } });
        expect(ok).to.equal(false);
        expect(jobCalls(world, 'billing')).to.have.length(1);
        expect(world.logs[0]).to.include('FAILED billing: 200, but not an answer of this job');
      });
    });
  });

  it('enabled = false is OK: the job is switched off and did nothing', () => {
    cy.then(async () => {
      const { ok, world } = await execute({ jobs: { billing: [answer('billing', { enabled: false })] } });
      expect(ok).to.equal(true);
      expect(world.logs[0]).to.include('OK billing: switched off in the API settings');
    });
  });
});

describe('time budget', () => {
  it('no call starts when it could pass the 14-minute limit; a job never started for lack of time is FAILED', () => {
    cy.then(async () => {
      // Each billing call takes 400 s and asks for more: the second call starts at 400 s, a third would start at 800 s,
      // and 800 s + the 230 s call limit passes the 840 s (14 min) limit, so no third call is made.
      const { ok, world } = await execute({
        cost: { billing: 400 * SECOND },
        jobDefault: (job) => (job === 'billing' ? answer(job, { moreRemains: true }) : answer(job)),
      });
      expect(ok).to.equal(false);
      const billing = jobCalls(world, 'billing');
      expect(billing.map((call) => call.at)).to.deep.equal([0, 400 * SECOND]);
      for (const call of billing) expect(call.at + CALL_TIMEOUT).to.be.at.most(RUN_LIMIT);
      expect(world.logs[0]).to.equal(
        [
          'OK billing: 4 done, more remains for the next run',
          'FAILED scan-retention: no time left in this run',
          'FAILED ai-log-retention: no time left in this run',
          'FAILED nutrition-recalc: no time left in this run',
        ].join('\n'),
      );
      for (const job of JOBS.slice(1)) expect(jobCalls(world, job), job).to.have.length(0);
      expect(world.clock).to.be.at.most(RUN_LIMIT);
    });
  });
});

describe('Healthchecks.io pings', () => {
  it('a dead Healthchecks.io: each ping is tried 3 times, the jobs still run, nothing throws, returns true', () => {
    cy.then(async () => {
      const { ok, world } = await execute({ pingDefault: 'offline' });
      expect(ok).to.equal(true);
      for (const job of JOBS) expect(jobCalls(world, job), job).to.have.length(1);
      expect(labels(world).filter((name) => name === 'start')).to.have.length(3);
      expect(labels(world).filter((name) => name === 'ping')).to.have.length(3);
      expect(world.logs).to.include('The report did not reach Healthchecks.io.');
    });
  });

  it('a ping that fails twice and then succeeds is delivered on the third try', () => {
    cy.then(async () => {
      const { ok, world } = await execute({ ping: ['offline', text(500, 'down')] });
      expect(ok).to.equal(true);
      expect(labels(world).filter((name) => name === 'start')).to.have.length(3);
      expect(finalCall(world)?.url).to.equal(PING);
      expect(world.logs).not.to.include('The report did not reach Healthchecks.io.');
    });
  });

  it('a dead Healthchecks.io with a failing job: the fail ping is tried 3 times, returns false, does not throw', () => {
    cy.then(async () => {
      const { ok, world } = await execute({
        jobs: { billing: [failure('billing', PREPAID_FAILED), failure('billing', PREPAID_FAILED)] },
        pingDefault: 'timeout',
      });
      expect(ok).to.equal(false);
      expect(labels(world).filter((name) => name === 'fail')).to.have.length(3);
    });
  });
});

describe('secrecy', () => {
  it('the ops key and the Access pair go only to the API origin; a ping carries no header and no secret', () => {
    cy.then(async () => {
      const { world } = await execute({});
      for (const call of world.calls) {
        const toApi = call.url.startsWith(`${API}/`);
        const toPing = call.url === PING || call.url.startsWith(`${PING}/`);
        expect(toApi || toPing, `unexpected origin: ${call.url}`).to.equal(true);
        if (toPing) {
          expect(call.headers, call.url).to.deep.equal({});
          for (const secret of [OPS_KEY, ACCESS.id, ACCESS.secret]) {
            expect(call.url, call.url).not.to.include(secret);
            expect(String(call.body), call.url).not.to.include(secret);
          }
        }
        if (toApi) {
          expect(call.headers['CF-Access-Client-Id'], call.url).to.equal(ACCESS.id);
          expect(call.headers['CF-Access-Client-Secret'], call.url).to.equal(ACCESS.secret);
          expect(call.url, call.url).not.to.include(OPS_KEY);
        }
      }
    });
  });

  it('the ops key is sent to the jobs and not to the health check', () => {
    cy.then(async () => {
      const { world } = await execute({});
      const health = world.calls.find((call) => call.path === '/health/ready');
      expect(health?.headers).not.to.have.property('X-Ops-Key');
      for (const job of JOBS) {
        const [call] = jobCalls(world, job);
        expect(call?.method, job).to.equal('POST');
        expect(call?.headers['X-Ops-Key'], job).to.equal(OPS_KEY);
      }
    });
  });

  it('without access, no Cloudflare Access header is sent (the ops key still is)', () => {
    cy.then(async () => {
      const { ok, world } = await execute({}, config({ access: undefined }));
      expect(ok).to.equal(true);
      for (const call of world.calls) {
        const keys = Object.keys(call.headers);
        expect(keys.filter((key) => key.startsWith('CF-Access')), call.url).to.deep.equal([]);
      }
      expect(jobCalls(world, 'billing')[0]?.headers['X-Ops-Key']).to.equal(OPS_KEY);
    });
  });

  it('a hostile step name, a raw response body and a secret in a 401 never reach a log line or a ping body', () => {
    cy.then(async () => {
      const hostileStep = `evil ${OPS_KEY} ${ACCESS.secret} ${PING}\nFAILED`;
      const { ok, world } = await execute({
        jobs: {
          billing: [
            failure('billing', [{ step: hostileStep, status: 'failed' }], { detail: ACCESS.secret, raw: '<b>evil</b>' }),
            failure('billing', [{ step: hostileStep, status: 'failed' }], { detail: ACCESS.secret, raw: '<b>evil</b>' }),
          ],
          'scan-retention': [text(401, `denied for ${ACCESS.id} with ${OPS_KEY}`)],
        },
      });
      expect(ok).to.equal(false);
      expect(world.logs[0]).to.include('FAILED billing: answer 500 (failed: unknown step), twice');
      const everything = [...world.logs, ...pingCalls(world).map((call) => String(call.body))].join('\n');
      for (const secret of [OPS_KEY, ACCESS.id, ACCESS.secret, PING, 'evil', '<b>', 'denied for']) {
        expect(everything, secret).not.to.include(secret);
      }
    });
  });
});

describe('wrangler.jsonc and the Worker entry', () => {
  const settings = parseJsonc(wranglerText) as Wrangler;

  it('parses once the comments are gone, and the URLs keep their "//"', () => {
    expect(settings.env.stage?.vars.API_ORIGIN).to.equal('https://stage-api.fridgefork.com');
  });

  it('every env: each cron has exactly one SCHEDULES entry, written the same way, and no entry lacks a cron', () => {
    for (const [name, env] of Object.entries(settings.env)) {
      const crons = env.triggers.crons;
      expect(new Set(crons).size, `${name}: duplicate cron`).to.equal(crons.length);
      expect(Object.keys(env.vars.SCHEDULES).sort(), name).to.deep.equal([...crons].sort());
    }
  });

  it('every schedule: known job names only, at least one, no duplicates; its check names a required secret', () => {
    for (const [name, env] of Object.entries(settings.env)) {
      for (const [cron, schedule] of Object.entries(env.vars.SCHEDULES)) {
        expect(schedule.jobs.length, `${name} ${cron}: jobs`).to.be.greaterThan(0);
        expect(new Set(schedule.jobs).size, `${name} ${cron}: duplicate job`).to.equal(schedule.jobs.length);
        for (const job of schedule.jobs) expect(isKnownJob(job), `${name} ${cron}: unknown job ${job}`).to.equal(true);
        expect(env.secrets.required, `${name} ${cron}: check`).to.include(schedule.check);
        expect(schedule.check).to.match(/^[A-Z][A-Z0-9_]*$/);
      }
    }
  });

  it('every cron has five fields and its weekdays are names, not numbers', () => {
    const names = new Set([...WEEKDAYS, '*']);
    for (const [name, env] of Object.entries(settings.env)) {
      for (const cron of env.triggers.crons) {
        const fields = cron.trim().split(/\s+/);
        expect(fields.length, `${name} ${cron}`).to.equal(5);
        const weekday = fields[4] ?? '';
        for (const token of weekday.split(',').flatMap((part) => part.split('-'))) {
          expect(names.has(token.toLowerCase()), `${name} ${cron}: weekday "${token}"`).to.equal(true);
        }
      }
    }
  });

  it('global_fetch_strictly_public is on; workers_dev and preview_urls are off', () => {
    expect(settings.compatibility_flags).to.include('global_fetch_strictly_public');
    expect(settings.workers_dev).to.equal(false);
    expect(settings.preview_urls).to.equal(false);
  });

  it('worker.ts exports only scheduled, no fetch handler', () => {
    expect(Object.keys(workerModule)).to.deep.equal(['default']);
    expect(Object.keys(workerModule.default)).to.deep.equal(['scheduled']);
    expect(typeof workerModule.default.scheduled).to.equal('function');
  });

  it('scheduled() refuses an unknown cron and a missing check secret before any request is made', () => {
    cy.then(async () => {
      const env: Parameters<typeof workerModule.default.scheduled>[1] = {
        API_ORIGIN: API,
        OPS_KEY,
        SCHEDULES: { '0 5 * * mon': { jobs: ['billing'], check: 'HEALTHCHECK_WEEKLY' } },
      };
      const unknownCron = await rejectionOf(workerModule.default.scheduled({ cron: '0 6 * * mon' }, env));
      expect(unknownCron).to.include('No jobs are set for the schedule "0 6 * * mon"');
      const missingSecret = await rejectionOf(workerModule.default.scheduled({ cron: '0 5 * * mon' }, env));
      expect(missingSecret).to.equal('The secret HEALTHCHECK_WEEKLY is missing.');
    });
  });
});
