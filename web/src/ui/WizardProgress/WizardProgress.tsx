import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import { CheckIcon } from '../Icon/icons';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './WizardProgress.module.css';

export interface WizardStep {
  id: string;
  label: string;
}

export interface WizardProgressProps {
  steps: readonly WizardStep[];
  /** Zero-based index of the current step. Earlier steps are complete. */
  current: number;
  /** Accessible name of the progress group (it is not a navigation landmark: the steps are not links), e.g. "Sign-up progress". */
  label: string;
  className?: string;
  /** Root selector; each step gets `${data-cy}-step-<id>`. */
  'data-cy'?: string;
}

/**
 * Ordered list of wizard steps. The current step has aria-current="step". On narrow screens only the
 * current step keeps its label, next to a "Step 2 of 4" counter, so the bar fits a phone.
 */
export function WizardProgress({ steps, current, label, className, 'data-cy': dataCy }: WizardProgressProps) {
  const { t } = useTranslation();
  const currentStep = steps[current];

  return (
    <div role="group" aria-label={label} className={cx(styles.root, className)} data-cy={dataCy}>
      <ol className={styles.list}>
        {steps.map((step, index) => {
          const state = index < current ? 'complete' : index === current ? 'current' : 'upcoming';
          return (
            <li
              key={step.id}
              className={cx(styles.item, styles[state])}
              aria-current={state === 'current' ? 'step' : undefined}
              data-state={state}
              data-cy={dataCy ? `${dataCy}-step-${step.id}` : undefined}
            >
              <span className={styles.marker} aria-hidden="true">
                {state === 'complete' ? <CheckIcon size={14} /> : index + 1}
              </span>
              <span className={styles.label}>{step.label}</span>
              {state === 'complete' ? <VisuallyHidden>{t('wizard.completed')}</VisuallyHidden> : null}
            </li>
          );
        })}
      </ol>
      {currentStep ? (
        <p className={styles.counter} data-cy={dataCy ? `${dataCy}-counter` : undefined}>
          {t('wizard.stepOf', { current: current + 1, total: steps.length })}
          {' · '}
          <strong>{currentStep.label}</strong>
        </p>
      ) : null}
    </div>
  );
}
