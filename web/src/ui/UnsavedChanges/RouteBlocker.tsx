import { useEffect, type RefObject } from 'react';
import { useBlocker } from 'react-router';
import { UnsavedChangesDialog } from './UnsavedChangesDialog';

export interface RouteBlockerProps {
  dirty: boolean;
  bypassRef: RefObject<boolean>;
}

/** Blocks router navigations away from the page while `dirty` and asks first. Needs a data router (`useBlocker`). */
export function RouteBlocker({ dirty, bypassRef }: RouteBlockerProps) {
  const blocker = useBlocker(
    ({ currentLocation, nextLocation }) => dirty && !bypassRef.current && currentLocation.pathname !== nextLocation.pathname,
  );

  // A blocker whose form turned clean meanwhile (saved, then navigated) must not stay armed.
  useEffect(() => {
    if (!dirty && blocker.state === 'blocked') blocker.proceed();
  }, [dirty, blocker]);

  return (
    <UnsavedChangesDialog
      open={blocker.state === 'blocked'}
      onStay={() => {
        if (blocker.state === 'blocked') blocker.reset();
      }}
      onLeave={() => {
        if (blocker.state === 'blocked') blocker.proceed();
      }}
    />
  );
}
