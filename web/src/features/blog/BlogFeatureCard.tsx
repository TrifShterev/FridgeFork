import { useTranslation } from 'react-i18next';
import { trackBlogCtaClick } from '../../analytics/events';
import { resolveBlogHref } from '../../blog/ctaHref';
import type { BlogCta } from '../../blog/types';
import type { Language } from '../../i18n/languages';
import { ButtonLink } from '../../ui/Button/ButtonLink';
import { Card } from '../../ui/Card/Card';
import { ArrowRightIcon } from '../../ui/Icon/icons';
import styles from './BlogFeatureCard.module.css';

export type FeatureCardVariant = 'inline' | 'aside' | 'end';

export interface BlogFeatureCardProps {
  cta: BlogCta;
  lang: Language;
  variant: FeatureCardVariant;
}

/**
 * The article's call to action as a card: at the spot of the link in the body (inline), in the side column (aside) and
 * after the FAQ (end). The link goes through `resolveBlogHref`, so before launch it points at the SnapMyFridge page.
 */
export function BlogFeatureCard({ cta, lang, variant }: BlogFeatureCardProps) {
  const { t } = useTranslation();
  return (
    <Card
      as="aside"
      tone={cta.feature === 'snapmyfridge' ? 'lavender' : 'blush'}
      compact={variant !== 'end'}
      className={`${styles.card} ${styles[variant] ?? ''}`}
      aria-label={t('blog.ctaEyebrow')}
      data-cy={`blog-cta-${variant}`}
      data-feature={cta.feature}
    >
      <p className={styles.eyebrow}>{t('blog.ctaEyebrow')}</p>
      <ButtonLink
        to={resolveBlogHref(cta.href, lang)}
        variant="primary"
        size={variant === 'end' ? 'lg' : 'md'}
        iconEnd={<ArrowRightIcon />}
        onClick={() => {
          trackBlogCtaClick(variant, cta.feature);
        }}
        data-cy={`blog-cta-${variant}-link`}
      >
        {cta.label}
      </ButtonLink>
    </Card>
  );
}
