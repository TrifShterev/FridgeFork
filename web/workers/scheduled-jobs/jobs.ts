// Runs the API's scheduled jobs (`POST /api/v1/ops/jobs/<job>`) and reports to Healthchecks.io. No Cloudflare APIs in here:
// worker.ts passes in fetch and the clock, so the tests run it in a browser.
//
// Reports and logs hold job names, counts and statuses only: never an address with a key in it, a response body or a header.

export type JobName = 'billing' | 'scan-retention' | 'ai-log-retention' | 'nutrition-recalc';

export interface JobsConfig {
  /** `https://…`, without a path. */
  apiOrigin: string;
  opsKey: string;
  /** Cloudflare Access service token; only stage is behind Access. */
  access?: { id: string; secret: string };
  jobs: readonly JobName[];
  /** The ping URL of this schedule's check. */
  checkUrl: string;
}

export interface JobsRuntime {
  fetch: (url: string, init: RequestInit) => Promise<Response>;
  sleep: (ms: number) => Promise<void>;
  /** Milliseconds; only differences count. */
  now: () => number;
  log: (line: string) => void;
}

export interface JobReport {
  job: JobName;
  ok: boolean;
  /** What happened, for the alert. */
  detail: string;
}

const SECOND = 1000;
const MINUTE = 60 * SECOND;

/** Cloudflare ends a scheduled Worker after 15 minutes; the last minute is for the report. */
const RUN_LIMIT = 14 * MINUTE;
/** The API sleeps on stage: a cold start takes one to two minutes. */
const WAKE_LIMIT = 4 * MINUTE;
const WAKE_PAUSE = 10 * SECOND;
/** A job stops itself after about 3 minutes; the API's ingress ends a request after 4. */
const CALL_TIMEOUT = 230 * SECOND;
/** Calls of one job while it answers `moreRemains`; the next scheduled run does the rest. */
const MAX_ROUNDS = 3;
const RETRY_PAUSE = 15 * SECOND;
const BUSY_PAUSE = MINUTE;
const MAX_BUSY = 3;
const PING_TRIES = 3;

/** Runs the jobs in order, one at a time, and reports the result. Returns true when every job succeeded. */
export async function runScheduledJobs(config: JobsConfig, runtime: JobsRuntime): Promise<boolean> {
  const deadline = runtime.now() + RUN_LIMIT;
  // With a start signal, the check also turns red when this run is cut off before its report.
  await ping(`${config.checkUrl}/start`, '', runtime);

  const reports: JobReport[] = [];
  const awake = await wakeApi(config, runtime);
  if (awake === null) {
    for (const job of config.jobs) reports.push(await runJob(job, config, runtime, deadline));
  }

  const ok = awake === null && reports.every((report) => report.ok);
  const lines = awake === null ? reports.map((r) => `${r.ok ? 'OK' : 'FAILED'} ${r.job}: ${r.detail}`) : [`FAILED: ${awake}`];
  const text = lines.join('\n');
  runtime.log(text);
  if (!(await ping(ok ? config.checkUrl : `${config.checkUrl}/fail`, text, runtime))) {
    runtime.log('The report did not reach Healthchecks.io.');
  }
  return ok;
}

/** Waits until the API is ready. Returns null, or why it is not. */
async function wakeApi(config: JobsConfig, runtime: JobsRuntime): Promise<string | null> {
  const end = runtime.now() + WAKE_LIMIT;
  let last: string;
  do {
    const answer = await call(config, runtime, 'GET', '/health/ready', MINUTE);
    if (answer.status === 200) return null;
    const refused = refusal(answer.status);
    if (refused !== null) return `the API could not be reached, ${refused}`;
    last = answer.text;
    await runtime.sleep(WAKE_PAUSE);
  } while (runtime.now() < end);
  return `the API was not ready after ${String(WAKE_LIMIT / MINUTE)} minutes (last answer: ${last})`;
}

async function runJob(job: JobName, config: JobsConfig, runtime: JobsRuntime, deadline: number): Promise<JobReport> {
  let processed = 0;
  let rounds = 0;
  let busy = 0;
  let retried = false;
  const done = (rest: string): JobReport => ({
    job,
    ok: true,
    detail: `${String(processed)} done${retried ? ', after a retry' : ''}${rest}`,
  });
  const failed = (why: string): JobReport => ({ job, ok: false, detail: why });

  for (;;) {
    if (runtime.now() + CALL_TIMEOUT > deadline) {
      return rounds > 0 ? done(', more remains for the next run') : failed('no time left in this run');
    }

    const answer = await call(config, runtime, 'POST', `/api/v1/ops/jobs/${job}`, CALL_TIMEOUT);

    if (answer.status === 200) {
      const result = parseResult(answer.body, job);
      if (result === null) return failed('200, but not an answer of this job');
      if (!result.enabled) return { job, ok: true, detail: 'switched off in the API settings' };
      processed += result.processed;
      rounds += 1;
      if (!result.moreRemains) return done('');
      if (rounds >= MAX_ROUNDS) return done(', more remains for the next run');
      continue;
    }

    const refused = refusal(answer.status);
    if (refused !== null) return failed(refused);

    if (answer.status === 409) {
      busy += 1;
      if (busy >= MAX_BUSY) return failed('409, an earlier call of this job is still running');
      await runtime.sleep(BUSY_PAUSE);
      continue;
    }

    // 5xx, 408, 429, a time-out or no connection: a second call is safe, the jobs re-read their rows.
    if (retried) return failed(`${answer.text}, twice`);
    retried = true;
    await runtime.sleep(RETRY_PAUSE);
  }
}

/** Answers that another call would not change. A redirect is the login page of Cloudflare Access. */
function refusal(status: number): string | null {
  if (status >= 300 && status < 400) return `${String(status)}: Cloudflare Access did not accept the service token`;
  if (status === 401 || status === 403) return `${String(status)}: the ops key or the service token was refused`;
  if (status >= 400 && status < 500 && status !== 408 && status !== 409 && status !== 429) return `unexpected answer ${String(status)}`;
  return null;
}

interface Answer {
  /** 0 when there was no answer. */
  status: number;
  /** Safe to report. */
  text: string;
  body: unknown;
}

async function call(config: JobsConfig, runtime: JobsRuntime, method: string, path: string, timeout: number): Promise<Answer> {
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (method === 'POST') headers['X-Ops-Key'] = config.opsKey;
  if (config.access) {
    headers['CF-Access-Client-Id'] = config.access.id;
    headers['CF-Access-Client-Secret'] = config.access.secret;
  }
  try {
    // `manual`: the login page behind a redirect would answer 200.
    const response = await runtime.fetch(config.apiOrigin + path, { method, headers, redirect: 'manual', signal: AbortSignal.timeout(timeout) });
    const body: unknown = await response.json().catch(() => null);
    return { status: response.status, text: `answer ${String(response.status)}${failedSteps(body)}`, body };
  } catch (error) {
    const timedOut = error instanceof Error && (error.name === 'TimeoutError' || error.name === 'AbortError');
    return { status: 0, text: timedOut ? 'no answer in time' : 'no connection', body: null };
  }
}

const isRecord = (value: unknown): value is Record<string, unknown> => typeof value === 'object' && value !== null;
const count = (value: unknown): number => (typeof value === 'number' && Number.isFinite(value) ? value : 0);

function steps(body: unknown): Record<string, unknown>[] {
  return isRecord(body) && Array.isArray(body.steps) ? body.steps.filter(isRecord) : [];
}

/** ` (failed: prepaid-end)` for a `job-failed` answer: the step names come from the API's own fixed list. */
function failedSteps(body: unknown): string {
  const names = steps(body)
    .filter((step) => step.status === 'failed' || count(step.failed) > 0)
    .map((step) => (typeof step.step === 'string' && /^[a-z-]{1,40}$/.test(step.step) ? step.step : 'unknown step'));
  return names.length === 0 ? '' : ` (failed: ${names.join(', ')})`;
}

function parseResult(body: unknown, job: JobName): { enabled: boolean; moreRemains: boolean; processed: number } | null {
  if (!isRecord(body) || body.job !== job || typeof body.enabled !== 'boolean' || typeof body.moreRemains !== 'boolean') return null;
  return {
    enabled: body.enabled,
    moreRemains: body.moreRemains,
    processed: steps(body).reduce((sum, step) => sum + count(step.processed), 0),
  };
}

/** Tells Healthchecks.io. A failure never stops the jobs: the check then turns red by itself. */
async function ping(url: string, text: string, runtime: JobsRuntime): Promise<boolean> {
  for (let attempt = 1; ; attempt += 1) {
    try {
      const response = await runtime.fetch(url, { method: 'POST', body: text, signal: AbortSignal.timeout(10 * SECOND) });
      if (response.ok) return true;
    } catch {
      // Tried again below.
    }
    if (attempt >= PING_TRIES) return false;
    await runtime.sleep(5 * SECOND);
  }
}
