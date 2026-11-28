/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** API origin for deployed builds, e.g. https://api.example.com. Empty in development. */
  readonly VITE_API_BASE_URL?: string;
  /** Cloudflare Turnstile site key (public). Empty: no widget is rendered (development). */
  readonly VITE_TURNSTILE_SITE_KEY?: string;
  /** Photo/CDN origin (e.g. https://img.example.com), used only to build the CSP in public/_headers. */
  readonly VITE_IMG_ORIGIN?: string;
  /** Public site origin (no trailing slash) for canonical, hreflang, Open Graph and JSON-LD URLs, e.g. https://fridgefork.com. */
  readonly VITE_SITE_ORIGIN?: string;
  /** The string true lets search engines index the site. Anything else (default) renders noindex on every page (pre-launch). */
  readonly VITE_SEO_INDEXABLE?: string;
  /** GA4 measurement id (G-XXXXXXXXXX). Empty or unset: analytics is a no-op everywhere (dev, E2E, staging). */
  readonly VITE_GA_MEASUREMENT_ID?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
