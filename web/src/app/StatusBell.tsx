import { BellIcon } from '../ui/Icon/icons';
import styles from './StatusPage.module.css';

/** The decorative hand bell above a status page, with a hand-written note beside it. */
export function StatusBell({ note }: { note: string }) {
  return (
    <div className={styles.bellRow}>
      <span className={styles.bell} aria-hidden="true">
        <BellIcon size={28} />
      </span>
      <p className={styles.note}>{note}</p>
    </div>
  );
}
