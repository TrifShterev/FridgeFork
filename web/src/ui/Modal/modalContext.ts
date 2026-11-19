import { createContext, useContext, useEffect } from 'react';

export interface ModalControl {
  /** Close, including the "discard your changes?" check of a dirty dialog. */
  requestClose: () => void;
  /** A form inside the dialog reports whether it holds edits. */
  setDirty: (dirty: boolean) => void;
}

/** What the enclosing <Modal> offers to the form inside it. */
export const ModalControlContext = createContext<ModalControl | null>(null);

/**
 * Close function for a Cancel button inside a <Modal>: for a dirty dialog with `confirmCloseWhenDirty` it asks
 * before discarding, like Escape and the backdrop do. Pass the dialog's own `onClose` as the fallback.
 */
export function useModalRequestClose(fallback: () => void): () => void {
  return useContext(ModalControlContext)?.requestClose ?? fallback;
}

/** Reports the form's dirty state to the enclosing <Modal> (set `confirmCloseWhenDirty` on it). */
export function useModalDirty(dirty: boolean): void {
  const control = useContext(ModalControlContext);
  const setDirty = control?.setDirty;
  useEffect(() => {
    setDirty?.(dirty);
    return () => {
      setDirty?.(false);
    };
  }, [dirty, setDirty]);
}
