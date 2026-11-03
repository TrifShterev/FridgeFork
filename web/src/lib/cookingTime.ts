/**
 * The one cooking-time definition shared by the guest search (home, fridge, results) and the admin lists.
 * A bucket maps to the API's inclusive total-time bounds (`Recipe.Minutes`, the value cards show).
 */
export const COOKING_TIMES = ['any', '15', '30', '60', '120', 'over120'] as const;

export type CookingTime = (typeof COOKING_TIMES)[number];

export const DEFAULT_COOKING_TIME: CookingTime = 'any';

export interface TimeBounds {
  minMinutes?: number;
  maxMinutes?: number;
}

/** "More than 2 hours" starts one minute above the longest upper-bounded tier. */
const OVER_LONGEST_FROM = 121;

/** Bounds to send to the API: `any` sends none, the upper tiers send `maxMinutes`, `over120` sends `minMinutes`. */
export function timeBounds(time: CookingTime): TimeBounds {
  switch (time) {
    case 'any':
      return {};
    case 'over120':
      return { minMinutes: OVER_LONGEST_FROM };
    default:
      return { maxMinutes: Number(time) };
  }
}

export function parseCookingTime(value: string | null | undefined): CookingTime {
  return COOKING_TIMES.find((candidate) => candidate === value) ?? DEFAULT_COOKING_TIME;
}

/** The next longer bucket (the longest upper-bounded tier widens to `any`). Null when already unbounded. */
export function widerCookingTime(time: CookingTime): CookingTime | null {
  switch (time) {
    case 'any':
      return null;
    case '15':
      return '30';
    case '30':
      return '60';
    case '60':
      return '120';
    default:
      return 'any';
  }
}
