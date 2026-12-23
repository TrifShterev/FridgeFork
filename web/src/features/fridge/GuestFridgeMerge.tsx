import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import { getGetMyFridgeQueryKey, getPreviewShoppingListMissingQueryKey, useAddMyFridgeItems } from '../../api/generated/endpoints/me/me';
import type { AddFridgeItemDto } from '../../api/generated/model/addFridgeItemDto';
import { useToast } from '../../ui/Toast/toastContext';
import { getFridge, removeProducts } from './fridgeStore';
import { hasMergeRun, isFridgeFull, registerGuestMerge } from './useFridge';

/** The API takes at most 100 products per request. */
const CHUNK = 100;
const LOCK_NAME = 'ff-guest-fridge-merge';

// One run at a time in this tab (React StrictMode runs effects twice); other tabs are held out by the Web Lock.
let running = false;

/**
 * Renders nothing. When a user becomes signed in and the browser still holds a guest fridge, uploads it once
 * with `guestMerge: true` (existing account items are left untouched), then drops the uploaded products from
 * the guest store. If the account fridge is full the guest items stay and the user is told.
 */
export function GuestFridgeMerge() {
  const { t } = useTranslation();
  const signedIn = useIsSignedIn();
  const toast = useToast();
  const queryClient = useQueryClient();
  const { mutateAsync: addItems } = useAddMyFridgeItems();

  // The effect below must run once per sign-in, not whenever a callback changes identity.
  const latest = useRef({ t, toast, queryClient, addItems });
  useEffect(() => {
    latest.current = { t, toast, queryClient, addItems };
  });

  useEffect(() => {
    if (!signedIn) {
      registerGuestMerge(null);
      return;
    }
    if (hasMergeRun()) return;

    const merge = async (): Promise<void> => {
      const { t, toast, queryClient, addItems } = latest.current;
      if (running) return;
      running = true;
      try {
        // Re-read inside the lock: another tab may have uploaded it while this one waited.
        const pending = getFridge().items;
        if (pending.length === 0) return;
        let uploaded = 0;
        try {
          for (let start = 0; start < pending.length; start += CHUNK) {
            const chunk = pending.slice(start, start + CHUNK);
            const body: AddFridgeItemDto[] = chunk.map((item) => ({
              productId: item.productId,
              ...(item.quantity ? { quantity: item.quantity } : {}),
            }));
            await addItems({ data: { items: body, guestMerge: true } });
            removeProducts(new Set(chunk.map((item) => item.productId)));
            uploaded += chunk.length;
          }
        } catch (error) {
          if (isFridgeFull(error)) {
            toast.show({ message: t('fridge.mergeFull'), tone: 'error', durationMs: 10000, 'data-cy': 'fridge-merge-full' });
          } else if (uploaded === 0) {
            // Nothing reached the account and the guest items are kept: the next sign-in tries again.
            toast.show({ message: t('fridge.mergeFailed'), tone: 'error', 'data-cy': 'fridge-merge-error' });
          }
        }
        if (uploaded > 0) {
          // Cancel first: a first GET still in flight has no data yet, so invalidating would reuse its pre-merge answer.
          for (const queryKey of [getGetMyFridgeQueryKey(), getPreviewShoppingListMissingQueryKey()]) {
            void queryClient.cancelQueries({ queryKey }).then(() => queryClient.invalidateQueries({ queryKey }));
          }
          toast.show({ message: t('fridge.merged', { count: uploaded }), tone: 'success', 'data-cy': 'fridge-merged' });
        }
      } finally {
        running = false;
      }
    };

    // Registered synchronously so a replayed save (same commit as the sign-in) can wait for it.
    registerGuestMerge(
      'locks' in navigator
        ? navigator.locks.request(LOCK_NAME, { ifAvailable: true }, async (lock) => {
            if (lock) await merge();
          })
        : merge(),
    );
  }, [signedIn]);

  return null;
}
