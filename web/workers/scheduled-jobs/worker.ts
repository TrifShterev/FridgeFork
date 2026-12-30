import { runScheduledJobs, type JobName, type JobsConfig } from './jobs.ts';

interface Schedule {
  jobs: JobName[];
  /** The name of the secret with this schedule's Healthchecks.io ping URL. */
  check: string;
}

/** Settings and secrets of wrangler.jsonc. */
interface Env {
  API_ORIGIN: string;
  SCHEDULES: Record<string, Schedule>;
  OPS_KEY: string;
  CF_ACCESS_CLIENT_ID?: string;
  CF_ACCESS_CLIENT_SECRET?: string;
  [secret: string]: unknown;
}

function configFor(cron: string, env: Env): JobsConfig {
  const schedule = env.SCHEDULES[cron];
  if (!schedule) throw new Error(`No jobs are set for the schedule "${cron}".`);
  const checkUrl = env[schedule.check];
  if (typeof checkUrl !== 'string' || !checkUrl.startsWith('https://')) throw new Error(`The secret ${schedule.check} is missing.`);
  return {
    apiOrigin: env.API_ORIGIN,
    opsKey: env.OPS_KEY,
    access:
      env.CF_ACCESS_CLIENT_ID && env.CF_ACCESS_CLIENT_SECRET
        ? { id: env.CF_ACCESS_CLIENT_ID, secret: env.CF_ACCESS_CLIENT_SECRET }
        : undefined,
    jobs: schedule.jobs,
    checkUrl: checkUrl.trim().replace(/\/$/, ''),
  };
}

// No `fetch` handler: nobody can start the jobs over the internet.
export default {
  async scheduled(controller: { cron: string }, env: Env): Promise<void> {
    const ok = await runScheduledJobs(configFor(controller.cron, env), {
      fetch: (url, init) => fetch(url, init),
      sleep: (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
      now: () => Date.now(),
      log: (line) => {
        console.log(line);
      },
    });
    // Marks the run as failed in Cloudflare too.
    if (!ok) throw new Error('At least one job failed.');
  },
};
