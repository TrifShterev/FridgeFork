import { useCallback, useEffect, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { trackSpinSkipped, trackSpinStarted } from '../../analytics/events';
import { useReducedMotion } from '../../ui/useReducedMotion';

/**
 * idle: nothing going on. ringing: the bell has just been rung. spinning: the fork turns while the answer is awaited.
 * printing: the answer is in and the printer is filling the order. done: tickets are on the rail.
 */
export type SpinPhase = 'idle' | 'ringing' | 'spinning' | 'printing' | 'done';
export type SpinKind = 'recipes' | 'menus';

/** The show never ends before this, so a fast answer still gets its moment. */
export const SPIN_MIN_MS = 2500;
const RING_MS = 400;
const TICK_MS = 100;
/** The printer starts filling the paper once this share of the minimum time has passed (and the answer is in). */
const PRINT_FROM = 0.6;
const SKIP_KEYS: readonly string[] = ['Escape', 'Enter', ' '];

export interface SpinShowOptions {
  kind?: SpinKind;
  minMs?: number;
  /** Extra hook, called with the analytics event (spin_started is always reported by the hook itself). */
  onSpinStarted?: (kind: SpinKind) => void;
  /** Extra hook, called with the analytics event (spin_skipped is always reported by the hook itself). */
  onSpinSkipped?: (kind: SpinKind) => void;
}

export interface SpinShowSkipProps {
  onClick: () => void;
  onKeyDown: (event: KeyboardEvent) => void;
}

export interface SpinShow {
  phase: SpinPhase;
  /** 0 to 1, rises over the show and is 1 once it is done. */
  progress: number;
  /** A show is on (ringing, spinning or printing). */
  active: boolean;
  reducedMotion: boolean;
  /**
   * Starts the show around a request. The result resolves as soon as the answer arrives; `phase` becomes `done` when the
   * show is over (at least `minMs` after the start, or when the answer arrives if that is later). A rejection ends the
   * show at `idle` and is passed on, so the caller can show its usual error.
   */
  run: <T>(request: Promise<T>) => Promise<T>;
  /** Jumps to the end: the tickets appear as soon as the answer is in. Does nothing when no show is on. */
  skip: () => void;
  /** Back to `idle` (e.g. when the fridge or the filters change). */
  reset: () => void;
  /** Spread on the hero or rail: a click, or Escape, Enter or Space inside it, skips the show. */
  skipProps: SpinShowSkipProps;
}

interface Session {
  id: number;
  startedAt: number;
  responded: boolean;
  skipped: boolean;
}

/** Choreography of the spin show: bell, fork loader, printer, then the tickets drop. Reduced motion skips it all. */
export function useSpinShow(options: SpinShowOptions = {}): SpinShow {
  const reducedMotion = useReducedMotion();
  const [phase, setPhase] = useState<SpinPhase>('idle');
  const [progress, setProgress] = useState(0);

  // Latest options and motion preference, read from event handlers and timers (written in an effect).
  const latest = useRef({ options, reducedMotion });
  useEffect(() => {
    latest.current = { options, reducedMotion };
  });

  const session = useRef<Session | null>(null);
  const counter = useRef(0);
  const timers = useRef<{ tick: number | null; min: number | null }>({ tick: null, min: null });

  const clearTimers = useCallback(() => {
    if (timers.current.tick !== null) window.clearInterval(timers.current.tick);
    if (timers.current.min !== null) window.clearTimeout(timers.current.min);
    timers.current = { tick: null, min: null };
  }, []);

  // Where the show is now, given what has happened so far.
  const evaluate = useCallback(() => {
    const current = session.current;
    if (current === null) return;
    const minMs = latest.current.options.minMs ?? SPIN_MIN_MS;
    const elapsed = Date.now() - current.startedAt;
    const finished = current.responded && (current.skipped || elapsed >= minMs);
    if (finished) {
      clearTimers();
      session.current = null;
      setProgress(1);
      setPhase('done');
      return;
    }
    const share = current.skipped ? 0.9 : Math.min(0.95, elapsed / minMs);
    setProgress(Math.round(share * 100) / 100);
    if (current.responded && elapsed >= minMs * PRINT_FROM) setPhase('printing');
    else setPhase(elapsed < RING_MS ? 'ringing' : 'spinning');
  }, [clearTimers]);

  const run = useCallback(
    <T,>(request: Promise<T>): Promise<T> => {
      clearTimers();
      counter.current += 1;
      const id = counter.current;
      const { options: opts, reducedMotion: reduced } = latest.current;
      opts.onSpinStarted?.(opts.kind ?? 'recipes');
      trackSpinStarted(opts.kind ?? 'recipes');

      if (reduced) {
        // No show at all: results appear as soon as they arrive. Counts as a skipped show.
        trackSpinSkipped(opts.kind ?? 'recipes', 'reduced_motion');
        session.current = null;
        setProgress(0);
        setPhase('spinning');
        return request.then(
          (value) => {
            if (counter.current === id) {
              setProgress(1);
              setPhase('done');
            }
            return value;
          },
          (error: unknown) => {
            if (counter.current === id) setPhase('idle');
            throw error;
          },
        );
      }

      session.current = { id, startedAt: Date.now(), responded: false, skipped: false };
      setProgress(0);
      setPhase('ringing');
      timers.current.tick = window.setInterval(evaluate, TICK_MS);
      timers.current.min = window.setTimeout(evaluate, opts.minMs ?? SPIN_MIN_MS);
      return request.then(
        (value) => {
          if (session.current?.id === id) {
            session.current.responded = true;
            evaluate();
          }
          return value;
        },
        (error: unknown) => {
          if (session.current?.id === id) {
            clearTimers();
            session.current = null;
            setProgress(0);
            setPhase('idle');
          }
          throw error;
        },
      );
    },
    [clearTimers, evaluate],
  );

  const skip = useCallback(() => {
    const current = session.current;
    if (current === null || current.skipped) return;
    current.skipped = true;
    const { options: opts } = latest.current;
    opts.onSpinSkipped?.(opts.kind ?? 'recipes');
    trackSpinSkipped(opts.kind ?? 'recipes', 'user');
    evaluate();
  }, [evaluate]);

  const reset = useCallback(() => {
    clearTimers();
    counter.current += 1;
    session.current = null;
    setProgress(0);
    setPhase('idle');
  }, [clearTimers]);

  // Nothing may keep running after the page is left.
  useEffect(() => clearTimers, [clearTimers]);

  const skipProps = useMemo<SpinShowSkipProps>(
    () => ({
      onClick: skip,
      onKeyDown: (event) => {
        if (session.current !== null && SKIP_KEYS.includes(event.key)) skip();
      },
    }),
    [skip],
  );

  const active = phase === 'ringing' || phase === 'spinning' || phase === 'printing';
  return { phase, progress, active, reducedMotion, run, skip, reset, skipProps };
}
