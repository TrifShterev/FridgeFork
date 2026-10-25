import 'i18next';
import type en from './en.json';

// Type-checks every t('...') key against en.json (bg/fi parity is checked by the lint script).
declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'translation';
    resources: {
      translation: typeof en;
    };
  }
}
