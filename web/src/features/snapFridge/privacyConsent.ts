import { readString, writeString } from '../../lib/storage';

// Per user, so a shared device asks each account once. The key carries a version, so a changed notice can be
// accepted again by bumping it.
const PREFIX = 'ff.snap.privacy.v1.';

export function hasAcceptedSnapPrivacy(userId: string): boolean {
  return readString(`${PREFIX}${userId}`) === '1';
}

/** Remembers the acceptance; returns false when storage is unavailable (the notice then shows again next time). */
export function acceptSnapPrivacy(userId: string): boolean {
  return writeString(`${PREFIX}${userId}`, '1');
}
