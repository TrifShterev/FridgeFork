import { useTranslation } from 'react-i18next';
import { LegalDocument } from './LegalDocument';

// `conduct` and `content` are link targets of the sign-up agreements (/terms#conduct, /terms#content).
const SECTION_IDS = ['about', 'account', 'use', 'conduct', 'content', 'ai', 'plans', 'business', 'cancellation', 'withdrawal', 'defects', 'company', 'liability', 'ending', 'changes', 'law'] as const;

/** Terms of Use (draft text, needs legal review before launch). */
export function TermsPage() {
  const { t } = useTranslation();
  return (
    <LegalDocument
      doc="terms"
      title={t('legal.terms.title')}
      description={t('seo.terms.description')}
      lead={t('legal.terms.lead')}
      sections={SECTION_IDS.map((id) => ({
        id,
        title: t(`legal.terms.sections.${id}.title`),
        body: t(`legal.terms.sections.${id}.body`),
      }))}
    />
  );
}
