import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Navigate, useLocation, useNavigate, useSearchParams } from 'react-router';
import { trackSignUpComplete, trackSignUpStart } from '../../../analytics/events';
import { useIsSignedIn } from '../../../api/authToken';
import { useReadExternalSignUpTicket, useRegister, useRegisterExternal } from '../../../api/generated/endpoints/auth/auth';
import { getGetCurrentUserQueryKey, useUploadMyAvatar } from '../../../api/generated/endpoints/me/me';
import type { ConsentsDto } from '../../../api/generated/model/consentsDto';
import type { SessionResponse } from '../../../api/generated/model/sessionResponse';
import { paths } from '../../../app/paths';
import { useLanguage } from '../../../i18n/useLanguage';
import { usePlanVat } from '../../../lib/usePlanPrices';
import { useToast } from '../../../ui/Toast/toastContext';
import { AuthShell } from '../AuthShell';
import styles from '../Auth.module.css';
import { useProviderHrefs } from '../externalProviders';
import { useSaveGate } from '../saveGateContext';
import { safeNext } from '../safeNext';
import { useCompleteSignIn } from '../session';
import { NO_WIDGET_TOKEN, TurnstileWidget } from '../TurnstileWidget';
import { LEGAL_VERSION } from '../../legal/legalVersion';
import { describeSignUpFailure } from './signupErrors';
import { blankToNull, type ExternalSignUp, type SignUpDraft, type SignUpFieldErrors } from './signupModel';
import { SignUpWizard } from './SignUpWizard';
import signup from './SignUp.module.css';

/** The sign-up fields the e-mail and the social flow share. */
function commonFields(draft: SignUpDraft, language: 'bg' | 'en' | 'fi', turnstileToken: string) {
  const consents: ConsentsDto = {
    terms: draft.consents.terms,
    conduct: draft.consents.conduct,
    contentLicence: draft.consents.contentLicence,
    privacy: draft.consents.privacy,
    // The documents' version this build shows. The server rejects anything but its current version.
    version: LEGAL_VERSION,
  };
  return {
    displayName: draft.displayName.trim(),
    phone: draft.phone.trim(),
    addressLine: blankToNull(draft.addressLine),
    city: blankToNull(draft.city),
    postCode: blankToNull(draft.postCode),
    countryCode: draft.countryCode.trim(),
    avatarPresetId: draft.avatarPresetId,
    plan: draft.plan,
    consents,
    language,
    turnstileToken,
  };
}

/**
 * Sign-up wizard page. E-mail sign-up and the Google/Facebook/Apple sign-up (`?ext=<ticket>`, which prefills
 * the name and fixes the e-mail) share the wizard. After registering it signs the user in, uploads the
 * chosen photo, and goes to the account's security tab (2FA chosen) or the dashboard.
 */
export function SignUpPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const queryClient = useQueryClient();
  const toast = useToast();
  const signedIn = useIsSignedIn();
  const { checkoutEnabled } = usePlanVat();
  const completeSignIn = useCompleteSignIn();
  const [searchParams] = useSearchParams();
  const register = useRegister();
  const registerExternal = useRegisterExternal();
  const readTicket = useReadExternalSignUpTicket();
  const uploadAvatar = useUploadMyAvatar();

  // Read once; the effect below removes the ticket from the address bar and history.
  const [ticket] = useState(() => searchParams.get('ext'));
  // Where the plans page's gate banner came from: a same-app path to return to after signing up.
  const [destination] = useState(() => safeNext(searchParams.get('next'), lang));
  // Social sign-up returns to the same place as the e-mail form (the address bar is cleaned below, so read the saved value).
  const providerHrefs = useProviderHrefs(destination ?? undefined);
  const { replayPendingSave } = useSaveGate();
  const [external, setExternal] = useState<(ExternalSignUp & { displayName: string | null }) | null>(null);
  const [ticketFailed, setTicketFailed] = useState(false);
  const [serverErrors, setServerErrors] = useState<SignUpFieldErrors | undefined>();
  const [formError, setFormError] = useState<string | undefined>();
  const [finished, setFinished] = useState(false);
  const [turnstileToken, setTurnstileToken] = useState<string | null>(null);
  const [turnstileReset, setTurnstileReset] = useState(0);
  const requested = useRef(false);

  // The sign-up form was opened (once; StrictMode runs effects twice in development).
  useEffect(() => {
    trackSignUpStart();
  }, []);

  useEffect(() => {
    if (window.location.search !== '') void navigate(pathname, { replace: true });
  }, [navigate, pathname]);

  const { mutate: readTicketMutate } = readTicket;
  useEffect(() => {
    // StrictMode runs effects twice in development; the ticket is read once.
    if (ticket === null || requested.current) return;
    requested.current = true;
    readTicketMutate(
      { data: { ticket } },
      {
        onSuccess: (info) => {
          setExternal({ provider: info.provider, email: info.email, displayName: info.displayName });
        },
        onError: () => {
          setTicketFailed(true);
          setFormError(t('auth.signup.errors.invalidTicket'));
        },
      },
    );
  }, [readTicketMutate, t, ticket]);

  const onToken = useCallback((token: string | null) => {
    setTurnstileToken(token);
  }, []);

  if (signedIn && !finished) return <Navigate to={destination ?? paths.dashboard(lang)} replace />;

  if (ticket !== null && external === null && !ticketFailed) {
    return (
      <AuthShell labelledBy="signup-checking" data-cy="signup-page" tab="signup">
          <p id="signup-checking" className={styles.hint} role="status" data-cy="signup-external-checking">
            {t('auth.signup.externalChecking')}
          </p>
      </AuthShell>
    );
  }

  const onRegistered = async (session: SessionResponse, draft: SignUpDraft, social: boolean) => {
    trackSignUpComplete(social ? 'social' : 'email');
    setFinished(true);
    completeSignIn(session);
    if (draft.avatarFile) {
      try {
        const user = await uploadAvatar.mutateAsync({ data: { file: draft.avatarFile } });
        queryClient.setQueryData(getGetCurrentUserQueryKey(), user);
      } catch {
        toast.show({ message: t('auth.signup.avatarUploadFailed'), tone: 'info', durationMs: 8000, 'data-cy': 'signup-avatar-toast' });
      }
    }
    // A social account arrives with a confirmed e-mail; an e-mail account has a link to follow.
    if (!social) toast.show({ message: t('auth.signup.confirmEmailToast'), tone: 'success', durationMs: 10_000, 'data-cy': 'signup-welcome-toast' });
    // Perform the save the guest asked for before signing up (a toast says how it went).
    replayPendingSave(session.user);
    // With payments live, a paid plan continues to checkout (the plan was not requested by hand).
    const checkoutTarget = checkoutEnabled && draft.plan !== 'free' ? paths.checkout(lang, draft.plan) : null;
    void navigate(
      draft.enableTwoFactor ? `${paths.account(lang)}?tab=security&setup=2fa` : (checkoutTarget ?? destination ?? paths.dashboard(lang)),
      { replace: true },
    );
  };

  const onFailed = (failure: unknown) => {
    const view = describeSignUpFailure(t, failure);
    setServerErrors(view.fields ? { ...view.fields } : undefined);
    setFormError(view.form);
    if (view.resetTurnstile) setTurnstileReset((value) => value + 1);
  };

  const submit = (draft: SignUpDraft) => {
    setServerErrors(undefined);
    setFormError(undefined);
    if (turnstileToken === null) {
      setFormError(t('auth.errors.turnstilePending'));
      return;
    }
    const common = commonFields(draft, lang, turnstileToken);
    if (external !== null && ticket !== null) {
      registerExternal.mutate(
        { data: { ticket, ...common } },
        {
          onSuccess: (session) => {
            void onRegistered(session, draft, true);
          },
          onError: onFailed,
        },
      );
      return;
    }
    register.mutate(
      { data: { email: draft.email.trim(), password: draft.password, ...common } },
      {
        onSuccess: (session) => {
          void onRegistered(session, draft, false);
        },
        onError: onFailed,
      },
    );
  };

  return (
    <SignUpWizard
      {...(external ? { external: { provider: external.provider, email: external.email } } : {})}
      {...(external?.displayName ? { initial: { displayName: external.displayName } } : {})}
      providerHrefs={providerHrefs}
      loginHref={paths.login(lang)}
      serverErrors={serverErrors}
      formError={formError}
      submitting={register.isPending || registerExternal.isPending || uploadAvatar.isPending}
      turnstile={
        <>
          <div className={styles.turnstile}>
            <TurnstileWidget onToken={onToken} resetKey={turnstileReset} />
          </div>
          {turnstileToken === NO_WIDGET_TOKEN ? (
            <p className={signup.muted} data-cy="signup-no-turnstile">
              {t('auth.login.noTurnstile')}
            </p>
          ) : null}
        </>
      }
      onSubmit={submit}
    />
  );
}
