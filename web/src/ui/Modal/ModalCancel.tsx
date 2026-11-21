import { useTranslation } from 'react-i18next';
import { Button } from '../Button/Button';
import { useModalRequestClose } from './modalContext';

export interface ModalCancelProps {
  /** The dialog's own close handler (used as is when the dialog does not guard unsaved changes). */
  onClose: () => void;
  size?: 'sm' | 'md' | 'lg' | 'xl';
  'data-cy': string;
}

/** The Cancel button of a dialog form: closes through the dialog's unsaved-changes check. */
export function ModalCancel({ onClose, size = 'lg', 'data-cy': dataCy }: ModalCancelProps) {
  const { t } = useTranslation();
  const requestClose = useModalRequestClose(onClose);
  return (
    <Button variant="ghost" size={size} onClick={requestClose} data-cy={dataCy}>
      {t('common.cancel')}
    </Button>
  );
}
