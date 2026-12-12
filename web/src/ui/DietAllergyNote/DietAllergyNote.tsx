import { useTranslation } from 'react-i18next';
import { cx } from '../cx';
import styles from './DietAllergyNote.module.css';

export interface DietAllergyNoteProps {
  /** Tight placement (filters, recipe header): smaller type, less padding. */
  compact?: boolean;
  className?: string;
}

/** Calm info note: diet filters are preferences, not allergy information. Plain text only. */
export function DietAllergyNote({ compact = false, className }: DietAllergyNoteProps) {
  const { t } = useTranslation();
  return (
    <p className={cx(styles.note, compact && styles.compact, className)} data-cy="diet-allergy-note">
      {t('diets.allergyNote')}
    </p>
  );
}
