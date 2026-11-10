/** File types the avatar endpoint accepts (it re-checks the file signature on the server). */
export const IMAGE_ACCEPT = 'image/jpeg,image/png,image/webp';
const ACCEPTED_TYPES: readonly string[] = IMAGE_ACCEPT.split(',');
/** 5 MB, the same limit as the server. */
export const IMAGE_MAX_BYTES = 5 * 1024 * 1024;

export type ImagePickerError = 'type' | 'size';

/** Returns why a file is not acceptable, or null when it is fine. */
export function validateImageFile(file: File, maxBytes: number = IMAGE_MAX_BYTES): ImagePickerError | null {
  if (!ACCEPTED_TYPES.includes(file.type)) return 'type';
  if (file.size > maxBytes) return 'size';
  return null;
}
