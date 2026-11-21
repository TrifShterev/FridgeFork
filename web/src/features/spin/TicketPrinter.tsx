import { useTranslation } from 'react-i18next';
import { cx } from '../../ui/cx';
import styles from './TicketPrinter.module.css';

/** Result titles are shortened to this many characters on the paper. */
const TITLE_CHARS = 22;

function shorten(title: string): string {
  const chars = Array.from(title.trim());
  return chars.length > TITLE_CHARS ? `${chars.slice(0, TITLE_CHARS - 1).join('')}…` : chars.join('');
}

export interface TicketPrinterProps {
  /** The real result titles, in order. `null` (or a missing entry) prints as dashes until the answer arrives. */
  titles: readonly (string | null)[];
  /** How many lines the paper has (default 3). */
  lines?: number;
  /** First name of the signed-in user; omit for the guest wording. */
  name?: string | null;
  className?: string;
  /** Root selector (default "spin-printer"). */
  'data-cy'?: string;
}

/**
 * The cream ticket printer that prints the order while the fork spins. Decorative (`aria-hidden`): the ForkLoader carries
 * the status text. Mono type on `surface-ticket` paper, with a blinking LED.
 */
export function TicketPrinter({ titles, lines = 3, name, className, 'data-cy': dataCy = 'spin-printer' }: TicketPrinterProps) {
  const { t } = useTranslation();
  const table = (name?.trim() ? name.trim() : t('spin.printer.guest')).toLocaleUpperCase();
  const rows = Array.from({ length: lines }, (_, index) => {
    const title = titles[index];
    return { key: index, number: `#${String(index + 1).padStart(2, '0')}`, text: title ? shorten(title) : '- - - - - - -' };
  });

  return (
    <div className={cx(styles.printer, className)} aria-hidden="true" data-cy={dataCy}>
      <div className={styles.body}>
        <span className={styles.wordmark}>{t('spin.printer.wordmark')}</span>
        <span className={styles.status}>
          <span className={styles.led} />
          {t('spin.printer.printing')}
        </span>
      </div>
      <div className={styles.slot} />
      <div className={styles.paperWindow}>
        <div className={styles.paper} data-cy={`${dataCy}-paper`}>
          <p className={styles.order}>{t('spin.printer.order', { name: table })}</p>
          <ol className={styles.lines}>
            {rows.map((row) => (
              <li key={row.key} className={styles.row}>
                <span>{row.number}</span>
                <span>{row.text}</span>
              </li>
            ))}
          </ol>
          <div className={styles.barcode} />
        </div>
      </div>
    </div>
  );
}
