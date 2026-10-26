import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Button } from '../../ui/Button/Button';
import { Modal } from '../../ui/Modal/Modal';
import styles from './Admin.module.css';

const WARN_BEFORE_MS = 2 * 60_000;
const TICK_MS = 1000;
const ACTIVITY_EVENTS = ['pointerdown', 'keydown'] as const;

export interface IdleGuardProps {
  /** Admin idle limit in minutes (30). */
  minutes: number;
  /** Cheap authenticated request that tells the server the admin is still here. */
  onPing: () => void;
  /** Called when the limit is reached: the session must end. */
  onExpire: () => void;
  /** Called when the admin chooses to log out from the warning. */
  onLogout: () => void;
}

/**
 * Ends an admin session after `minutes` without activity. The server counts requests, not clicks, so
 * while the admin is active the guard pings /me every third of the limit; two minutes before the limit
 * it shows a "Still there?" dialog with a countdown.
 */
export function IdleGuard({ minutes, onPing, onExpire, onLogout }: IdleGuardProps) {
  const { t } = useTranslation();
  const [secondsLeft, setSecondsLeft] = useState<number | null>(null);
  // Set when the effect starts (Date.now is impure, so not during render).
  const lastActivity = useRef(0);
  const lastPing = useRef(0);
  const warning = useRef(false);
  const handlers = useRef({ onPing, onExpire });

  useEffect(() => {
    handlers.current = { onPing, onExpire };
  }, [onPing, onExpire]);

  useEffect(() => {
    const limitMs = minutes * 60_000;
    lastActivity.current = Date.now();
    lastPing.current = lastActivity.current;
    const markActive = () => {
      if (warning.current) return; // only the dialog buttons can dismiss the warning
      lastActivity.current = Date.now();
    };
    for (const name of ACTIVITY_EVENTS) window.addEventListener(name, markActive, { passive: true });

    const timer = window.setInterval(() => {
      const now = Date.now();
      const idleMs = now - lastActivity.current;
      if (idleMs >= limitMs) {
        warning.current = false;
        window.clearInterval(timer);
        handlers.current.onExpire();
        return;
      }
      const warnAt = Math.max(0, limitMs - WARN_BEFORE_MS);
      if (idleMs >= warnAt) {
        warning.current = true;
        setSecondsLeft(Math.ceil((limitMs - idleMs) / 1000));
        return;
      }
      warning.current = false;
      setSecondsLeft(null);
      if (lastActivity.current > lastPing.current && now - lastPing.current > limitMs / 3) {
        lastPing.current = now;
        handlers.current.onPing();
      }
    }, TICK_MS);

    return () => {
      window.clearInterval(timer);
      for (const name of ACTIVITY_EVENTS) window.removeEventListener(name, markActive);
    };
  }, [minutes]);

  const stay = () => {
    warning.current = false;
    lastActivity.current = Date.now();
    lastPing.current = Date.now();
    setSecondsLeft(null);
    handlers.current.onPing();
  };

  const open = secondsLeft !== null;
  return (
    <Modal
      open={open}
      onClose={stay}
      title={t('admin.idle.title')}
      description={t('admin.idle.body')}
      showCloseButton={false}
      data-cy="admin-idle"
    >
      <p className={styles.countdown} role="timer" data-cy="admin-idle-countdown">
        {t('admin.idle.countdown', { seconds: secondsLeft ?? 0 })}
      </p>
      <div className={styles.dialogActions}>
        <Button variant="primary" size="lg" block onClick={stay} data-cy="admin-idle-stay">
          {t('admin.idle.stay')}
        </Button>
        <Button variant="ghost" size="md" block onClick={onLogout} data-cy="admin-idle-logout">
          {t('admin.logout')}
        </Button>
      </div>
    </Modal>
  );
}
