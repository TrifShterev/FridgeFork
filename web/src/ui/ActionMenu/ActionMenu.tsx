import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import { cx } from '../cx';
import { MoreIcon } from '../Icon/icons';
import styles from './ActionMenu.module.css';

export interface ActionMenuItem {
  key: string;
  label: string;
  icon?: ReactNode;
  /** `danger` for a destructive action. */
  tone?: 'default' | 'danger';
  disabled?: boolean;
  onSelect: () => void;
  'data-cy': string;
}

export interface ActionMenuProps {
  /** Accessible name of the ⋯ button ("More actions for Berry pancakes"). */
  label: string;
  items: readonly ActionMenuItem[];
  /** The side of the button the panel lines up with. */
  align?: 'start' | 'end';
  size?: 'sm' | 'md';
  className?: string;
  /** Button selector; the panel gets `${data-cy}-panel`. */
  'data-cy': string;
}

/**
 * A ⋯ button with a small menu of actions. Closes on Escape (focus goes back to the button), on a click outside,
 * and after an item runs. Arrow keys move between items.
 */
export function ActionMenu({ label, items, align = 'end', size = 'md', className, 'data-cy': dataCy }: ActionMenuProps) {
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  const buttonRef = useRef<HTMLButtonElement>(null);
  const panelId = useId();

  useEffect(() => {
    if (!open) return undefined;
    const onPointer = (event: PointerEvent) => {
      if (event.target instanceof Node && rootRef.current?.contains(event.target) !== true) setOpen(false);
    };
    document.addEventListener('pointerdown', onPointer);
    return () => {
      document.removeEventListener('pointerdown', onPointer);
    };
  }, [open]);

  const focusItem = (index: number) => {
    const nodes = rootRef.current?.querySelectorAll<HTMLButtonElement>('[role="menuitem"]:not(:disabled)');
    if (!nodes || nodes.length === 0) return;
    nodes[(index + nodes.length) % nodes.length]?.focus();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    if (!open) return;
    if (event.key === 'Escape') {
      event.stopPropagation();
      setOpen(false);
      buttonRef.current?.focus();
      return;
    }
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    event.preventDefault();
    const nodes = Array.from(rootRef.current?.querySelectorAll<HTMLButtonElement>('[role="menuitem"]:not(:disabled)') ?? []);
    const current = nodes.findIndex((node) => node === document.activeElement);
    focusItem(event.key === 'ArrowDown' ? current + 1 : current <= 0 ? nodes.length - 1 : current - 1);
  };

  return (
    // The keydown handler only adds Escape and arrow keys to the buttons inside; the wrapper is not interactive itself.
    <div ref={rootRef} className={cx(styles.root, className)} onKeyDown={onKeyDown}>
      <button
        ref={buttonRef}
        type="button"
        className={cx(styles.trigger, size === 'sm' && styles.sm)}
        aria-label={label}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? panelId : undefined}
        onClick={() => {
          setOpen((value) => !value);
        }}
        data-cy={dataCy}
      >
        <MoreIcon size={20} />
      </button>
      {open ? (
        <div id={panelId} role="menu" className={cx(styles.panel, align === 'start' ? styles.start : styles.end)} data-cy={`${dataCy}-panel`}>
          {items.map((item) => (
            <button
              key={item.key}
              type="button"
              role="menuitem"
              className={cx(styles.item, item.tone === 'danger' && styles.danger)}
              disabled={item.disabled}
              onClick={() => {
                setOpen(false);
                buttonRef.current?.focus();
                item.onSelect();
              }}
              data-cy={item['data-cy']}
            >
              {item.icon ? <span className={styles.icon}>{item.icon}</span> : null}
              {item.label}
            </button>
          ))}
        </div>
      ) : null}
    </div>
  );
}
