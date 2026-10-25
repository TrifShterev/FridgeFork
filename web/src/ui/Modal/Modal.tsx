import { useEffect, useId, useRef, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import { CloseIcon } from '../Icon/icons';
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
  children,
  className,
  'data-cy': dataCy,
}: ModalProps) {
  const { t } = useTranslation();
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const descriptionId = useId();
  const sel = (suffix: string) => (dataCy ? `${dataCy}-${suffix}` : undefined);

  useEffect(() => {
    const dialog = ref.current;
    if (!dialog) return;
    if (open && !dialog.open) dialog.showModal();
    if (!open && dialog.open) dialog.close();
  }, [open]);

  return (
    <dialog
      ref={ref}
      className={cx(styles.dialog, className)}
      aria-labelledby={titleId}
      aria-describedby={description ? descriptionId : undefined}
      onCancel={(event) => {
        event.preventDefault(); // keep `open` the single source of truth
        onClose();
      }}
      onClick={(event) => {
        // A click on the ::backdrop targets the dialog itself, outside its box.
        if (event.target !== event.currentTarget) return;
        const box = event.currentTarget.getBoundingClientRect();
        const inside =
          event.clientX >= box.left && event.clientX <= box.right && event.clientY >= box.top && event.clientY <= box.bottom;
        if (!inside) onClose();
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
          {children}
          {showCloseButton ? (
            <button type="button" className={styles.close} onClick={onClose} aria-label={t('common.close')} data-cy={sel('close')}>
              <CloseIcon />
            </button>
          ) : null}
        </div>
      ) : null}
    </dialog>
  );
}
