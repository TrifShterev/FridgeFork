import { apiUrl } from '../../api/http';
import { useGetExternalProviders, getStartExternalSignInUrl } from '../../api/generated/endpoints/auth/auth';
import { ExternalProvider } from '../../api/generated/model/externalProvider';
import { useLanguage } from '../../i18n/useLanguage';

/** Every provider the app knows, in the order every list and button row uses. */
export const PROVIDERS: readonly ExternalProvider[] = [ExternalProvider.google, ExternalProvider.facebook, ExternalProvider.apple];

/** Brand names: the same in every language. */
export const PROVIDER_NAMES: Record<ExternalProvider, string> = { google: 'Google', facebook: 'Facebook', apple: 'Apple' };

/** Narrows an untrusted value (an address-bar parameter) to a known provider. */
export function toProvider(value: string | null): ExternalProvider | null {
  return PROVIDERS.find((provider) => provider === value) ?? null;
}

export type ProviderHrefs = Partial<Record<ExternalProvider, string>>;

/**
 * Where the provider buttons go, for the providers the API reports as configured (none when nothing is
 * keyed, so the buttons stay hidden). They are plain browser navigations to the API, never fetch calls:
 * the provider answers with redirects. `next` is where to land after signing in.
 */
export function useProviderHrefs(next?: string): ProviderHrefs {
  const lang = useLanguage();
  const query = useGetExternalProviders({ query: { staleTime: 5 * 60_000 } });
  const enabled = query.data?.providers ?? [];
  const hrefs: ProviderHrefs = {};
  for (const provider of PROVIDERS) {
    if (enabled.includes(provider)) {
      hrefs[provider] = apiUrl(getStartExternalSignInUrl(provider, { lang, ...(next ? { next } : {}) }));
    }
  }
  return hrefs;
}
