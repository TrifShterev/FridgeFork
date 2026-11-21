import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { cx } from '../../ui/cx';
import { CheckIcon } from '../../ui/Icon/icons';
import styles from './AuthShell.module.css';

const BENEFITS = ['one', 'two', 'three'] as const;
const TICKETS = ['one', 'two'] as const;

export interface AuthShellProps {
  /** Id of the heading inside `children` that names the page. */
  labelledBy: string;
  /** Page selector. */
  'data-cy': string;
  /** Log in | Sign up tab strip above the form (the two pages that share the layout). `null` hides it. */
  tab?: 'login' | 'signup' | null;
  /** "Continue as guest" below the form. */
  guest?: boolean;
  /** Wider card (the sign-up wizard). */
  wide?: boolean;
  children: ReactNode;
}

/** The decorative bell of the brand panel (not a button here). */
function BellMark() {
  return (
    <svg className={styles.bell} viewBox="0 0 120 140" width="120" height="140" aria-hidden="true" focusable="false">
      <rect className={styles.handle} x="53" y="82" width="14" height="46" rx="7" />
      <rect className={styles.grip} x="50" y="122" width="20" height="10" rx="5" />
      <path className={styles.dome} d="M20 84c0-26 15-46 40-46s40 20 40 46v6H20z" />
      <path className={styles.shine} d="M34 80c1-14 8-26 18-31" />
      <rect className={styles.lip} x="14" y="84" width="92" height="12" rx="6" />
      <circle className={styles.knob} cx="60" cy="34" r="6" />
    </svg>
  );
}

/**
 * The two-column auth layout (brand register): a left panel with the bell, a hand-written note, three benefits and two
 * mini tickets, and the form card on the right. Log in and Sign up share it with a tab strip; forgot, reset and confirm
 * use the same panel without the tabs. On phones the panel shrinks to the bell and the note.
 */
export function AuthShell({ labelledBy, 'data-cy': dataCy, tab = null, guest = false, wide = false, children }: AuthShellProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <section className={styles.page} aria-labelledby={labelledBy} data-cy={dataCy}>
      <aside className={styles.panel} data-cy="auth-panel">
        <BellMark />
        <p className={styles.note} data-cy="auth-panel-note">
          {t('auth.panel.note')}
        </p>
        <p className={styles.panelTitle}>{t('auth.panel.title')}</p>
        <ul className={styles.benefits} data-cy="auth-panel-benefits">
          {BENEFITS.map((key) => (
            <li key={key} className={styles.benefit}>
              <span className={styles.tick} aria-hidden="true">
                <CheckIcon size={14} />
              </span>
              {t(`auth.panel.benefit.${key}`)}
            </li>
          ))}
        </ul>
        <ul className={styles.tickets} aria-hidden="true">
          {TICKETS.map((key) => (
            <li key={key} className={cx(styles.ticket, key === 'two' && styles.ticketTwo)}>
              <span className={styles.ticketHeader}>{t(`auth.panel.ticket.${key}.head`)}</span>
              <span className={styles.ticketTitle}>{t(`auth.panel.ticket.${key}.title`)}</span>
            </li>
          ))}
        </ul>
      </aside>

      <div className={cx(styles.card, wide && styles.wide)}>
        {tab ? (
          <nav className={styles.tabs} aria-label={t('auth.tabs.label')} data-cy="auth-tabs">
            <Link to={paths.login(lang)} className={styles.tab} aria-current={tab === 'login' ? 'page' : undefined} data-cy="auth-tab-login">
              {t('nav.login')}
            </Link>
            <Link to={paths.signup(lang)} className={styles.tab} aria-current={tab === 'signup' ? 'page' : undefined} data-cy="auth-tab-signup">
              {t('nav.signup')}
            </Link>
          </nav>
        ) : null}
        {children}
        {guest ? (
          <p className={styles.guest}>
            <Link to={paths.home(lang)} className={styles.guestLink} data-cy="auth-continue-guest">
              {t('auth.guest')}
            </Link>
          </p>
        ) : null}
      </div>
    </section>
  );
}
