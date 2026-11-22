/** Page chunks' CSS and JS, worked out from the client build's manifest and baked into the Functions bundle (vite `define`). */
declare const __PAGE_ASSETS__: {
  recipe: { stylesheets: string[]; scripts: string[] };
  hub: { stylesheets: string[]; scripts: string[] };
};
