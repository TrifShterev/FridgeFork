import { Component, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import styles from './SnapCapture.module.css';

function SnapLoadError() {
  const { t } = useTranslation();
  return (
    <div
      className={`${styles.card} ${styles.loadError}`}
      role='alert'
      data-cy='snap-fridge-load-error'
    >
      <h2 className={styles.title}>{t('snap.loadError.title')}</h2>
      <p className={styles.lead}>{t('snap.loadError.body')}</p>
      <Button
        variant='primary'
        onClick={() => {
          window.location.reload();
        }}
        data-cy='snap-fridge-load-retry'
      >
        {t('snap.loadError.retry')}
      </Button>
    </div>
  );
}

interface State {
  failed: boolean;
}

/** Keeps a failed lazy chunk (stale deploy, dev re-optimisation) from taking down the whole route. */
export class SnapLoadBoundary extends Component<
  { children: ReactNode },
  State
> {
  override state: State = { failed: false };

  static getDerivedStateFromError(): State {
    return { failed: true };
  }

  override render() {
    return this.state.failed ? <SnapLoadError /> : this.props.children;
  }
}
