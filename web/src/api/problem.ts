/** One compatibility finding on an ai-model-incompatible problem. */
export interface ProblemIssue {
  code: string;
  severity: string;
  message: string;
  role: string | null;
  slug: string | null;
}

/** RFC 7807 Problem Details as returned by the FridgeFork API. */
export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  traceId?: string;
  /** Validation errors: field name → messages. */
  errors?: Record<string, string[]>;
  /** Machine-readable sub-code on some 409s, e.g. "batch-already-undone". */
  code?: string;
  /** ai-model-incompatible: every compatibility finding of the proposed route. */
  issues?: ProblemIssue[];
  /** count-mismatch: the count the admin confirmed. */
  expectedCount?: number;
  /** count-mismatch: the count the server found. */
  actualCount?: number;
  /** unsupported-language: the language the AI detected (ISO 639-1; "xx" when unknown). */
  detectedLanguage?: string;
  /** user-recipe-limit: the submissions allowed in any 24 hours. */
  limit?: number;
  /** comment-limit: the length of the posting window, in minutes. */
  windowMinutes?: number;
  /** comment-limit: seconds until the next comment is allowed. */
  retryAfterSeconds?: number;
  /** scan-quota-exceeded: scans already used in the current UTC day. */
  used?: number;
  /** scan-quota-exceeded: when the daily count starts again (UTC ISO timestamp). */
  resetsAt?: string;
  /** business-subscription-ending: when the cancelled Business subscription stops running (UTC ISO timestamp), or null. */
  endsAt?: string | null;
  /** spin-quota-exceeded: which section ran out. */
  section?: 'recipe' | 'menu';
  /** saved-limit-reached: what the cap counts. */
  kind?: 'recipe' | 'menu' | 'customMenu' | 'cookbook' | 'fridge';
  /** refund-exceeds-remaining: the amount still refundable on the payment. */
  remaining?: number;
  /** planner-horizon-exceeded: how many days ahead the plan allows. */
  plannerDaysAhead?: number;
  /** planner-horizon-exceeded: the last date (yyyy-MM-dd) the plan allows. */
  lastPlannableDate?: string;
}

/**
 * The 409 Problem Details `code` values of the organization (Business) billing endpoints. Branch on these; the screens
 * translate them in `describeBillingError`.
 */
export const BUSINESS_PROBLEM_CODES = [
  'organization-subscription',
  'no-company-admin',
  'business-subscription-exists',
  'business-subscription-ending',
  'no-business-subscription',
  'organization-inactive',
] as const;
export type BusinessProblemCode = (typeof BUSINESS_PROBLEM_CODES)[number];

/** Stable `type` URI suffixes the API uses (see docs/implementation-plan.md). Branch on these, never on `title`. */
export type ProblemKind =
  | 'validation'
  | 'not-found'
  | 'monthly-cap'
  | 'prelaunch'
  | 'catalogue-not-ready'
  | 'invalid-credentials'
  | 'invalid-code'
  | 'invalid-challenge'
  | 'session-expired'
  | 'turnstile-failed'
  | 'locked-out'
  | 'too-many-requests'
  | 'invalid-origin'
  | 'invalid-token'
  | 'wrong-password'
  | 'wrong-code'
  | 'count-mismatch'
  | 'precondition-failed'
  | 'precondition-required'
  | 'conflict'
  | 'forbidden'
  | 'unsupported-language'
  | 'user-recipe-limit'
  | 'comment-limit'
  | 'translation-failed'
  | 'email-unavailable'
  | 'scan-quota-exceeded'
  | 'spin-quota-exceeded'
  | 'scan-unavailable'
  | 'network'
  | 'unknown';

const KNOWN_KINDS: ReadonlySet<string> = new Set<ProblemKind>([
  'validation',
  'not-found',
  'monthly-cap',
  'prelaunch',
  'catalogue-not-ready',
  'invalid-credentials',
  'invalid-code',
  'invalid-challenge',
  'session-expired',
  'turnstile-failed',
  'locked-out',
  'too-many-requests',
  'invalid-origin',
  'invalid-token',
  'wrong-password',
  'wrong-code',
  'count-mismatch',
  'precondition-failed',
  'precondition-required',
  'conflict',
  'forbidden',
  'unsupported-language',
  'user-recipe-limit',
  'comment-limit',
  'translation-failed',
  'email-unavailable',
  'scan-quota-exceeded',
  'spin-quota-exceeded',
  'scan-unavailable',
]);

/** Error thrown by the API client for every non-2xx response and for network failures. */
export class ApiError<TProblem = ProblemDetails> extends Error {
  readonly status: number;
  readonly problem: TProblem;
  /** Seconds from the Retry-After header (429/503), when present. */
  readonly retryAfterSeconds: number | null;

  constructor(status: number, problem: TProblem, message: string, retryAfterSeconds: number | null = null) {
    super(message);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
    this.retryAfterSeconds = retryAfterSeconds;
  }

  /** Last path segment of the problem `type` URI, or 'network' for status 0. */
  get kind(): ProblemKind {
    if (this.status === 0) return 'network';
    const type = (this.problem as ProblemDetails | undefined)?.type ?? '';
    const last = type.split('/').pop() ?? '';
    return KNOWN_KINDS.has(last) ? (last as ProblemKind) : 'unknown';
  }
}

export function isApiError(error: unknown): error is ApiError {
  return error instanceof ApiError;
}

export function isUnauthorized(error: unknown): boolean {
  return isApiError(error) && error.status === 401;
}

export function isRateLimited(error: unknown): boolean {
  return isApiError(error) && error.status === 429;
}

/** 403 `legal-acceptance-required`: the account has legal documents to accept before it may change anything. */
export function isLegalAcceptanceRequired(error: unknown): boolean {
  return isApiError(error) && error.status === 403 && error.problem.code === 'legal-acceptance-required';
}

function asString(value: unknown): string | undefined {
  return typeof value === 'string' ? value : undefined;
}

function asIssues(value: unknown): ProblemIssue[] | undefined {
  if (!Array.isArray(value)) return undefined;
  const out: ProblemIssue[] = [];
  for (const item of value) {
    if (typeof item !== 'object' || item === null) continue;
    const r = item as Record<string, unknown>;
    if (typeof r.code !== 'string') continue;
    out.push({
      code: r.code,
      severity: typeof r.severity === 'string' ? r.severity : 'error',
      message: typeof r.message === 'string' ? r.message : '',
      role: typeof r.role === 'string' ? r.role : null,
      slug: typeof r.slug === 'string' ? r.slug : null,
    });
  }
  return out;
}

function asErrors(value: unknown): Record<string, string[]> | undefined {
  if (typeof value !== 'object' || value === null) return undefined;
  const out: Record<string, string[]> = {};
  for (const [field, messages] of Object.entries(value)) {
    if (Array.isArray(messages)) out[field] = messages.filter((m): m is string => typeof m === 'string');
  }
  return out;
}

/** Narrows an unknown JSON body to ProblemDetails, keeping only well-typed fields. */
export function toProblemDetails(body: unknown, status: number): ProblemDetails {
  if (typeof body !== 'object' || body === null) return { status };
  const record = body as Record<string, unknown>;
  const problem: ProblemDetails = { status: typeof record.status === 'number' ? record.status : status };
  const type = asString(record.type);
  const title = asString(record.title);
  const detail = asString(record.detail);
  const instance = asString(record.instance);
  const traceId = asString(record.traceId);
  const errors = asErrors(record.errors);
  if (type !== undefined) problem.type = type;
  if (title !== undefined) problem.title = title;
  if (detail !== undefined) problem.detail = detail;
  if (instance !== undefined) problem.instance = instance;
  if (traceId !== undefined) problem.traceId = traceId;
  if (errors !== undefined) problem.errors = errors;
  const issues = asIssues(record.issues);
  if (issues !== undefined) problem.issues = issues;
  const code = asString(record.code);
  if (code !== undefined) problem.code = code;
  if (typeof record.expectedCount === 'number') problem.expectedCount = record.expectedCount;
  if (typeof record.actualCount === 'number') problem.actualCount = record.actualCount;
  const detectedLanguage = asString(record.detectedLanguage);
  if (detectedLanguage !== undefined) problem.detectedLanguage = detectedLanguage;
  if (typeof record.limit === 'number') problem.limit = record.limit;
  if (typeof record.windowMinutes === 'number') problem.windowMinutes = record.windowMinutes;
  if (typeof record.retryAfterSeconds === 'number') problem.retryAfterSeconds = record.retryAfterSeconds;
  if (typeof record.used === 'number') problem.used = record.used;
  const resetsAt = asString(record.resetsAt);
  if (resetsAt !== undefined) problem.resetsAt = resetsAt;
  const endsAt = asString(record.endsAt);
  if (endsAt !== undefined) problem.endsAt = endsAt;
  if (record.section === 'recipe' || record.section === 'menu') problem.section = record.section;
  if (record.kind === 'recipe' || record.kind === 'menu' || record.kind === 'customMenu' || record.kind === 'cookbook' || record.kind === 'fridge') {
    problem.kind = record.kind;
  }
  if (typeof record.remaining === 'number' && Number.isFinite(record.remaining)) problem.remaining = record.remaining;
  if (typeof record.plannerDaysAhead === 'number') problem.plannerDaysAhead = record.plannerDaysAhead;
  const lastPlannableDate = asString(record.lastPlannableDate);
  if (lastPlannableDate !== undefined) problem.lastPlannableDate = lastPlannableDate;
  return problem;
}
