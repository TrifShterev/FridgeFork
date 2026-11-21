import { useTranslation } from 'react-i18next';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { LockIcon, PlusIcon } from '../../ui/Icon/icons';
import { useToast } from '../../ui/Toast/toastContext';
import { LIMIT_MESSAGE_KEY } from '../auth/limitMessages';
import { useSaveGate } from '../auth/saveGateContext';
import { useCapabilities } from '../auth/session';
import { proPath, useNextPlan } from '../pro/useNextPlan';
import { useFridge } from './useFridge';
import { useFridges } from './useFridges';

/**
 * "New fridge": copies the current fridge into a new extra fridge. A guest or a plan without extra fridges gets the
 * usual gate; a full plan gets the limit toast. The cap is known from GET /me/fridges, so no request is needed to say so.
 */
export function NewFridgeButton({ className }: { className?: string }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const { requestSave } = useSaveGate();
  const { canSaveFridges } = useCapabilities();
  const fridges = useFridges();
  const nextPlan = useNextPlan();
  const { items } = useFridge();

  const create = () => {
    if (canSaveFridges && fridges.atLimit) {
      toast.show({
        message: t(LIMIT_MESSAGE_KEY.fridge, { limit: fridges.data?.extraFridgeLimit ?? 0 }),
        tone: 'info',
        durationMs: 9000,
        action: { label: t('saved.limitAction'), to: proPath(lang, nextPlan) },
        'data-cy': 'saved-limit-toast',
      });
      return;
    }
    requestSave({ kind: 'fridge' });
  };

  return (
    <Button
      variant="ghost"
      size="md"
      {...(className ? { className } : {})}
      iconStart={canSaveFridges ? <PlusIcon size={16} /> : <LockIcon size={16} />}
      disabled={items.length === 0}
      onClick={create}
      data-cy="fridge-save-list"
    >
      {t('fridge.newFridge')}
    </Button>
  );
}
