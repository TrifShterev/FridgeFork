import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { paths } from '../../app/paths';
import { useLanguage } from '../../i18n/useLanguage';
import { Button } from '../../ui/Button/Button';
import { VisuallyHidden } from '../../ui/VisuallyHidden/VisuallyHidden';
import styles from './SnapCapture.module.css';

/** First-use notice: what is sent, to whom, that the photo is not kept. The user must accept before the first photo. */
export function SnapPrivacyNotice({ onAccept }: { onAccept: () => void }) {
  const { t } = useTranslation();
  const lang = useLanguage();
  return (
    <section className={styles.privacy} aria-labelledby="snap-privacy-title" data-cy="snap-privacy">
      <h3 id="snap-privacy-title" className={styles.privacyTitle} data-cy="snap-privacy-title">
        {t('snap.privacy.title')}
      </h3>
      <ul className={styles.privacyList}>
        <li data-cy="snap-privacy-sent">{t('snap.privacy.sent')}</li>
        <li data-cy="snap-privacy-kept">{t('snap.privacy.notKept')}</li>
        <li data-cy="snap-privacy-avoid">{t('snap.privacy.avoid')}</li>
      </ul>
      <p className={styles.privacyMore}>
        {/* A new tab keeps the photo flow (and the notice still waiting to be accepted) where it is. */}
        <Link to={paths.privacy(lang)} target="_blank" rel="noopener noreferrer" className={styles.link} data-cy="snap-privacy-link">
          {t('snap.privacy.link')}
          <VisuallyHidden> {t('tags.opensNewTab')}</VisuallyHidden>
        </Link>
      </p>
      <BlogLink article={BLOG_ARTICLE.photoPrivacy} textKey="blogLinks.snapPrivacy" data-cy="snap-privacy-blog-link" />
      <Button variant="dark" size="lg" onClick={onAccept} data-cy="snap-privacy-accept">
        {t('snap.privacy.accept')}
      </Button>
    </section>
  );
}
