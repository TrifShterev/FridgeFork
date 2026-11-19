import { useTranslation } from 'react-i18next';
import { DateInput } from '../../ui/DateInput/DateInput';
import styles from './Company.module.css';
import { MAX_RANGE_DAYS, rangeProblem, type DateRange } from './companyRange';

export interface CompanyDateRangeProps {
  value: DateRange;
  onChange: (value: DateRange) => void;
  /** Selector prefix: `${prefix}-from` and `${prefix}-to`. */
  'data-cy': string;
}

/** Two date fields (From, To) with the range check below them. */
export function CompanyDateRange({ value, onChange, 'data-cy': prefix }: CompanyDateRangeProps) {
  const { t } = useTranslation();
  const problem = rangeProblem(value);
  const error = problem === null || problem === 'missing' ? undefined : t(`company.range.${problem}`, { max: MAX_RANGE_DAYS });
  return (
    <div className={styles.dateRange}>
      <DateInput
        label={t('company.shopping.from')}
        value={value.from}
        onValueChange={(from) => {
          onChange({ ...value, from });
        }}
        data-cy={`${prefix}-from`}
      />
      <DateInput
        label={t('company.shopping.to')}
        value={value.to}
        onValueChange={(to) => {
          onChange({ ...value, to });
        }}
        {...(error ? { error } : {})}
        data-cy={`${prefix}-to`}
      />
    </div>
  );
}
