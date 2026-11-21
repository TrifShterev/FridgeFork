import { useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { isApiError } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { Input } from '../../ui/Input/Input';
import { Modal } from '../../ui/Modal/Modal';
import { useToast } from '../../ui/Toast/toastContext';
import { LIMIT_MESSAGE_KEY } from '../auth/limitMessages';
import { useSaveGate } from '../auth/saveGateContext';
import { proPath, useNextPlan } from '../pro/useNextPlan';
import styles from './FridgeNameDialog.module.css';
import { useFridge } from './useFridge';
import { useFridges } from './useFridges';

const MAX_NAME = 40;

export type FridgeNameDialogProps =
  | { mode: 'create'; open: boolean; onClose: () => void }
  | { mode: 'rename'; open: boolean; onClose: () => void; fridgeId: string; currentName: string };

/**
 * One dialog for the two ways a fridge gets a name. Create copies the active fridge into a new one (the new fridge
 * stays inactive; the toast offers "Switch to it"). Rename changes an extra fridge's name. The form is mounted only
 * while open so every opening starts empty.
 */
export function FridgeNameDialog(props: FridgeNameDialogProps) {
  const { t } = useTranslation();
  const { open, onClose } = props;
  const title = props.mode === 'create' ? t('fridge.nameDialog.createTitle') : t('fridge.nameDialog.renameTitle');
  return (
    <Modal open={open} onClose={onClose} title={title} data-cy="fridge-save-dialog">
      {open ? <NameForm {...props} /> : null}
    </Modal>
  );
}

function NameForm(props: FridgeNameDialogProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const { requestUpsell } = useSaveGate();
  const fridges = useFridges();
  const nextPlan = useNextPlan();
  const { items } = useFridge();
  const [name, setName] = useState(props.mode === 'rename' ? props.currentName : '');
  const [error, setError] = useState<string | undefined>();
  const [busy, setBusy] = useState(false);
  const { onClose } = props;

  const handleFailure = (failure: unknown) => {
    if (isApiError(failure)) {
      if (failure.status === 409 && failure.problem.code === 'fridge-name-taken') {
        setError(t('fridge.nameDialog.nameTaken'));
        return;
      }
      if (failure.status === 409 && failure.problem.code === 'saved-limit-reached') {
        onClose();
        const limit = failure.problem.limit ?? fridges.data?.extraFridgeLimit ?? 0;
        toast.show({
          message: t(LIMIT_MESSAGE_KEY.fridge, { limit }),
          tone: 'info',
          durationMs: 9000,
          action: { label: t('saved.limitAction'), to: proPath(lang, nextPlan) },
          'data-cy': 'saved-limit-toast',
        });
        return;
      }
      if (failure.status === 403) {
        onClose();
        requestUpsell('extraFridges');
        return;
      }
      if (failure.status === 400) {
        setError(t('fridge.nameDialog.invalid'));
        return;
      }
    }
    setError(t('errors.generic'));
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed.length === 0) {
      setError(t('fridge.nameDialog.required'));
      return;
    }
    setError(undefined);
    setBusy(true);
    const run = async () => {
      try {
        if (props.mode === 'rename') {
          await fridges.rename(props.fridgeId, trimmed);
          onClose();
          toast.show({ message: t('fridge.renamed', { name: trimmed }), tone: 'success', 'data-cy': 'fridge-renamed-toast' });
          return;
        }
        const created = await fridges.create(trimmed);
        const shownName = created.name ?? trimmed;
        onClose();
        toast.show({
          message: t('fridge.savedToast', { name: shownName }),
          tone: 'success',
          durationMs: 10000,
          action: {
            label: t('fridge.switchToIt'),
            onClick: () => {
              fridges.activate(created.id).then(
                () => {
                  toast.show({ message: t('fridge.switchedTo', { name: shownName }), tone: 'success', 'data-cy': 'fridge-switched-toast' });
                },
                () => {
                  toast.show({ message: t('errors.generic'), tone: 'error', 'data-cy': 'fridge-error' });
                },
              );
            },
            'data-cy': 'fridge-saved-switch',
          },
          'data-cy': 'fridge-saved-toast',
        });
      } catch (failure) {
        handleFailure(failure);
      } finally {
        setBusy(false);
      }
    };
    void run();
  };

  return (
    <form className={styles.form} onSubmit={submit} noValidate data-cy="fridge-save-form">
      {props.mode === 'create' ? <p data-cy="fridge-save-body">{t('fridge.nameDialog.createBody', { count: items.length })}</p> : null}
      <Input
        label={t('fridge.nameDialog.nameLabel')}
        hint={t('fridge.nameDialog.nameHint', { max: MAX_NAME })}
        value={name}
        maxLength={MAX_NAME}
        required
        autoComplete="off"
        autoFocus
        error={error}
        onChange={(event) => {
          setName(event.target.value);
          if (error) setError(undefined);
        }}
        data-cy="fridge-save-name"
      />
      <div className={styles.actions}>
        <Button variant="outline" onClick={onClose} data-cy="fridge-save-cancel">
          {t('common.cancel')}
        </Button>
        <Button type="submit" variant="primary" loading={busy} data-cy="fridge-save-submit">
          {props.mode === 'create' ? t('fridge.nameDialog.submitCreate') : t('fridge.nameDialog.submitRename')}
        </Button>
      </div>
    </form>
  );
}
