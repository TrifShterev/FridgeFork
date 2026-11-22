import { createPortal } from 'react-dom';
import { serializeJsonLd } from './serializeJsonLd';

/**
 * Renders one JSON-LD block (an object or an array of objects). The children are the escaped string, never raw HTML.
 * In the browser it is portalled into `<head>` (where structured data belongs, and where the prerender writes it);
 * on the server it renders in place and the prerender moves it into the head.
 */
export function JsonLd({ data }: { data: unknown }) {
  const script = <script type="application/ld+json">{serializeJsonLd(data)}</script>;
  return typeof document === 'undefined' ? script : createPortal(script, document.head);
}
