import { useTranslation } from 'react-i18next';
import { StubPage } from './StubPage';

/** `/:lang/blog` (built later). */
export function BlogIndexStubPage() {
  const { t } = useTranslation();
  return <StubPage name="blog" title={t('stub.blogTitle')} />;
}

/** `/:lang/blog/:slug` (built later). */
export function BlogPostStubPage() {
  const { t } = useTranslation();
  return <StubPage name="blog-post" title={t('stub.postTitle')} />;
}
