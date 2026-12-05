import { useTranslation } from 'react-i18next';
import { safeHttpsUrl } from '../format';
import { ExternalLinkIcon } from '../Icon/icons';
import { VisuallyHidden } from '../VisuallyHidden/VisuallyHidden';
import styles from './SourceLink.module.css';

export interface SourceLinkProps {
  /** Untrusted URL from the API. Anything that is not an absolute https URL renders nothing. */
  href: string | null | undefined;
  /**
   * catalogue = curated imported recipe: a direct, followable link that names the source site
   * (gotvach.bg terms of use). web = user/AI-supplied URL: nofollow ugc. Defaults to the safe web variant.
   */
  kind?: 'catalogue' | 'web' | 'retailer';
  /** retailer only: the link text ("Open in K-Ruoka"). Without it the generic "Open the shop" text is used. */
  label?: string;
  /** retailer only: called when the link is followed (the basket marks the product as opened). */
  onOpen?: () => void;
  'data-cy'?: string;
}

/** Host of a validated https URL without a leading "www.". */
function siteName(url: string): string {
  return new URL(url).hostname.replace(/^www\./, '');
}

/** External link to a recipe's source. Only catalogue links may omit nofollow/ugc. */
export function SourceLink({ href, kind = 'web', label, onOpen, 'data-cy': dataCy }: SourceLinkProps) {
  const { t } = useTranslation();
  const url = safeHttpsUrl(href);
  if (url === null) return null;
  const isCatalogue = kind === 'catalogue';
  // Retailer links are admin-validated and user-initiated: no nofollow/ugc, but never an opener or referrer.
  const isRetailer = kind === 'retailer';
  return (
    <a
      className={styles.link}
      href={url}
      target="_blank"
      rel={isCatalogue || isRetailer ? 'noopener noreferrer' : 'noopener noreferrer nofollow ugc'}
      onClick={isRetailer ? onOpen : undefined}
      data-cy={dataCy}
    >
      {isRetailer ? (label ?? t('tags.openShop')) : isCatalogue ? t('tags.sourceSite', { site: siteName(url) }) : t('tags.source')}
      <ExternalLinkIcon />
      <VisuallyHidden>{t('tags.opensNewTab')}</VisuallyHidden>
    </a>
  );
}
