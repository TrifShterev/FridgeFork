import { useSyncExternalStore } from 'react';

/** The product that was just added to the fridge: the panel highlights its row for a moment. `seq` restarts the highlight. */
export interface AddedSignal {
  productId: string | null;
  seq: number;
}

const FLASH_MS = 1800;
let current: AddedSignal = { productId: null, seq: 0 };
let timer: ReturnType<typeof setTimeout> | undefined;
const listeners = new Set<() => void>();

function emit(next: AddedSignal) {
  current = next;
  for (const listener of listeners) listener();
}

/** Marks a product as just added (also when it was added twice in a row); the mark clears itself. */
export function markAdded(productId: string): void {
  if (timer !== undefined) clearTimeout(timer);
  emit({ productId, seq: current.seq + 1 });
  timer = setTimeout(() => {
    emit({ productId: null, seq: current.seq });
  }, FLASH_MS);
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export function useAddedSignal(): AddedSignal {
  return useSyncExternalStore(subscribe, () => current);
}
