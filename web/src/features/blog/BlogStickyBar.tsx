import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { trackBlogCtaClick } from '../../analytics/events';
import { resolveBlogHref } from '../../blog/ctaHref';
import type { BlogCta } from '../../blog/types';
import type { Language } from '../../i18n/languages';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { CloseIcon } from '../../ui/Icon/icons';
import { IconButton } from '../../ui/IconButton/IconButton';
import styles from './BlogStickyBar.module.css';

/** Share of the page the reader scrolls before the bar appears. */
const SHOW_AT = 0.5;

/**
 * The phone-only "Open in FridgeFork" bar: it appears after about half the article and can be dismissed. It renders nothing
 * on the server (and so in the prerendered HTML), and the stylesheet hides it from a tablet up, where the side column has the card.
 */
export function BlogStickyBar({ cta, lang }: { cta: BlogCta; lang: Language }) {
  const { t } = useTranslation();
  const [passed, setPassed] = useState(false);
  const [dismissed, setDismissed] = useState(false);

  useEffect(() => {
    const onScroll = (): void => {
      const room = document.documentElement.scrollHeight - window.innerHeight;
      setPassed(room > 0 && window.scrollY / room >= SHOW_AT);
    };
    onScroll();
    window.addEventListener('scroll', onScroll, { passive: true });
    return () => {
      window.removeEventListener('scroll', onScroll);
    };
  }, []);

  if (!passed || dismissed) return null;
  return (
    <div className={styles.bar} role="region" aria-label={t('blog.barOpen')} data-cy="blog-sticky-bar" data-feature={cta.feature}>
      <ButtonLink
        to={resolveBlogHref(cta.href, lang)}
        variant="primary"
        size="md"
        block
        onClick={() => {
          trackBlogCtaClick('sticky', cta.feature);
        }}
        data-cy="blog-sticky-bar-link"
      >
        {t('blog.barOpen')}
      </ButtonLink>
      <IconButton
        icon={<CloseIcon size={16} />}
        size="sm"
        round
        onClick={() => {
          setDismissed(true);
        }}
        aria-label={t('blog.barDismiss')}
        data-cy="blog-sticky-bar-dismiss"
      />
    </div>
  );
}
