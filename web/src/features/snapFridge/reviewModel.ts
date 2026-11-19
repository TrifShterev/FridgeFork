// SnapMyFridge review state. Framework-free on purpose: no React, no DOM, no i18n, no storage. Only plain
// data and pure functions (types come from the generated contract), so the Mobile app can reuse this file.
import type { ConfirmScanItem } from '../../api/generated/model/confirmScanItem';
import type { DetectionConfidence } from '../../api/generated/model/detectionConfidence';
import type { DetectionEvidence } from '../../api/generated/model/detectionEvidence';
import type { DetectionMatchKind } from '../../api/generated/model/detectionMatchKind';
import type { FridgeScanDto } from '../../api/generated/model/fridgeScanDto';
import type { ProductDto } from '../../api/generated/model/productDto';
import type { QuantityDto } from '../../api/generated/model/quantityDto';
import { isValidExpiry } from '../../lib/dates'; // pure date maths, no DOM

/** Where a row is listed. `added` rows are products the AI missed and the user added by hand. */
export type ReviewGroup = 'ready' | 'check' | 'unmatched' | 'added';

/** The three groups the screen lists, in order. `added` rows are shown inside their own section after them. */
export const REVIEW_GROUPS: readonly ReviewGroup[] = ['ready', 'check', 'unmatched', 'added'];

/** A fridge never holds more than this (the API answers 409 `fridge-full` beyond it). */
export const MAX_CONFIRM_ITEMS = 100;

export interface ReviewRow {
  /** Stable React key: the detection id, or `added-N` for a hand-added product. */
  key: string;
  /** Null for a product the user added. */
  detectionId: string | null;
  group: ReviewGroup;
  /** The AI's generic name (plain text); '' for hand-added rows. */
  label: string;
  confidence: DetectionConfidence | null;
  /** What the AI saw ('partly hidden', 'packaging only'...); null for hand-added rows. Shown as text so the user knows why a row needs a check. */
  evidence: DetectionEvidence | null;
  matchKind: DetectionMatchKind | null;
  /** The catalogue product the server proposed; null when none. */
  proposed: ProductDto | null;
  alternatives: readonly ProductDto[];
  /** The product that will be saved. Starts as `proposed`; the user may switch to an alternative or search. */
  chosen: ProductDto | null;
  ticked: boolean;
  /** Unmatched row the user dismissed. */
  skipped: boolean;
  /** The server flagged the proposed product as already in the fridge. */
  alreadyInFridgeProposed: boolean;
  currentQuantity: QuantityDto | null;
  /** The AI's count suggestion. Never applied automatically. */
  visibleCount: number | null;
  /** What the user typed in the amount field ('' = none). */
  quantityText: string;
  /** `yyyy-MM-dd` chosen by the user ('' = none). */
  expiresOn: string;
}

export interface ReviewState {
  scanId: string;
  rows: readonly ReviewRow[];
  /** Counter for `added-N` keys. */
  nextAdded: number;
}

/** Why a ticked row cannot be saved yet. */
export type RowIssue = 'noProduct' | 'duplicate' | 'quantity' | 'expiry';

/** Parses the amount text: `undefined` = empty, `null` = not understood. Injected so this file stays dependency-free. */
export type QuantityParser = (text: string) => QuantityDto | undefined | null;

function groupOf(review: FridgeScanDto['detections'][number]['review']): ReviewGroup {
  if (review === 'ready') return 'ready';
  if (review === 'needsReview') return 'check';
  return 'unmatched';
}

/** Builds the starting state: Ready rows are ticked unless already in the fridge; everything else is unticked. */
export function initialReview(scan: FridgeScanDto): ReviewState {
  const rows = scan.detections.map<ReviewRow>((d) => {
    const group = groupOf(d.review);
    const proposed = d.match?.product ?? null;
    return {
      key: d.id,
      detectionId: d.id,
      group,
      label: d.label,
      confidence: d.confidence,
      evidence: d.evidence,
      matchKind: d.match?.kind ?? null,
      proposed,
      alternatives: d.alternatives,
      chosen: proposed,
      ticked: group === 'ready' && proposed !== null && !d.alreadyInFridge,
      skipped: false,
      alreadyInFridgeProposed: d.alreadyInFridge,
      currentQuantity: d.currentQuantity,
      visibleCount: d.visibleCount,
      quantityText: '',
      expiresOn: '',
    };
  });
  return { scanId: scan.id, rows, nextAdded: 1 };
}

function update(state: ReviewState, key: string, change: (row: ReviewRow) => ReviewRow): ReviewState {
  return { ...state, rows: state.rows.map((row) => (row.key === key ? change(row) : row)) };
}

/** True when the row's chosen product is the one the server flagged as already in the fridge. */
export function isAlreadyInFridge(row: ReviewRow): boolean {
  return row.alreadyInFridgeProposed && row.chosen !== null && row.chosen.id === row.proposed?.id;
}

/** A row can be ticked only once it has a product (an unmatched row needs one picked first) and is not skipped. */
export function canTick(row: ReviewRow): boolean {
  return row.chosen !== null && !row.skipped;
}

export function setTicked(state: ReviewState, key: string, ticked: boolean): ReviewState {
  return update(state, key, (row) => (ticked && !canTick(row) ? row : { ...row, ticked }));
}

/** The user picked another product (an alternative or a search result). Choosing is deliberate, so the row is ticked. */
export function chooseProduct(state: ReviewState, key: string, product: ProductDto): ReviewState {
  return update(state, key, (row) => ({ ...row, chosen: product, ticked: true, skipped: false }));
}

export function setQuantityText(state: ReviewState, key: string, quantityText: string): ReviewState {
  return update(state, key, (row) => ({ ...row, quantityText }));
}

export function setExpiresOn(state: ReviewState, key: string, expiresOn: string): ReviewState {
  return update(state, key, (row) => ({ ...row, expiresOn }));
}

/** Whether to offer the one-tap "3 pieces?" suggestion: only when the server sent a count and the field is still empty. */
export function countSuggestion(row: ReviewRow): number | null {
  const count = row.visibleCount;
  if (count === null || !Number.isInteger(count) || count < 1) return null;
  return row.quantityText.trim() === '' ? count : null;
}

/** The user tapped the suggestion. A bare number means pieces for the quantity parser. */
export function applyCount(state: ReviewState, key: string): ReviewState {
  return update(state, key, (row) => {
    const count = countSuggestion(row);
    return count === null ? row : { ...row, quantityText: String(count) };
  });
}

/** Dismisses (or restores) an unmatched row. A skipped row is never saved. */
export function setSkipped(state: ReviewState, key: string, skipped: boolean): ReviewState {
  return update(state, key, (row) => ({ ...row, skipped, ticked: skipped ? false : row.ticked }));
}

/** Adds a product the AI missed: ticked, no detection id. When the list already has it, that row is ticked instead. */
export function addMissedProduct(state: ReviewState, product: ProductDto): ReviewState {
  const existing = state.rows.find((row) => row.chosen?.id === product.id);
  if (existing) return existing.ticked ? state : setTicked(state, existing.key, true);
  if (state.rows.length >= MAX_CONFIRM_ITEMS) return state;
  const row: ReviewRow = {
    key: `added-${String(state.nextAdded)}`,
    detectionId: null,
    group: 'added',
    label: '',
    confidence: null,
    evidence: null,
    matchKind: null,
    proposed: null,
    alternatives: [],
    chosen: product,
    ticked: true,
    skipped: false,
    alreadyInFridgeProposed: false,
    currentQuantity: null,
    visibleCount: null,
    quantityText: '',
    expiresOn: '',
  };
  return { ...state, rows: [...state.rows, row], nextAdded: state.nextAdded + 1 };
}

export function removeAddedRow(state: ReviewState, key: string): ReviewState {
  return { ...state, rows: state.rows.filter((row) => !(row.key === key && row.group === 'added')) };
}

export function rowsInGroup(state: ReviewState, group: ReviewGroup): readonly ReviewRow[] {
  return state.rows.filter((row) => row.group === group);
}

/** Rows that will be sent: ticked and with a product. */
export function tickedRows(state: ReviewState): readonly ReviewRow[] {
  return state.rows.filter((row) => row.ticked && row.chosen !== null);
}

/** Problems that block Confirm, per row key. The API accepts no product twice, so duplicates must be resolved first. */
export function rowIssues(state: ReviewState, parse: QuantityParser): ReadonlyMap<string, RowIssue> {
  const issues = new Map<string, RowIssue>();
  const seen = new Set<string>();
  for (const row of state.rows) {
    if (!row.ticked) continue;
    if (row.chosen === null) {
      issues.set(row.key, 'noProduct');
      continue;
    }
    if (seen.has(row.chosen.id)) issues.set(row.key, 'duplicate');
    else if (parse(row.quantityText) === null) issues.set(row.key, 'quantity');
    else if (row.expiresOn !== '' && !isValidExpiry(row.expiresOn)) issues.set(row.key, 'expiry');
    seen.add(row.chosen.id);
  }
  return issues;
}

/** The confirm body: only ticked rows, with a quantity or expiry only where the user typed one. */
export function buildConfirmItems(state: ReviewState, parse: QuantityParser): ConfirmScanItem[] {
  const items: ConfirmScanItem[] = [];
  for (const row of tickedRows(state)) {
    if (row.chosen === null) continue;
    const quantity = parse(row.quantityText);
    items.push({
      detectionId: row.detectionId,
      productId: row.chosen.id,
      ...(quantity ? { quantity } : {}),
      ...(row.expiresOn === '' ? {} : { expiresOn: row.expiresOn }),
    });
  }
  return items;
}

/** True when Confirm may be pressed: at least one ticked row, and none of them has an issue. */
export function canConfirm(state: ReviewState, parse: QuantityParser): boolean {
  return tickedRows(state).length > 0 && rowIssues(state, parse).size === 0;
}
