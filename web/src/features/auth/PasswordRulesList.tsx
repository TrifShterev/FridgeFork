import { useTranslation } from 'react-i18next';
import { useDebouncedValue } from '../../lib/useDebouncedValue';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import styles from './Auth.module.css';
import { checkPasswordRules, PASSWORD_RULE_IDS } from './passwordRules';

export interface PasswordRulesListProps {
  password: string;
  /** Selector of the list; each rule gets `${ruleDataCy}-${id}`. */
  'data-cy': string;
  ruleDataCy: string;
}

/**
 * The password rules as text. Each rule says "met" or "not met" (visually hidden, so it is not colour alone), and a polite
 * summary is announced a moment after the user stops typing.
 */
export function PasswordRulesList({ password, 'data-cy': dataCy, ruleDataCy }: PasswordRulesListProps) {
  const { t } = useTranslation();
  const rules = checkPasswordRules(password);
  const met = PASSWORD_RULE_IDS.filter((id) => rules[id]).length;
  const settled = useDebouncedValue(password === '' ? '' : t('auth.reset.rulesSummary', { met, total: PASSWORD_RULE_IDS.length }), 800);

  return (
    <>
      <ul className={styles.rules} aria-label={t('auth.reset.rulesTitle')} data-cy={dataCy}>
        {PASSWORD_RULE_IDS.map((id) => (
          <li key={id} className={rules[id] ? `${styles.rule} ${styles.ruleMet}` : styles.rule} data-met={rules[id]} data-cy={`${ruleDataCy}-${id}`}>
            {t(`auth.reset.rules.${id}`)}
            <VisuallyHidden>{`: ${rules[id] ? t('auth.reset.ruleMet') : t('auth.reset.ruleNotMet')}`}</VisuallyHidden>
          </li>
        ))}
      </ul>
      <VisuallyHidden role="status" aria-live="polite" data-cy={`${ruleDataCy}-summary`}>
        {settled}
      </VisuallyHidden>
    </>
  );
}
