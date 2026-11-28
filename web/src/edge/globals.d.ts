/** Page chunks' CSS and JS (and the UI strings chunks per language), worked out from the client build's manifest and baked into the Functions bundle (vite `define`). */
declare const __PAGE_ASSETS__: {
  recipe: { stylesheets: string[]; scripts: string[]; i18n?: Record<string, string[]> };
  hub: { stylesheets: string[]; scripts: string[]; i18n?: Record<string, string[]> };
};
