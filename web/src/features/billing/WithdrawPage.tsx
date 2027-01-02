import type { TFunction } from 'i18next';
import { useCallback, useState, type SubmitEventHandler } from 'react';
import { useTranslation } from 'react-i18next';
import { useSubmitPublicWithdrawal } from '../../api/generated/endpoints/billing/billing';
import type { PublicWithdrawalAck } from '../../api/generated/model/publicWithdrawalAck';
import { isApiError } from '../../api/problem';
import { useLanguage } from '../../i18n/useLanguage';
import { SeoHead } from '../../seo/SeoHead';
import { Button } from '../../ui/Button/Button';
import { formatDateTime } from '../../ui/format';
import { Input } from '../../ui/Input/Input';
import authStyles from '../auth/Auth.module.css';
import { TurnstileWidget } from '../auth/TurnstileWidget';
import styles from './Billing.module.css';

const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

function failureMessage(t: TFunction, failure: unknown): string {
  if (isApiError(failure)) {
    if (failure.kind === 'network') return t('errors.network');
    if (failure.kind === 'turnstile-failed') return t('auth.errors.turnstileFailed');
    if (failure.problem.code === 'billing-busy') return t('billing.errors.billing-busy');
    if (failure.status === 429) return t('billing.errors.rateLimited');
    if (failure.kind === 'validation') return t('billing.errors.validation');
  }
  return t('billing.errors.generic');
}

/**
 * The public online withdrawal form (EU withdrawal function): name, e-mail, the contract reference from the
 * confirmation e-mail and a Turnstile check. The answer is always an acknowledgement with a reference and the time.
 */
export function WithdrawPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const send = useSubmitPublicWithdrawal();
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [contractRef, setContractRef] = useState('');
  const [token, setToken] = useState<string | null>(null);
  const [reset, setReset] = useState(0);
  const [errors, setErrors] = useState<{ name?: string; email?: string; contractRef?: string }>({});
  const [formError, setFormError] = useState<string | null>(null);
  const [ack, setAck] = useState<PublicWithdrawalAck | null>(null);
  const onToken = useCallback((value: string | null) => {
    setToken(value);
  }, []);

  const submit: SubmitEventHandler<HTMLFormElement> = (event) => {
    event.preventDefault();
    const next: typeof errors = {};
    if (name.trim() === '') next.name = t('billing.publicWithdraw.errors.name');
    if (!EMAIL.test(email.trim())) next.email = t('billing.publicWithdraw.errors.email');
    if (contractRef.trim() === '') next.contractRef = t('billing.publicWithdraw.errors.contractRef');
    setErrors(next);
    setFormError(null);
    if (Object.keys(next).length > 0) return;
    if (token === null) {
      setFormError(t('auth.errors.turnstilePending'));
      return;
    }
    send.mutate(
      { data: { name: name.trim(), email: email.trim(), contractRef: contractRef.trim(), turnstileToken: token } },
      {
        onSuccess: setAck,
        onError: (failure) => {
          setFormError(failureMessage(t, failure));
          // A Turnstile token is single-use.
          setReset((value) => value + 1);
        },
      },
    );
  };

  return (
    <article className={styles.page} aria-labelledby="billing-withdraw-page-title" data-cy="billing-withdraw-page">
      <SeoHead title={t('seo.withdraw.title')} description={t('seo.withdraw.description')} path="/withdraw" language={lang} basicGraph />
      <h1 id="billing-withdraw-page-title" className={styles.title} data-cy="billing-withdraw-page-title">
        {t('billing.publicWithdraw.title')}
      </h1>
      <p className={styles.lead}>{t('billing.publicWithdraw.lead')}</p>

      {ack ? (
        <section className={styles.card} role="status" data-cy="billing-withdraw-ack">
          <p className={styles.success}>{t('billing.publicWithdraw.ackText')}</p>
          <dl className={styles.receipt}>
            <dt>{t('billing.publicWithdraw.reference')}</dt>
            <dd data-cy="billing-withdraw-ack-reference">{ack.reference}</dd>
            <dt>{t('billing.withdraw.receivedAt')}</dt>
            <dd data-cy="billing-withdraw-ack-received-at">{formatDateTime(lang, ack.receivedAt)}</dd>
          </dl>
          <p className={styles.small}>{t('billing.publicWithdraw.ackNote')}</p>
        </section>
      ) : (
        <form className={styles.card} onSubmit={submit} noValidate data-cy="billing-withdraw-form">
          <Input
            label={t('billing.publicWithdraw.name')}
            value={name}
            onChange={(event) => {
              setName(event.target.value);
            }}
            autoComplete="name"
            maxLength={200}
            required
            {...(errors.name ? { error: errors.name } : {})}
            data-cy="billing-withdraw-name"
          />
          <Input
            label={t('billing.publicWithdraw.email')}
            type="email"
            value={email}
            onChange={(event) => {
              setEmail(event.target.value);
            }}
            autoComplete="email"
            maxLength={256}
            required
            {...(errors.email ? { error: errors.email } : {})}
            data-cy="billing-withdraw-email"
          />
          <Input
            label={t('billing.publicWithdraw.contractRef')}
            value={contractRef}
            onChange={(event) => {
              setContractRef(event.target.value);
            }}
            autoComplete="off"
            maxLength={64}
            required
            hint={t('billing.publicWithdraw.contractRefHint')}
            {...(errors.contractRef ? { error: errors.contractRef } : {})}
            data-cy="billing-withdraw-contract-ref"
          />
          <div className={authStyles.turnstile}>
            <TurnstileWidget onToken={onToken} resetKey={reset} />
          </div>
          {formError ? (
            <p className={styles.error} role="alert" data-cy="billing-withdraw-form-error">
              {formError}
            </p>
          ) : null}
          <div className={styles.actions}>
            <Button type="submit" variant="danger" size="lg" loading={send.isPending} data-cy="billing-withdraw-submit">
              {t('billing.publicWithdraw.submit')}
            </Button>
          </div>
        </form>
      )}

      <section className={styles.card} aria-labelledby="billing-withdraw-model-title" data-cy="billing-withdraw-model">
        <h2 id="billing-withdraw-model-title" className={styles.h3}>
          {t('billing.publicWithdraw.modelTitle')}
        </h2>
        <p className={styles.modelForm}>{t('billing.publicWithdraw.modelText')}</p>
      </section>
    </article>
  );
}
