import { useSyncExternalStore } from 'react';
import {
  closeConsent,
  getConsentState,
  getServerConsentState,
  openConsent,
  resetConsent,
  setConsent,
  subscribeConsent,
  type ConsentStatus,
} from './consentStore';

export type { ConsentStatus } from './consentStore';

export interface UseConsent {
  /** `'unset'` until the visitor chooses (and on the server). Analytics may load only when this is `'granted'`. */
  status: ConsentStatus;
  /** The banner is showing. */
  isOpen: boolean;
  grant: () => void;
  deny: () => void;
  /** Forget the choice and ask again. */
  reset: () => void;
  /** Show the banner again without changing the stored choice. */
  reopen: () => void;
  /** Hide the banner without choosing. */
  dismiss: () => void;
}

/** The cookie and analytics choice. The analytics loader reads `status`; nothing loads while it is not `'granted'`. */
export function useConsent(): UseConsent {
  const state = useSyncExternalStore(subscribeConsent, getConsentState, getServerConsentState);
  return {
    status: state.status,
    isOpen: state.open,
    grant: () => {
      setConsent('granted');
    },
    deny: () => {
      setConsent('denied');
    },
    reset: resetConsent,
    reopen: openConsent,
    dismiss: closeConsent,
  };
}
