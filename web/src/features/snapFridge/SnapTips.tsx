import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import type { ScanImageQuality } from '../../api/generated/model/scanImageQuality';
import styles from './SnapCapture.module.css';

/** Tells the user why the last photo did not work. `none` shows nothing extra. */
function qualityKey(
  quality: ScanImageQuality,
): 'snap.quality.blurry' | 'snap.quality.tooDark' | 'snap.quality.noFoodVisible' | 'snap.quality.partlyVisible' | null {
  switch (quality) {
    case 'blurry':
      return 'snap.quality.blurry';
    case 'tooDark':
      return 'snap.quality.tooDark';
    case 'noFoodVisible':
      return 'snap.quality.noFoodVisible';
    case 'partlyVisible':
      return 'snap.quality.partlyVisible';
    case 'none':
      return null;
  }
}

/** How to take a photo the scan can read. Shown before the first photo and again after a poor result. */
export function SnapTips({ quality = 'none' }: { quality?: ScanImageQuality }) {
  const { t } = useTranslation();
  const hint = qualityKey(quality);
  return (
    <section className={styles.tips} aria-labelledby="snap-tips-title" data-cy="snap-tips">
      <h3 id="snap-tips-title" className={styles.tipsTitle} data-cy="snap-tips-title">
        {t('snap.tips.title')}
      </h3>
      {hint ? (
        <p className={styles.tipsPoor} role="status" data-cy="snap-tips-poor">
          {t(hint)}
        </p>
      ) : null}
      <p className={styles.tipsBody} data-cy="snap-tips-body">
        {t('snap.tips.body')}
      </p>
      <BlogLink article={BLOG_ARTICLE.photoTips} textKey={hint ? 'blogLinks.snapBetter' : 'blogLinks.snapTipsFull'} data-cy="snap-tips-blog-link" />
    </section>
  );
}
