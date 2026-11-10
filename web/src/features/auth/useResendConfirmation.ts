import { useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { getGetCurrentUserQueryKey, useResendEmailConfirmation } from '../../api/generated/endpoints/me/me';
import { isApiError } from '../../api/problem';
import { useToast } from '../../ui/Toast/toastContext';

/** Sends the confirmation e-mail again and reports the result as a toast (shared by the banner and the account page). */
export function useResendConfirmation(): { resend: () => void; pending: boolean } {
  const { t } = useTranslation();
  const toast = useToast();
  const queryClient = useQueryClient();
  const mutation = useResendEmailConfirmation();

  const resend = () => {
    mutation.mutate(undefined, {
      onSuccess: () => {
        toast.show({ message: t('emailBanner.sent'), tone: 'success', 'data-cy': 'email-resend-toast' });
      },
      onError: (failure) => {
        if (isApiError(failure) && failure.status === 409) {
          // Confirmed in the meantime (another tab or device): refresh the user so the banner goes away.
          toast.show({ message: t('emailBanner.alreadyConfirmed'), tone: 'info', 'data-cy': 'email-resend-toast' });
          void queryClient.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() });
        } else {
          toast.show({ message: t('emailBanner.failed'), tone: 'error', 'data-cy': 'email-resend-toast' });
        }
      },
    });
  };

  return { resend, pending: mutation.isPending };
}
