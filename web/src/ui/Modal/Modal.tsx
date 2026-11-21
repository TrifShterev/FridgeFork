import { useEffect, useId, useMemo, useRef, useState, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import { CloseIcon } from '../Icon/icons';
import { IconButton } from '../IconButton/IconButton';
import { UnsavedChangesDialog } from '../UnsavedChanges/UnsavedChangesDialog';
import { DIALOG_CHANGE_EVENT } from './dialogEvents';
import { ModalControlContext, type ModalControl } from './modalContext';
import styles from './Modal.module.css';

export interface ModalProps {
  open: boolean;
  /** Called on Escape, backdrop click and the close button. */
  onClose: () => void;
  title: string;
  description?: string;
  /** Decorative icon tile above the title. */
  icon?: ReactNode;
  /** Shows an × close button (default true). */
  showCloseButton?: boolean;
  /** Element to focus when the dialog opens. Destructive confirms point it at Cancel. Default: the browser picks the first focusable element. */
  initialFocusRef?: RefObject<HTMLElement | null>;
  /** True while the form inside holds edits. With confirmCloseWhenDirty, closing then asks before discarding. */
  dirty?: boolean;
  /** Ask "discard your changes?" when a dirty dialog is closed by Escape, the backdrop or the × button. */
  confirmCloseWhenDirty?: boolean;
  children?: ReactNode;
  className?: string;
  /** Dialog selector. Title: `${data-cy}-title`, close button: `${data-cy}-close`. */
  'data-cy'?: string;
}

/**
 * Modal dialog on the native <dialog> element: showModal() gives the focus trap, Escape,
 * the inert background and the top layer; focus returns to the opener on close.
 */
export function Modal({
  open,
  onClose,
  title,
  description,
  icon,
  showCloseButton = true,
  initialFocusRef,
  dirty = false,
  confirmCloseWhenDirty = false,
  children,
  className,
  'data-cy': dataCy,
}: ModalProps) {
  const { t } = useTranslation();
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const descriptionId = useId();
  const [confirmingDiscard, setConfirmingDiscard] = useState(false);
  const [reportedDirty, setReportedDirty] = useState(false);
  const isDirty = dirty || reportedDirty;
  const requestClose = () => {
    if (confirmCloseWhenDirty && isDirty) setConfirmingDiscard(true);
    else onClose();
  };
  const control = useMemo<ModalControl>(
    () => ({
      requestClose: () => {
        if (confirmCloseWhenDirty && isDirty) setConfirmingDiscard(true);
        else onClose();
      },
      setDirty: setReportedDirty,
    }),
    [confirmCloseWhenDirty, isDirty, onClose],
  );
  const sel = (suffix: string) => (dataCy ? `${dataCy}-${suffix}` : undefined);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    if (open && !dialog.open) {
      dialog.showModal();
      initialFocusRef?.current?.focus();
      window.dispatchEvent(new Event(DIALOG_CHANGE_EVENT));
    }
    if (!open && dialog.open) {
      dialog.close();
      window.dispatchEvent(new Event(DIALOG_CHANGE_EVENT));
    }
    // initialFocusRef is a ref object: its identity never changes what should run.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  // A dialog removed while open (its parent stopped rendering it) must also release the toast region.
  useEffect(
    () => () => {
      window.setTimeout(() => window.dispatchEvent(new Event(DIALOG_CHANGE_EVENT)), 0); // after the node is gone
    },
    [],
  );

  return (
    <>
    <dialog
      ref={ref}
      className={cx(styles.dialog, className)}
      aria-labelledby={titleId}
      aria-describedby={description ? descriptionId : undefined}
      onCancel={(event) => {
        event.preventDefault(); // keep `open` the single source of truth
        requestClose();
      }}
      onClick={(event) => {
        // A click on the ::backdrop targets the dialog itself, outside its box.
        if (event.target !== event.currentTarget) return;
        const box = event.currentTarget.getBoundingClientRect();
        const inside =
          event.clientX >= box.left && event.clientX <= box.right && event.clientY >= box.top && event.clientY <= box.bottom;
        if (!inside) requestClose();
      }}
      data-cy={dataCy}
    >
      {open ? (
        <div className={styles.content}>
          {icon ? <div className={styles.icon}>{icon}</div> : null}
          <h2 id={titleId} className={styles.title} data-cy={sel('title')}>
            {title}
          </h2>
          {description ? (
            <p id={descriptionId} className={styles.description}>
              {description}
            </p>
          ) : null}
          <ModalControlContext value={control}>{children}</ModalControlContext>
          {showCloseButton ? (
            <IconButton
              icon={<CloseIcon />}
              className={styles.close}
              onClick={requestClose}
              aria-label={t('common.close')}
              data-cy={sel('close')}
            />
          ) : null}
        </div>
      ) : null}
    </dialog>
    {confirmCloseWhenDirty ? (
      <UnsavedChangesDialog
        open={open && confirmingDiscard}
        onStay={() => {
          setConfirmingDiscard(false);
        }}
        onLeave={() => {
          setConfirmingDiscard(false);
          onClose();
        }}
      />
    ) : null}
    </>
  );
}
