import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef } from 'react';
import { trackSnapConfirmed, trackSnapReviewed, trackSnapStart } from '../../analytics/events';
import {
  getGetMyFridgeQueryKey,
  getGetMyScanQuotaQueryKey,
  getListMyScansQueryKey,
  useConfirmMyScan,
  useGetMyScanQuota,
  useScanMyFridgePhoto,
} from '../../api/generated/endpoints/me/me';
import type { ConfirmScanItem } from '../../api/generated/model/confirmScanItem';
import type { ConfirmScanResponse } from '../../api/generated/model/confirmScanResponse';
import type { FridgeScanDto } from '../../api/generated/model/fridgeScanDto';
import { compressPhoto } from './imageCompress';

/** The client gives up on a scan after this long. There is no automatic retry: the user retries with the same key. */
export const SCAN_TIMEOUT_MS = 60_000;

/** Quota for the "2 of 3 left today" line. Only fetched when the user may snap. */
export function useScanQuota(enabled: boolean) {
  return useGetMyScanQuota({ query: { enabled, staleTime: 30_000 } });
}

export interface ScanUploader {
  /**
   * Compresses the photo and sends it. `key` is the Idempotency-Key of this photo: pass the same one when the user
   * retries, so the server returns the earlier result instead of analysing (and counting) the photo twice.
   */
  upload: (file: File, key: string) => Promise<FridgeScanDto>;
  isPending: boolean;
  /** Cancels a scan in flight (the user left the screen). */
  cancel: () => void;
}

/** POST /me/fridge/scans with the Idempotency-Key header and a 60 s timeout. */
export function useScanUploader(): ScanUploader {
  const queryClient = useQueryClient();
  const attempt = useRef<{ key: string; controller: AbortController | null }>({ key: '', controller: null });
  // The generated hook builds its request options once per render; getters read the current attempt when the
  // request is actually made, so every photo gets its own header and every attempt its own AbortSignal.
  const request = useMemo<RequestInit>(
    () => ({
      get headers() {
        return { 'Idempotency-Key': attempt.current.key };
      },
      get signal() {
        return attempt.current.controller?.signal;
      },
    }),
    [],
  );
  const { mutateAsync, isPending } = useScanMyFridgePhoto({ request });
  // A compressed copy is reused on retry, so the same bytes (and hash) go out again.
  const prepared = useRef<{ source: File; compressed: File } | null>(null);

  const cancel = useCallback(() => {
    attempt.current.controller?.abort();
  }, []);

  useEffect(() => cancel, [cancel]);

  const upload = useCallback(
    async (file: File, key: string): Promise<FridgeScanDto> => {
      if (prepared.current?.source !== file) {
        prepared.current = { source: file, compressed: await compressPhoto(file) };
      }
      // A retry with the same key is the same photo: count the start once per key.
      if (attempt.current.key !== key) trackSnapStart();
      const controller = new AbortController();
      attempt.current = { key, controller };
      const timer = window.setTimeout(() => {
        controller.abort();
      }, SCAN_TIMEOUT_MS);
      try {
        const scan = await mutateAsync({ data: { file: prepared.current.compressed } });
        // The scan response carries the quota after this scan: no extra request needed. A quota GET still on its way
        // would later overwrite it with the count from before the scan, so it is cancelled first.
        const quotaKey = getGetMyScanQuotaQueryKey();
        await queryClient.cancelQueries({ queryKey: quotaKey });
        queryClient.setQueryData(quotaKey, scan.quota);
        trackSnapReviewed(scan.detections.length);
        return scan;
      } catch (error) {
        // A used-up or changed quota is worth re-reading after any scan failure.
        void queryClient.invalidateQueries({ queryKey: getGetMyScanQuotaQueryKey() });
        throw error;
      } finally {
        window.clearTimeout(timer);
      }
    },
    [mutateAsync, queryClient],
  );

  return { upload, isPending, cancel };
}

export interface ScanConfirmer {
  confirm: (scanId: string, items: ConfirmScanItem[]) => Promise<ConfirmScanResponse>;
  isPending: boolean;
}

/** POST /me/fridge/scans/{id}/confirm, then refreshes the fridge (and the history). */
export function useScanConfirmer(): ScanConfirmer {
  const queryClient = useQueryClient();
  const { mutateAsync, isPending } = useConfirmMyScan();

  const confirm = useCallback(
    async (scanId: string, items: ConfirmScanItem[]): Promise<ConfirmScanResponse> => {
      try {
        const result = await mutateAsync({ id: scanId, data: { items } });
        trackSnapConfirmed(items.length);
        return result;
      } finally {
        // Success or a 409 (confirmed elsewhere, fridge full): either way the fridge may have changed.
        void queryClient.invalidateQueries({ queryKey: getGetMyFridgeQueryKey() });
        void queryClient.invalidateQueries({ queryKey: getListMyScansQueryKey() });
      }
    },
    [mutateAsync, queryClient],
  );

  return { confirm, isPending };
}
