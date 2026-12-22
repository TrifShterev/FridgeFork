import { useRef } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../../ui/Button/Button';
import { Modal } from '../../../ui/Modal/Modal';
import { ProgressBar } from '../../../ui/ProgressBar/ProgressBar';
import userStyles from '../AdminUsers.module.css';
import local from './Nutrition.module.css';
import type { useConfirmAll } from './useConfirmAll';

/** The dry-run result, the low-confidence warning, and the progress of the confirm-all loop. */
export function ConfirmAllDialog({ state }: { state: ReturnType<typeof useConfirmAll> }) {
  const { t } = useTranslation();
  const cancelRef = useRef<HTMLButtonElement>(null);
  const { phase, scope, preview, previewError, done } = state;
  const running = phase === 'running';
  const matched = preview?.matched ?? 0;
  const scopeKey = scope === 'all' ? 'all' : 'suggested';

  let content;
  if (phase === 'checking') {
    content = <p>{t('admin.nutrition.bulkAll.checking')}</p>;
  } else if (previewError !== null) {
    content = (
      <p className={userStyles.formError} role="alert" data-cy="nutrition-confirm-all-error">
        {previewError}
      </p>
    );
  } else if (preview !== null && matched === 0) {
    content = <p data-cy="nutrition-confirm-all-nothing">{t('admin.nutrition.bulkAll.nothing')}</p>;
  } else if (preview !== null) {
    content = (
      <div className={local.confirmAllBody}>
        <p data-cy="nutrition-confirm-all-count">{t(`admin.nutrition.bulkAll.body.${scopeKey}`, { count: matched })}</p>
        {preview.lowConfidence > 0 ? (
          <p className={local.warning} role="alert" data-cy="nutrition-confirm-all-low-confidence">
            {t('admin.nutrition.bulkAll.lowConfidence', { count: preview.lowConfidence })}
          </p>
        ) : null}
        {preview.unusableFood > 0 ? <p>{t('admin.nutrition.bulkAll.unusable', { count: preview.unusableFood })}</p> : null}
        {running ? (
          <ProgressBar
            label={t('admin.nutrition.bulkAll.progress')}
            value={done}
            max={Math.max(matched, 1)}
            tone="accent"
            data-cy="nutrition-confirm-all-progress"
          />
        ) : null}
      </div>
    );
  }

  return (
    <Modal
      open={state.open}
      onClose={state.close}
      title={t(`admin.nutrition.bulkAll.title.${scopeKey}`)}
      showCloseButton={!running}
      initialFocusRef={cancelRef}
      data-cy="nutrition-confirm-all-dialog"
    >
      {content}
      <div className={userStyles.formActions}>
        {running ? (
          <Button variant="ghost" onClick={state.stop} data-cy="nutrition-confirm-all-stop">
            {t('admin.nutrition.bulkAll.stop')}
          </Button>
        ) : (
          <>
            <Button ref={cancelRef} variant="ghost" disabled={phase === 'checking'} onClick={state.close} data-cy="nutrition-confirm-all-cancel">
              {preview !== null && matched === 0 ? t('common.close') : t('common.cancel')}
            </Button>
            {preview !== null && matched > 0 ? (
              <Button
                variant="primary"
                onClick={() => {
                  void state.run();
                }}
                data-cy="nutrition-confirm-all-yes"
              >
                {t('admin.nutrition.bulkAll.confirmYes', { count: matched })}
              </Button>
            ) : null}
          </>
        )}
      </div>
    </Modal>
  );
}
