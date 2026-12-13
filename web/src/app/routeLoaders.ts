import { redirect, type LoaderFunctionArgs } from 'react-router';
import { activateRouteLanguage } from '../i18n/i18n';
import { detectBrowserLanguage, isLanguage } from '../i18n/languages';
import { paths } from './paths';

/** "/" → "/bg" | "/en" | "/fi" from the browser language (Bulgarian by default). */
export function rootRedirectLoader(): Response {
  // Later: a signed-in user's PreferredLanguage wins over the browser language.
  return redirect(paths.home(detectBrowserLanguage()));
}

/** "/:lang/admin" → the review queue. */
export function adminIndexLoader({ params }: LoaderFunctionArgs): Response {
  const segment = params.lang ?? '';
  return redirect(paths.adminReview(isLanguage(segment) ? segment : detectBrowserLanguage()));
}

/** "/:lang/company" → the company users list, keeping the query. */
export function companyIndexLoader({ params, request }: LoaderFunctionArgs): Response {
  const segment = params.lang ?? '';
  // The query stays (`?business=started` is where the Business checkout sends the company admin back to).
  const { search } = new URL(request.url);
  return redirect(`${paths.companyUsers(isLanguage(segment) ? segment : detectBrowserLanguage())}${search}`);
}

/**
 * Validates the /:lang prefix and activates that language before the shell renders,
 * so a page never flashes in the wrong language.
 * Unknown prefixes are treated as un-prefixed paths: /recipes/x → /{browser lang}/recipes/x.
 */
export async function languageLoader({ params, request }: LoaderFunctionArgs): Promise<null> {
  const segment = params.lang ?? '';
  const url = new URL(request.url);
  if (!isLanguage(segment)) {
    const lower = segment.toLowerCase();
    const rest = url.pathname.slice(segment.length + 1);
    const target = isLanguage(lower) ? `/${lower}${rest}` : `/${detectBrowserLanguage()}${url.pathname}`;
    // eslint-disable-next-line @typescript-eslint/only-throw-error -- React Router's redirect protocol throws a Response
    throw redirect(`${target}${url.search}${url.hash}`);
  }
  await activateRouteLanguage(segment);
  return null;
}
