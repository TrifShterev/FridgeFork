import { useEffect, useId, useRef, useState, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { useIsSignedIn } from '../../api/authToken';
import { Button } from '../../ui/Button/Button';
import { cx } from '../../ui/cx';
import { CloseIcon, ListIcon } from '../../ui/Icon/icons';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import styles from './ShoppingListFloat.module.css';
import { ShoppingList } from './ShoppingList';
import { useShoppingList } from './useShoppingList';

export interface ShoppingListFloatProps {
  /** The inline list. The floating button appears only while this element is scrolled out of the viewport. */
  anchorRef: RefObject<HTMLElement | null>;
}

/** True while the element is (partly) inside the viewport. Starts as true so the button never flashes on load. */
function useInViewport(ref: RefObject<HTMLElement | null>): boolean {
  const [visible, setVisible] = useState(true);
  useEffect(() => {
    const element = ref.current;
    if (!element || typeof IntersectionObserver === 'undefined') return;
    const observer = new IntersectionObserver((entries) => {
      const last = entries[entries.length - 1];
      if (last) setVisible(last.isIntersecting);
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, [ref]);
  return visible;
}

/**
 * "Show / Hide shopping list": a floating button that appears once the inline list has scrolled away and opens the
 * same parchment list in a popover panel. Esc and a click outside close it; focus moves into the panel on open and
 * back to the button on close.
 */
export function ShoppingListFloat({ anchorRef }: ShoppingListFloatProps) {
  const { t } = useTranslation();
  const signedIn = useIsSignedIn();
  const query = useShoppingList(signedIn);
  const inlineVisible = useInViewport(anchorRef);
  const [open, setOpen] = useState(false);
  const panelId = useId();
  const buttonRef = useRef<HTMLButtonElement>(null);
  const panelRef = useRef<HTMLDivElement>(null);

  // The inline list is back in view: the popover has no job left.
  const shown = !inlineVisible && query.data !== undefined;
  const isOpen = open && shown;
  // The inline list came back into view while the panel was open: reset, so it does not pop open again later.
  if (open && !shown) setOpen(false);

  useEffect(() => {
    if (!isOpen) return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      setOpen(false);
      buttonRef.current?.focus();
    };
    const onPointer = (event: PointerEvent) => {
      const target = event.target;
      if (!(target instanceof Node)) return;
      if (panelRef.current?.contains(target) || buttonRef.current?.contains(target)) return;
      // Clicks inside the delete dialog (a top-layer <dialog>) and the toasts are not "outside".
      if (target instanceof Element && target.closest('dialog, [role="status"], [role="alert"]')) return;
      setOpen(false);
    };
    document.addEventListener('keydown', onKey);
    document.addEventListener('pointerdown', onPointer);
    return () => {
      document.removeEventListener('keydown', onKey);
      document.removeEventListener('pointerdown', onPointer);
    };
  }, [isOpen]);

  // Focus moves into the panel (its heading) when it opens.
  useEffect(() => {
    if (!isOpen) return;
    panelRef.current?.querySelector<HTMLElement>('h2')?.focus({ preventScroll: true });
  }, [isOpen]);

  if (!shown) return null;

  const left = query.data.totalCount - query.data.checkedCount;

  return (
    <div className={styles.root} data-cy="dashboard-list-float">
      {isOpen ? (
        <div
          ref={panelRef}
          id={panelId}
          role="dialog"
          aria-label={t('shoppingList.title')}
          className={styles.panel}
          data-cy="dashboard-list-popover"
        >
          <ShoppingList variant="card" fill />
        </div>
      ) : null}
      <Button
        ref={buttonRef}
        variant="secondary"
        size="lg"
        className={cx(styles.toggle, isOpen && styles.toggleOpen)}
        aria-expanded={isOpen}
        aria-controls={panelId}
        iconStart={isOpen ? <CloseIcon size={18} /> : <ListIcon size={18} />}
        onClick={() => {
          setOpen(!isOpen);
        }}
        data-cy="dashboard-list-toggle"
      >
        <span>{isOpen ? t('shoppingList.floatHide') : t('shoppingList.floatShow')}</span>
        {left > 0 && !isOpen ? (
          <>
            {/* The seal is a visual count; its meaning is part of the button's name. */}
            <VisuallyHidden>, {t('shoppingList.floatLeft', { count: left })}</VisuallyHidden>
            <span className={styles.badge} aria-hidden="true" data-cy="dashboard-list-toggle-count">
              {left}
            </span>
          </>
        ) : null}
      </Button>
    </div>
  );
}
