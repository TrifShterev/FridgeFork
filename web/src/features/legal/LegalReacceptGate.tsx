import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { paths } from '../../app/paths';
import { getGetCurrentUserQueryKey, useAcceptLegalDocuments } from '../../api/generated/endpoints/me/me';
import type { ConsentKind } from '../../api/generated/model/consentKind';
import type { PendingLegalDto } from '../../api/generated/model/pendingLegalDto';
import { isApiError } from '../../api/problem';
import { currentLanguage } from '../../i18n/i18n';
import { Button } from '../../ui/Button/Button';
import { Checkbox } from '../../ui/Checkbox/Checkbox';
import { Modal } from '../../ui/Modal/Modal';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import { useCurrentUser, useSignOut } from '../auth/session';
import styles from './LegalReacceptGate.module.css';

const SELECTOR: Record<ConsentKind, string> = {
  terms: 'terms',
  conduct: 'conduct',
  contentLicence: 'content-licence',
  privacy: 'privacy',
};

const LINK_HASH: Record<ConsentKind, string> = { terms: '', conduct: '#conduct', contentLicence: '#content', privacy: '' };

function noop(): void {
  // The dialog is blocking: Escape and a backdrop click do nothing.
}

/**
 * Mounted once at the app root (outside the router, so it covers the main and the admin shell).
 * While GET /me reports `pendingLegal`, a blocking dialog asks the user to accept the changed documents.
 */
export function LegalReacceptGate() {
  const user = useCurrentUser();
  const pending = user?.pendingLegal ?? null;
  if (!pending) return null;
  return <ReacceptDialog key={`${pending.version}:${pending.documents.join(',')}`} pending={pending} />;
}

function ReacceptDialog({ pending }: { pending: PendingLegalDto }) {
  const { t, i18n } = useTranslation();
  const queryClient = useQueryClient();
  const signOut = useSignOut();
  const accept = useAcceptLegalDocuments();
  const [ticked, setTicked] = useState<ReadonlySet<ConsentKind>>(new Set());
  const [error, setError] = useState<string | null>(null);
  const lang = i18n.resolvedLanguage === 'bg' || i18n.resolvedLanguage === 'fi' || i18n.resolvedLanguage === 'en' ? i18n.resolvedLanguage : currentLanguage();
  const allTicked = pending.documents.every((kind) => ticked.has(kind));
  const refetchMe = () => queryClient.invalidateQueries({ queryKey: getGetCurrentUserQueryKey() });

  const onAccept = () => {
    setError(null);
    accept.mutate(
      { data: { version: pending.version, documents: pending.documents } },
      {
        onSuccess: () => {
          void refetchMe();
        },
        onError: (err) => {
          const code = isApiError(err) ? err.problem.code : undefined;
          if (code === 'legal-version-mismatch' || code === 'legal-documents-mismatch') {
            // /me was stale: reload it, which re-renders the dialog with the current documents.
            setError(t('legal.reaccept.stale'));
            void refetchMe();
          } else {
            setError(t('legal.reaccept.error'));
          }
        },
      },
    );
  };

  return (
    <Modal open onClose={noop} showCloseButton={false} title={t('legal.reaccept.title')} description={t('legal.reaccept.lead')} data-cy="legal-reaccept-dialog">
      <div className={styles.docs} role="group" aria-label={t('legal.reaccept.groupLabel')}>
        {pending.documents.map((kind) => (
          <div key={kind} className={styles.doc} data-cy={`legal-reaccept-doc-${SELECTOR[kind]}`}>
            <Checkbox
              checked={ticked.has(kind)}
              onChange={(checked) => {
                setTicked((prev) => {
                  const next = new Set(prev);
                  if (checked) next.add(kind);
                  else next.delete(kind);
                  return next;
                });
              }}
              label={t(`auth.signup.consents.${kind}`)}
              description={
                <>
                  <span className={styles.changed}>{t(`legal.reaccept.changes.${kind}`)}</span>{' '}
                  <a
                    href={`${kind === 'privacy' ? paths.privacy(lang) : paths.terms(lang)}${LINK_HASH[kind]}`}
                    target="_blank"
                    rel="noopener noreferrer"
                    className={styles.link}
                    data-cy={`legal-reaccept-link-${SELECTOR[kind]}`}
                  >
                    {t(`auth.signup.consentLinks.${kind}`)}
                    <VisuallyHidden> {t('auth.signup.consentLinks.newTab')}</VisuallyHidden>
                  </a>
                </>
              }
              data-cy={`legal-reaccept-check-${SELECTOR[kind]}`}
            />
          </div>
        ))}
      </div>
      {error ? (
        <p className={styles.error} role="alert" data-cy="legal-reaccept-error">
          {error}
        </p>
      ) : null}
      <div className={styles.actions}>
        <Button variant="primary" disabled={!allTicked} loading={accept.isPending} onClick={onAccept} data-cy="legal-reaccept-accept">
          {t('legal.reaccept.acceptButton')}
        </Button>
        <Button
          variant="outline"
          disabled={accept.isPending}
          onClick={() => {
            void signOut();
          }}
          data-cy="legal-reaccept-logout"
        >
          {t('legal.reaccept.logout')}
        </Button>
      </div>
    </Modal>
  );
}
