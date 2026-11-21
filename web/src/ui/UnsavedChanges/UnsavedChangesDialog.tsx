import { useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../Button/Button';
import { Modal } from '../Modal/Modal';
import styles from './UnsavedChangesDialog.module.css';

export interface UnsavedChangesDialogProps {
  open: boolean;
  /** Keep editing. */
  onStay: () => void;
  /** Discard the edits and leave. */
  onLeave: () => void;
}

/** "Discard your changes?" confirm. Focus starts on the safe choice (keep editing). */
export function UnsavedChangesDialog({ open, onStay, onLeave }: UnsavedChangesDialogProps) {
  const { t } = useTranslation();
  const stayRef = useRef<HTMLButtonElement>(null);
  return (
    <Modal
      open={open}
      onClose={onStay}
      title={t('unsaved.title')}
      description={t('unsaved.body')}
      initialFocusRef={stayRef}
      showCloseButton={false}
      data-cy="unsaved-dialog"
    >
      <div className={styles.actions}>
        <Button ref={stayRef} variant="primary" onClick={onStay} data-cy="unsaved-stay">
          {t('unsaved.stay')}
        </Button>
        <Button variant="danger" onClick={onLeave} data-cy="unsaved-confirm">
          {t('unsaved.leave')}
        </Button>
      </div>
    </Modal>
  );
}
