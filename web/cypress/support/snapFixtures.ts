/// <reference types="cypress" />
// Fixtures and stubs for the SnapMyFridge component specs: catalogue products, scan detections and scans, the daily
// quota, history pages, the admin statistics, and the cy.intercept helpers that answer them. Every call is stubbed, so
// no API runs and nothing reaches an AI provider. Owner: qa-test.
import type { CurrentUserDto } from '../../src/api/generated/model/currentUserDto';
import type { DetectionCategory } from '../../src/api/generated/model/detectionCategory';
import type { DetectionMatchKind } from '../../src/api/generated/model/detectionMatchKind';
import type { DetectionReview } from '../../src/api/generated/model/detectionReview';
import type { FridgeScanDayStatsDto } from '../../src/api/generated/model/fridgeScanDayStatsDto';
import type { FridgeScanDto } from '../../src/api/generated/model/fridgeScanDto';
import type { FridgeScanListResponse } from '../../src/api/generated/model/fridgeScanListResponse';
import type { FridgeScanStatsResponse } from '../../src/api/generated/model/fridgeScanStatsResponse';
import type { FridgeScanSummaryDto } from '../../src/api/generated/model/fridgeScanSummaryDto';
import type { ProductDto } from '../../src/api/generated/model/productDto';
import type { QuantityDto } from '../../src/api/generated/model/quantityDto';
import type { ScanDetectionDto } from '../../src/api/generated/model/scanDetectionDto';
import type { ScanQuotaDto } from '../../src/api/generated/model/scanQuotaDto';
import { problemResponse } from './accountFixtures';
import { USER } from './mountConnected';

// ---------------------------------------------------------------- users

/** Signed in, Pro: SnapMyFridge with 3 photos a day. */
export const SNAP_USER: CurrentUserDto = {
  ...USER,
  id: 'u-snap',
  roles: ['User', 'Pro'],
  roleLevel: 'pro',
  capabilities: { ...USER.capabilities, canSnapFridge: true, snapFridgeDailyLimit: 3 },
};

/** Signed in, Premium: no daily limit. */
export const PREMIUM_SNAP_USER: CurrentUserDto = {
  ...SNAP_USER,
  id: 'u-premium',
  roles: ['User', 'Pro', 'Premium'],
  roleLevel: 'premium',
  capabilities: { ...SNAP_USER.capabilities, snapFridgeDailyLimit: null },
};

/** Signed in, Pro, during the closed beta (`SnapFridge:MinLevel` = Admin): no scan, no limit, the beta note instead of an upsell. */
export const BETA_USER: CurrentUserDto = {
  ...USER,
  id: 'u-beta',
  roles: ['User', 'Pro'],
  roleLevel: 'pro',
  capabilities: { ...USER.capabilities, canSnapFridge: false, snapFridgeDailyLimit: 0, snapFridgeInBeta: true },
};

/** Signed in, Premium, during the closed beta: the same as a Pro in the beta (the beta holds Premium back too). */
export const PREMIUM_BETA_USER: CurrentUserDto = {
  ...BETA_USER,
  id: 'u-premium-beta',
  roles: ['User', 'Pro', 'Premium'],
  roleLevel: 'premium',
  proExpiresAt: '2027-11-06T09:00:00Z',
};

/** Signed in, Admin (the stats page). */
export const ADMIN_SNAP_USER: CurrentUserDto = {
  ...SNAP_USER,
  id: 'u-admin-snap',
  roles: ['User', 'Pro', 'Premium', 'Admin'],
  roleLevel: 'admin',
  twoFactorEnabled: true,
  capabilities: { ...SNAP_USER.capabilities, canSnapFridge: true, snapFridgeDailyLimit: null },
};

// ---------------------------------------------------------------- products

function product(id: string, name: string, category: ProductDto['category']): ProductDto {
  return { id, name, category, isPantryStaple: false, matchedSynonym: null };
}

/** Catalogue products, named in English (the response language of these specs). */
export const PRODUCTS = {
  milk: product('prod-milk', 'Milk', 'dairyAndEggs'),
  egg: product('prod-egg', 'Eggs', 'dairyAndEggs'),
  cheddar: product('prod-cheddar', 'Cheddar', 'dairyAndEggs'),
  gouda: product('prod-gouda', 'Gouda', 'dairyAndEggs'),
  tomato: product('prod-tomato', 'Tomato', 'vegetables'),
  basil: product('prod-basil', 'Basil', 'vegetables'),
  flour: product('prod-flour', 'Flour', 'pantry'),
  salt: product('prod-salt', 'Salt', 'pantry'),
} as const satisfies Record<string, ProductDto>;

/** Every catalogue product the picker can find. */
export const ALL_PRODUCTS: ProductDto[] = Object.values(PRODUCTS);

// ---------------------------------------------------------------- detections and scans

export interface DetectionInput {
  id: string;
  label: string;
  category?: DetectionCategory;
  /** The proposed product; null for an unmatched label. */
  product?: ProductDto | null;
  /** Defaults: ready for a proposal, unmatched when there is none. */
  review?: DetectionReview;
  kind?: DetectionMatchKind;
  alternatives?: ProductDto[];
  alreadyInFridge?: boolean;
  currentQuantity?: QuantityDto | null;
  visibleCount?: number | null;
}

/** One AI proposal as the scan response carries it. */
export function detection(input: DetectionInput): ScanDetectionDto {
  const proposed = input.product ?? null;
  return {
    id: input.id,
    label: input.label,
    category: input.category ?? 'dairyAndEggs',
    confidence: 'high',
    evidence: 'itemVisible',
    review: input.review ?? (proposed ? 'ready' : 'unmatched'),
    match: proposed ? { product: proposed, kind: input.kind ?? 'exact' } : null,
    alternatives: input.alternatives ?? [],
    visibleCount: input.visibleCount ?? null,
    alreadyInFridge: input.alreadyInFridge ?? false,
    currentQuantity: input.currentQuantity ?? null,
    outcome: null,
    finalProduct: null,
  };
}

export const QUOTA_LEFT: ScanQuotaDto = { dailyLimit: 3, usedToday: 1, remaining: 2, resetsAt: '2026-11-13T00:00:00Z' };
export const QUOTA_USED: ScanQuotaDto = { dailyLimit: 3, usedToday: 3, remaining: 0, resetsAt: '2026-11-13T00:00:00Z' };
export const QUOTA_UNLIMITED: ScanQuotaDto = { dailyLimit: null, usedToday: 7, remaining: null, resetsAt: '2026-11-13T00:00:00Z' };

/** A completed scan (ready for review) with the given proposals. */
export function scan(id: string, detections: ScanDetectionDto[], patch: Partial<FridgeScanDto> = {}): FridgeScanDto {
  return {
    id,
    status: 'completed',
    createdAt: '2026-11-12T10:00:00Z',
    imageQuality: 'none',
    detections,
    quota: QUOTA_LEFT,
    confirmedAt: null,
    repeated: false,
    ...patch,
  };
}

/**
 * The review fixture: two Ready items (Milk, Eggs), one already in the fridge (Salt), one "Check this" with
 * alternatives (a cherry tomato that may be a tomato, basil or flour) and one unmatched label (dragon fruit).
 */
export const REVIEW_DETECTIONS = {
  milk: 'det-milk',
  egg: 'det-egg',
  salt: 'det-salt',
  tomato: 'det-tomato',
  dragonFruit: 'det-dragon',
} as const;

export function reviewScan(): FridgeScanDto {
  return scan('scan-review', [
    detection({ id: REVIEW_DETECTIONS.milk, label: 'milk', product: PRODUCTS.milk }),
    detection({ id: REVIEW_DETECTIONS.egg, label: 'eggs', product: PRODUCTS.egg, visibleCount: 6 }),
    detection({
      id: REVIEW_DETECTIONS.salt,
      label: 'salt',
      product: PRODUCTS.salt,
      alreadyInFridge: true,
      currentQuantity: { unit: 'gram', amount: 500 },
    }),
    detection({
      id: REVIEW_DETECTIONS.tomato,
      label: 'cherry tomato',
      product: PRODUCTS.tomato,
      kind: 'generalised',
      review: 'needsReview',
      alternatives: [PRODUCTS.basil, PRODUCTS.flour],
    }),
    detection({ id: REVIEW_DETECTIONS.dragonFruit, label: 'dragon fruit', product: null }),
  ]);
}

// ---------------------------------------------------------------- history and statistics

export function summary(id: string, patch: Partial<FridgeScanSummaryDto> = {}): FridgeScanSummaryDto {
  return {
    id,
    createdAt: '2026-11-12T10:00:00Z',
    status: 'confirmed',
    imageQuality: 'none',
    detectionCount: 3,
    addedCount: 2,
    confirmedAt: '2026-11-12T10:02:00Z',
    ...patch,
  };
}

export function listPage(items: FridgeScanSummaryDto[], total: number, page = 1, pageSize = 20): FridgeScanListResponse {
  return { items, total, page, pageSize };
}

export const HISTORY_ITEMS: FridgeScanSummaryDto[] = [
  summary('scan-1', { status: 'confirmed', detectionCount: 3, addedCount: 2 }),
  summary('scan-2', { status: 'completed', confirmedAt: null, detectionCount: 1, addedCount: 0, createdAt: '2026-11-11T18:30:00Z' }),
  summary('scan-3', { status: 'discarded', confirmedAt: null, imageQuality: 'tooDark', detectionCount: 0, addedCount: 0, createdAt: '2026-11-10T08:15:00Z' }),
];

/** The expanded history row: the proposals and what the user did with each. */
export function historyDetail(id: string): FridgeScanDto {
  return scan(id, [
    { ...detection({ id: 'h-milk', label: 'milk', product: PRODUCTS.milk }), outcome: 'accepted', finalProduct: PRODUCTS.milk },
    { ...detection({ id: 'h-tomato', label: 'cherry tomato', product: PRODUCTS.tomato, kind: 'generalised', review: 'needsReview' }), outcome: 'edited', finalProduct: PRODUCTS.basil },
    { ...detection({ id: 'h-dragon', label: 'dragon fruit', product: null }), outcome: 'rejected', finalProduct: null },
  ], { status: 'confirmed', confirmedAt: '2026-11-12T10:02:00Z' });
}

const DAY_ONE: FridgeScanDayStatsDto = {
  day: '2026-11-11',
  scans: 40,
  failed: 4,
  fromFallback: 6,
  poorPhotos: 3,
  confirmed: 20,
  costUsd: 0.0421,
  averageLatencyMs: 1820.4,
  failureRate: 0.1,
  fallbackRate: 0.15,
  acceptanceRate: 0.82,
  editRate: 0.1,
  rejectionRate: 0.08,
  readyAcceptanceRate: 0.93,
};

const DAY_TWO: FridgeScanDayStatsDto = {
  ...DAY_ONE,
  day: '2026-11-12',
  scans: 24,
  failed: 0,
  fromFallback: 0,
  poorPhotos: 1,
  confirmed: 11,
  costUsd: 0.0187,
  averageLatencyMs: 1410,
  failureRate: 0,
  fallbackRate: 0,
  acceptanceRate: 0.7,
  readyAcceptanceRate: 0.8,
};

export const STATS: FridgeScanStatsResponse = {
  days: 30,
  monthToDate: 64,
  monthlyCap: 5000,
  daily: [DAY_ONE, DAY_TWO],
  topUnmatchedLabels: [
    { label: 'dragon fruit', count: 9 },
    { label: 'kohlrabi', count: 4 },
    { label: 'rhubarb', count: 2 },
  ],
};

// ---------------------------------------------------------------- intercepts

/** The daily quota (GET /me/fridge/scans/quota). */
export function stubQuota(quota: ScanQuotaDto = QUOTA_LEFT): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge/scans/quota' }, { body: quota }).as('quota');
}

/** The catalogue search the review picker uses (GET /products): every product, whatever the query. */
export function stubProducts(items: ProductDto[] = ALL_PRODUCTS): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/products' }, { body: { items } }).as('products');
}

/** A Problem Details answer with a stable `code` (the scan API's machine code). */
export function scanProblem(status: number, code: string, extra: Record<string, unknown> = {}) {
  const kind = status === 429 ? 'scan-quota-exceeded' : status === 409 ? 'conflict' : status === 503 ? 'scan-unavailable' : 'validation';
  return problemResponse(status, kind, { code, ...extra });
}

/** Scan history list: `pages` answers the page the client asks for (default: the first page of `items`). */
export function stubHistory(response: FridgeScanListResponse | ((page: number) => FridgeScanListResponse)): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge/scans' }, (req) => {
    const page = Number(req.query.page ?? 1);
    req.reply({ body: typeof response === 'function' ? response(page) : response });
  }).as('history');
}

/** One scan (GET /me/fridge/scans/{id}) for the expanded history row. */
export function stubScanDetail(id: string, body: FridgeScanDto): void {
  cy.intercept({ method: 'GET', pathname: `/api/v1/me/fridge/scans/${id}` }, { body }).as(`detail-${id}`);
}

/** Confirm a scan (POST /me/fridge/scans/{id}/confirm). */
export function stubConfirm(id: string, reply: { body?: unknown; statusCode?: number; headers?: Record<string, string> }): void {
  cy.intercept({ method: 'POST', pathname: `/api/v1/me/fridge/scans/${id}/confirm` }, reply).as('confirm');
}

/** The admin statistics (GET /admin/fridge-scans/stats). */
export function stubStats(body: FridgeScanStatsResponse = STATS): void {
  cy.intercept({ method: 'GET', pathname: '/api/v1/admin/fridge-scans/stats' }, { body }).as('stats');
}
