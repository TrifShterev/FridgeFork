import { useContext, useEffect, useRef } from 'react';
import { UNSAFE_DataRouterContext } from 'react-router';
import { RouteBlocker } from './RouteBlocker';

/**
 * Guards a dirty form: a router navigation away opens the "discard changes?" dialog, and closing or reloading the
 * tab shows the browser's own prompt. Render the returned `dialog` once in the page. Outside a data router (a
 * component test) only the browser prompt is armed.
 */
export function useUnsavedChangesGuard(dirty: boolean) {
  const inDataRouter = useContext(UNSAFE_DataRouterContext) !== null;
  const bypassRef = useRef(false);

  useEffect(() => {
    if (!dirty) return;
    const onBeforeUnload = (event: BeforeUnloadEvent) => {
      if (!bypassRef.current) event.preventDefault();
    };
    window.addEventListener('beforeunload', onBeforeUnload);
    return () => {
      window.removeEventListener('beforeunload', onBeforeUnload);
    };
  }, [dirty]);

  const dialog = inDataRouter ? <RouteBlocker dirty={dirty} bypassRef={bypassRef} /> : null;
  /** Call right before navigating away after a successful save, so the guard stays quiet. */
  const allowNavigation = () => {
    bypassRef.current = true;
  };
  return { dialog, allowNavigation };
}
