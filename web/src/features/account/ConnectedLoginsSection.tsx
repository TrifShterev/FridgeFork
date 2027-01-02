import { useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useRef, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { Link, useLocation, useNavigate, useSearchParams } from 'react-router';
import {
  getGetCurrentUserQueryKey,
  getGetMyLoginsQueryKey,
  useGetMyLogins,
  useLinkMyLogin,
  useUnlinkMyLogin,
} from '../../api/generated/endpoints/me/me';
import type { ConnectedLoginDto } from '../../api/generated/model/connectedLoginDto';
import type { CurrentUserDto } from '../../api/generated/model/currentUserDto';
import type { ExternalProvider } from '../../api/generated/model/externalProvider';
import type { UnlinkLoginRequest } from '../../api/generated/model/unlinkLoginRequest';
import { apiUrl } from '../../api/http';
import { isApiError, isLegalAcceptanceRequired } from '../../api/problem';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { cx } from '../../ui/cx';
import { Modal } from '../../ui/Modal/Modal';
import { Skeleton, SkeletonGroup } from '../../ui/Skeleton/Skeleton';
import { useToast } from '../../ui/Toast/toastContext';
import { PROVIDER_NAMES, PROVIDERS, toProvider } from '../auth/externalProviders';
import { PasswordInput } from '../auth/PasswordInput';
import { ProviderMark } from '../auth/ProviderMark';
import { isAdminUser } from '../auth/session';
import styles from './Account.module.css';

/** `?linkError=` values the connect round-trip can end with; anything else is ignored. */
const LINK_ERROR_KEYS = {
  'external-login-taken': 'account.security.logins.linkErrors.taken',
  'external-provider-linked': 'account.security.logins.linkErrors.providerLinked',
  'external-refused': 'account.security.logins.linkErrors.refused',
  'external-failed': 'account.security.logins.linkErrors.failed',
} as const;

type LinkOutcome = { kind: 'linked'; provider: ExternalProvider } | { kind: 'error'; key: (typeof LINK_ERROR_KEYS)[keyof typeof LINK_ERROR_KEYS] };

/** The outcome in the address bar. Both parameters are untrusted: only known values count. */
function readOutcome(params: URLSearchParams): LinkOutcome | null {
  const error = params.get('linkError');
  if (error !== null && Object.hasOwn(LINK_ERROR_KEYS, error)) {
    return { kind: 'error', key: LINK_ERROR_KEYS[error as keyof typeof LINK_ERROR_KEYS] };
  }
  const provider = toProvider(params.get('linked'));
  return provider ? { kind: 'linked', provider } : null;
}

/** Takes focus when it appears: the page has just loaded, so a live region alone may not be announced. */
function focusOnMount(node: HTMLParagraphElement | null) {
  node?.focus();
}

/**
 * How the round-trip to a provider ended (`?linked=` or `?linkError=`). The parameters are read once and then
 * removed from the address, so a reload does not repeat the message.
 */
export function LoginLinkResult() {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const [searchParams] = useSearchParams();
  const [outcome] = useState(() => readOutcome(searchParams));

  useEffect(() => {
    if (!searchParams.has('linked') && !searchParams.has('linkError')) return;
    const next = new URLSearchParams(searchParams);
    next.delete('linked');
    next.delete('linkError');
    const query = next.toString();
    // Keep the scroll position: the message was just brought into view.
    void navigate(`${pathname}${query ? `?${query}` : ''}`, { replace: true, preventScrollReset: true });
  }, [navigate, pathname, searchParams]);

  if (outcome === null) return null;
  return outcome.kind === 'linked' ? (
    <p ref={focusOnMount} tabIndex={-1} className={cx(styles.success, styles.result)} role="status" data-cy="account-logins-result">
      {t('account.security.logins.linked', { provider: PROVIDER_NAMES[outcome.provider] })}
    </p>
  ) : (
    <p ref={focusOnMount} tabIndex={-1} className={cx(styles.formError, styles.result)} role="alert" data-cy="account-logins-result">
      {t(outcome.key)}
    </p>
  );
}

type LoginAction = 'connect' | 'disconnect';

/** Message for a failed connect or disconnect. Branches on the status and the Problem Details `code`, never on `title`. */
function describeFailure(t: TFunction, failure: unknown, action: LoginAction, provider: string): string {
  if (!isApiError(failure)) return t('account.security.logins.errors.generic');
  if (failure.kind === 'network') return t('errors.network');
  if (failure.kind === 'wrong-password' || failure.problem.code === 'wrong-password') return t('account.security.logins.errors.wrongPassword');
  if (failure.kind === 'locked-out' || failure.status === 429) return t('account.security.logins.errors.lockedOut');
  if (failure.status === 404) {
    return t(action === 'connect' ? 'account.security.logins.errors.unavailable' : 'account.security.logins.errors.notConnected', { provider });
  }
  switch (failure.problem.code) {
    case 'reauthentication-required':
      return t('account.security.logins.errors.reauth');
    case 'external-login-not-allowed-for-role':
      return t('account.security.logins.adminNote');
    case 'email-not-confirmed':
      return t('account.security.logins.confirmEmailNote');
    case 'external-provider-linked':
      return t('account.security.logins.linkErrors.providerLinked');
    case 'last-sign-in-method':
      return t('account.security.logins.onlyMethod');
    default:
      return t('account.security.logins.errors.generic');
  }
}

interface LoginDialogProps {
  action: LoginAction;
  provider: ExternalProvider;
  hasPassword: boolean;
  open: boolean;
  onClose: () => void;
}

/**
 * Confirms a connect or a disconnect, with the password when the account has one. It stays mounted after closing,
 * so the native dialog can give focus back; a new `key` gives the next opening a clean state.
 */
function LoginDialog({ action, provider, hasPassword, open, onClose }: LoginDialogProps) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const toast = useToast();
  const queryClient = useQueryClient();
  const link = useLinkMyLogin();
  const unlink = useUnlinkMyLogin();
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [passwordError, setPasswordError] = useState<string | null>(null);
  // Stays true after a successful connect until the browser has left the page.
  const [busy, setBusy] = useState(false);
  const submitted = useRef(false);
  const passwordRef = useRef<HTMLInputElement>(null);
  const cancelRef = useRef<HTMLButtonElement>(null);
  const name = PROVIDER_NAMES[provider];

  const settle = useCallback(() => {
    submitted.current = false;
    setBusy(false);
  }, []);

  // Coming back with the browser's Back button restores the page as it was left: make the dialog usable again.
  useEffect(() => {
    const onShow = (event: PageTransitionEvent) => {
      if (event.persisted) settle();
    };
    window.addEventListener('pageshow', onShow);
    return () => {
      window.removeEventListener('pageshow', onShow);
    };
  }, [settle]);

  const refresh = () =>
    Promise.all([
      queryClient.invalidateQueries({ queryKey: getGetMyLoginsQueryKey() }),
      queryClient.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() }),
    ]);

  const fail = (failure: unknown) => {
    settle();
    // The re-accept dialog takes over (the query client refetches /me).
    if (isLegalAcceptanceRequired(failure)) {
      onClose();
      return;
    }
    const message = describeFailure(t, failure, action, name);
    if (hasPassword && isApiError(failure) && (failure.kind === 'wrong-password' || failure.problem.code === 'wrong-password' || failure.kind === 'validation')) {
      setPasswordError(message);
      passwordRef.current?.focus();
      return;
    }
    setError(message);
    // These say the list on screen is out of date.
    if (isApiError(failure) && (failure.status === 404 || failure.status === 409)) void refresh();
  };

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    if (submitted.current || (hasPassword && password === '')) return;
    submitted.current = true;
    setBusy(true);
    setError(null);
    setPasswordError(null);
    if (action === 'connect') {
      link.mutate(
        { provider, data: { password: hasPassword ? password : null, lang } },
        {
          onSuccess: ({ startUrl }) => {
            // A full navigation, never a fetch: the API answers with a redirect to the provider.
            window.location.assign(apiUrl(startUrl));
          },
          onError: fail,
        },
      );
      return;
    }
    unlink.mutate(
      // Without a password the body is `{}`; the generated type marks the nullable field as required.
      { provider, data: (hasPassword ? { password } : {}) as UnlinkLoginRequest },
      {
        onSuccess: () => {
          void refresh().then(() => {
            toast.show({ message: t('account.security.logins.disconnected', { provider: name }), tone: 'success', 'data-cy': 'account-logins-toast' });
            onClose();
          });
        },
        onError: fail,
      },
    );
  };

  const close = () => {
    if (!busy) onClose();
  };

  return (
    <Modal
      open={open}
      onClose={close}
      title={t(action === 'connect' ? 'account.security.logins.connectTitle' : 'account.security.logins.disconnectTitle', { provider: name })}
      description={t(action === 'connect' ? 'account.security.logins.connectBody' : 'account.security.logins.disconnectBody', { provider: name })}
      initialFocusRef={action === 'connect' && hasPassword ? passwordRef : cancelRef}
      showCloseButton={false}
      data-cy="account-logins-dialog"
    >
      <form className={styles.dialogForm} onSubmit={submit} noValidate>
        {hasPassword ? (
          <PasswordInput
            ref={passwordRef}
            label={t('account.security.logins.passwordLabel')}
            hint={t('account.security.logins.passwordHint')}
            value={password}
            onChange={(event) => {
              setPassword(event.target.value);
            }}
            autoComplete="current-password"
            required
            {...(passwordError ? { error: passwordError } : {})}
            data-cy="account-logins-dialog-password"
          />
        ) : null}
        {error ? (
          <p className={styles.formError} role="alert" data-cy="account-logins-dialog-error">
            {error}
          </p>
        ) : null}
        <div className={styles.actions}>
          <Button
            type="submit"
            variant={action === 'connect' ? 'primary' : 'danger'}
            size="lg"
            loading={busy}
            disabled={hasPassword && password === ''}
            data-cy="account-logins-dialog-confirm"
          >
            {t(action === 'connect' ? 'account.security.logins.connect' : 'account.security.logins.disconnect')}
          </Button>
          <Button ref={cancelRef} variant="ghost" size="lg" onClick={close} aria-disabled={busy} data-cy="account-logins-dialog-cancel">
            {t('account.security.logins.cancel')}
          </Button>
        </div>
      </form>
    </Modal>
  );
}

interface MethodRowProps {
  method: ConnectedLoginDto;
  onAction: (action: LoginAction, provider: ExternalProvider) => void;
}

function MethodRow({ method, onAction }: MethodRowProps) {
  const { t } = useTranslation();
  const { provider, linked, canLink, canUnlink } = method;
  const name = PROVIDER_NAMES[provider];
  const cy = `account-logins-${provider}`;
  const reasonId = `${cy}-reason`;
  const onlyMethod = linked && !canUnlink;

  return (
    <li className={styles.method} data-cy={cy}>
      <ProviderMark provider={provider} />
      <span className={styles.methodText}>
        <span className={styles.methodName}>{name}</span>
        <span className={cx(styles.methodState, linked && styles.methodOn)} data-cy={`${cy}-state`}>
          {t(linked ? 'account.security.logins.connected' : 'account.security.logins.notConnected')}
        </span>
      </span>
      {linked ? (
        <Button
          variant="outline"
          size="sm"
          disabled={onlyMethod}
          aria-label={t('account.security.logins.disconnectLabel', { provider: name })}
          aria-describedby={onlyMethod ? reasonId : undefined}
          onClick={() => {
            onAction('disconnect', provider);
          }}
          data-cy={`${cy}-disconnect`}
        >
          {t('account.security.logins.disconnect')}
        </Button>
      ) : canLink ? (
        <Button
          variant="outline"
          size="sm"
          aria-label={t('account.security.logins.connectLabel', { provider: name })}
          onClick={() => {
            onAction('connect', provider);
          }}
          data-cy={`${cy}-connect`}
        >
          {t('account.security.logins.connect')}
        </Button>
      ) : null}
      {onlyMethod ? (
        <p id={reasonId} className={styles.methodNote}>
          {t('account.security.logins.onlyMethod')}
        </p>
      ) : null}
    </li>
  );
}

/** Security tab: the password and the provider accounts that can sign in to this account. */
export function ConnectedLoginsSection({ user }: { user: CurrentUserDto }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  const query = useGetMyLogins();
  const [dialog, setDialog] = useState<{ action: LoginAction; provider: ExternalProvider; open: boolean; opening: number } | null>(null);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const logins = query.data;
  const methods = logins
    ? PROVIDERS.flatMap((provider) => logins.methods.filter((method) => method.provider === provider))
    : [];
  const offersConnect = methods.some((method) => !method.linked);
  const note = !offersConnect
    ? null
    : isAdminUser(user)
      ? t('account.security.logins.adminNote')
      : user.emailConfirmed
        ? null
        : t('account.security.logins.confirmEmailNote');

  const openDialog = useCallback((action: LoginAction, provider: ExternalProvider) => {
    setDialog((previous) => ({ action, provider, open: true, opening: (previous?.opening ?? 0) + 1 }));
  }, []);

  const close = () => {
    setDialog((previous) => (previous ? { ...previous, open: false } : previous));
    // The button that opened the dialog may be gone (Disconnect turned into Connect).
    window.requestAnimationFrame(() => {
      if (document.activeElement === document.body) headingRef.current?.focus();
    });
  };

  return (
    <section className={styles.card} aria-labelledby="account-logins-title" data-cy="account-logins">
      <h2 ref={headingRef} tabIndex={-1} id="account-logins-title" className={styles.h2}>
        {t('account.security.logins.title')}
      </h2>
      <p className={styles.muted}>{t('account.security.logins.lead')}</p>

      {logins ? (
        <>
          {note ? (
            <p className={styles.note} data-cy="account-logins-note">
              {note}
            </p>
          ) : null}
          <ul className={styles.methods}>
            <li className={styles.method} data-cy="account-logins-password">
              <span className={styles.methodText}>
                <span className={styles.methodName}>{t('account.security.logins.password')}</span>
                <span className={cx(styles.methodState, logins.hasPassword && styles.methodOn)}>
                  {t(logins.hasPassword ? 'account.security.logins.passwordSet' : 'account.security.logins.passwordNotSet')}
                </span>
              </span>
              {logins.hasPassword ? null : (
                <p className={styles.methodNote}>
                  {t('account.security.logins.passwordNotSetHint')}{' '}
                  <Link
                    to={paths.forgotPassword(lang)}
                    state={{ email: user.email }}
                    className={styles.methodLink}
                    data-cy="account-logins-set-password"
                  >
                    {t('account.security.logins.setPassword')}
                  </Link>
                </p>
              )}
            </li>
            {methods.map((method) => (
              <MethodRow key={method.provider} method={method} onAction={openDialog} />
            ))}
          </ul>
          {dialog ? (
            <LoginDialog
              key={dialog.opening}
              action={dialog.action}
              provider={dialog.provider}
              open={dialog.open}
              hasPassword={logins.hasPassword}
              onClose={close}
            />
          ) : null}
        </>
      ) : query.isError ? (
        <>
          <p className={styles.formError} role="alert" data-cy="account-logins-error">
            {t('account.security.logins.loadError')}
          </p>
          <div className={styles.actions}>
            <Button
              variant="outline"
              size="md"
              loading={query.isFetching}
              onClick={() => {
                void query.refetch();
              }}
              data-cy="account-logins-retry"
            >
              {t('account.security.logins.retry')}
            </Button>
          </div>
        </>
      ) : (
        <SkeletonGroup label={t('common.loading')} className={styles.skeleton} data-cy="account-logins-loading">
          <Skeleton shape="block" />
        </SkeletonGroup>
      )}
    </section>
  );
}
