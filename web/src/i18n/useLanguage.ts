import { useParams } from 'react-router';
import { currentLanguage } from './i18n';
import { isLanguage, type Language } from './languages';

/** The language from the route prefix (/:lang/...), else the active i18n language. */
export function useLanguage(): Language {
  const { lang } = useParams();
  return isLanguage(lang) ? lang : currentLanguage();
}
