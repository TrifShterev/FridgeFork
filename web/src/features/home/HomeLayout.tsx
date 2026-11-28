import { AppLayout } from '../../app/AppLayout';
import { PublicLayout } from '../../app/PublicLayout';
import { useHomeMode } from './useHomeMode';

/** Layout of `/:lang`: the public layout for the guest landing page, the app layout for Kitchen Home. */
export function HomeLayout() {
  return useHomeMode() === 'landing' ? <PublicLayout /> : <AppLayout />;
}
