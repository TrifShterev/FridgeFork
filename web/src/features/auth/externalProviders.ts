import { apiUrl } from '../../api/http';
import { useGetExternalProviders, getStartExternalSignInUrl } from '../../api/generated/endpoints/auth/auth';
import { ExternalProvider } from '../../api/generated/model/externalProvider';
import { useLanguage } from '../../i18n/useLanguage';

export interface ProviderHrefs {
  google?: string;
  facebook?: string;
}

/**
 * Where the Google and Facebook buttons go, for the providers the API reports as configured (none
 * when nothing is keyed, so the buttons stay hidden). They are plain browser navigations to the API,
 * never fetch calls: the provider answers with redirects. `next` is where to land after signing in.
 */
export function useProviderHrefs(next?: string): ProviderHrefs {
  const lang = useLanguage();
  const query = useGetExternalProviders({ query: { staleTime: 5 * 60_000 } });
  const providers = query.data?.providers ?? [];
  const href = (provider: ExternalProvider) => apiUrl(getStartExternalSignInUrl(provider, { lang, ...(next ? { next } : {}) }));
  return {
    ...(providers.includes(ExternalProvider.google) ? { google: href(ExternalProvider.google) } : {}),
    ...(providers.includes(ExternalProvider.facebook) ? { facebook: href(ExternalProvider.facebook) } : {}),
  };
}
