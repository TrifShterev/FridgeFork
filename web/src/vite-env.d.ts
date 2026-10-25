/// <reference types="vite/client" />

interface ImportMetaEnv {
  /** API origin for deployed builds, e.g. https://api.example.com. Empty in development. */
  readonly VITE_API_BASE_URL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
