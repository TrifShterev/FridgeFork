import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useLanguage } from '../../i18n/useLanguage';
import { Select } from '../../ui/Select/Select';
import { countryOptions } from '../auth/signup/countries';

export interface OptionalCountrySelectProps {
  /** ISO 3166-1 alpha-2 code, or '' for none. */
  value: string;
  onChange: (code: string) => void;
  /** Select selector. */
  'data-cy': string;
}

/** The optional country of an account an admin creates: it decides the price region (BG → Bulgaria prices, else Europe). */
export function OptionalCountrySelect({ value, onChange, 'data-cy': dataCy }: OptionalCountrySelectProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const options = useMemo(
    () => [{ value: '', label: t('admin.country.none') }, ...countryOptions(lang, '').filter((option) => option.value !== '')],
    [lang, t],
  );
  return (
    <Select
      label={t('admin.country.label')}
      value={value}
      options={options}
      hint={t('admin.country.hint')}
      onChange={(event) => {
        onChange(event.target.value);
      }}
      data-cy={dataCy}
    />
  );
}
