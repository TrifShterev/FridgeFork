import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { generatePassword } from './generatePassword';
import { PasswordInput } from './PasswordInput';
import { PasswordRulesList } from './PasswordRulesList';

export interface NewPasswordFieldProps {
  label: string;
  value: string;
  onChange: (value: string) => void;
  error?: string;
  /** Selector of the field; the generate button is `${dataCy}-generate`, the rules list `${dataCy}-rules`, each rule `${dataCy}-rule-<id>`. */
  'data-cy': string;
}

/**
 * The password an admin sets for someone else: the field, the live rules checklist and a "Generate password" button.
 * Generating fills a random password that meets every rule and shows it, so it can be copied and handed over.
 */
export function NewPasswordField({ label, value, onChange, error, 'data-cy': dataCy }: NewPasswordFieldProps) {
  const { t } = useTranslation();
  const [visible, setVisible] = useState(false);
  return (
    <>
      <PasswordInput
        label={label}
        value={value}
        onChange={(event) => {
          onChange(event.target.value);
        }}
        visible={visible}
        onVisibleChange={setVisible}
        autoComplete="new-password"
        aside={
          <Button
            variant="link"
            size="sm"
            onClick={() => {
              onChange(generatePassword());
              setVisible(true);
            }}
            data-cy={`${dataCy}-generate`}
          >
            {t('auth.generate.button')}
          </Button>
        }
        {...(error ? { error } : {})}
        data-cy={dataCy}
      />
      <PasswordRulesList password={value} data-cy={`${dataCy}-rules`} ruleDataCy={`${dataCy}-rule`} />
    </>
  );
}
