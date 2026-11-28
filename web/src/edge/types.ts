// Types of the Cloudflare Pages Functions. No imports: the Function wrappers in web/functions use them under tsconfig.node.json.

/** The static assets of the Pages project. Requests made through it never run a Function. */
export interface AssetsBinding {
  fetch(input: string): Promise<Response>;
}

export interface EdgeEnv {
  /** Origin of the API (no path), e.g. https://api.fridgefork.com. Unset: every page answers with the SPA shell. */
  API_ORIGIN?: string;
  ASSETS: AssetsBinding;
}

/** The part of the Pages Function context the handlers use. */
export interface EdgeContext {
  request: Request;
  env: EdgeEnv;
  next(): Promise<Response>;
  waitUntil(promise: Promise<unknown>): void;
}

export type EdgeHandler = (context: EdgeContext) => Promise<Response>;

export interface EdgeHandlers {
  root: EdgeHandler;
  recipe: EdgeHandler;
  cuisineHub: EdgeHandler;
  courseHub: EdgeHandler;
  sitemapIndex: EdgeHandler;
  sitemapFile: EdgeHandler;
  appRoute: EdgeHandler;
}
