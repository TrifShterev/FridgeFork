import { useTranslation } from 'react-i18next';
import { safeHttpsUrl } from '../format';
import { ExternalLinkIcon } from '../Icon/icons';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './SourceLink.module.css';

export interface SourceLinkProps {
  /** Untrusted URL from the API. Anything that is not an absolute https URL renders nothing. */
  href: string | null | undefined;
  'data-cy'?: string;
}

/** External link to a web recipe's source, with the rel set required for user/AI-supplied links. */
export function SourceLink({ href, 'data-cy': dataCy }: SourceLinkProps) {
  const { t } = useTranslation();
  const url = safeHttpsUrl(href);
  if (url === null) return null;
  return (
    <a className={styles.link} href={url} target="_blank" rel="noopener noreferrer nofollow ugc" data-cy={dataCy}>
      {t('tags.source')}
      <ExternalLinkIcon />
      <VisuallyHidden>{t('tags.opensNewTab')}</VisuallyHidden>
    </a>
  );
}
