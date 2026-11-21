import { serializeJsonLd } from './serializeJsonLd';

/** Renders one JSON-LD block (an object or an array of objects). The children are the escaped string, never raw HTML. */
export function JsonLd({ data }: { data: unknown }) {
  return <script type="application/ld+json">{serializeJsonLd(data)}</script>;
}
