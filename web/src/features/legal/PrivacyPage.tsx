import { useTranslation } from 'react-i18next';
import { BLOG_ARTICLE } from '../../blog/articles';
import { BlogLink } from '../blog/BlogLink';
import { LegalDocument } from './LegalDocument';

const SECTION_IDS = [
  'controller',
  'data',
  'purposes',
  'processors',
  'company',
  'transfers',
  'retention',
  'rights',
  'storage',
  'children',
  'changes',
  'contact',
] as const;

/** Privacy Notice under the GDPR (draft text, needs legal review before launch). */
export function PrivacyPage() {
  const { t } = useTranslation();
  return (
    <LegalDocument
      doc="privacy"
      title={t('legal.privacy.title')}
      description={t('seo.privacy.description')}
      lead={t('legal.privacy.lead')}
      sections={SECTION_IDS.map((id) => ({
        id,
        title: t(`legal.privacy.sections.${id}.title`),
        body: t(`legal.privacy.sections.${id}.body`),
        ...(id === 'data' ? { extra: <BlogLink article={BLOG_ARTICLE.photoPrivacy} textKey="blogLinks.privacyPlain" data-cy="legal-privacy-blog-link" /> } : {}),
      }))}
    />
  );
}
