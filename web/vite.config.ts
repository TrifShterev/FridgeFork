import { readFile, writeFile } from 'node:fs/promises';
import { join } from 'node:path';
import { defineConfig, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import { blogContent } from './scripts/blogContent.ts';

// The API runs on :5180 in development. Proxying keeps the refresh cookie same-origin.
const apiTarget = process.env.FRIDGEFORK_API_URL ?? 'http://localhost:5180';

const proxy = {
  '/api': { target: apiTarget },
  '/health': { target: apiTarget },
};

/** Reduces a configured URL to its origin (CSP sources are origins). Empty stays empty. */
function toOrigin(name: string, value: string | undefined): string {
  const trimmed = (value ?? '').trim();
  if (trimmed === '') return '';
  let url: URL;
  try {
    url = new URL(trimmed);
  } catch {
    throw new Error(`${name} must be an absolute URL, got "${trimmed}"`);
  }
  if (url.protocol !== 'https:' && url.hostname !== 'localhost') {
    throw new Error(`${name} must use https (got "${trimmed}")`);
  }
  return url.origin;
}

/**
 * Fills the CSP placeholders in dist/_headers from build-time config, so the API and image origins are
 * never hard-coded: VITE_API_BASE_URL -> %API_ORIGIN%, VITE_IMG_ORIGIN -> %IMG_ORIGIN%.
 */
function securityHeaders(): Plugin {
  let outDir = 'dist';
  let root = process.cwd();
  let api = '';
  let ssr = false;
  let img = '';
  return {
    name: 'fridgefork-security-headers',
    apply: 'build',
    configResolved(config) {
      ssr = Boolean(config.build.ssr);
      outDir = config.build.outDir;
      root = config.root;
      api = toOrigin('VITE_API_BASE_URL', config.env.VITE_API_BASE_URL as string | undefined);
      img = toOrigin('VITE_IMG_ORIGIN', config.env.VITE_IMG_ORIGIN as string | undefined);
    },
    async closeBundle() {
      // The prerender's SSR build writes no _headers.
      if (ssr) return;
      const file = join(root, outDir, '_headers');
      const template = await readFile(file, 'utf8');
      const filled = template
        .replace(/ %API_ORIGIN%/g, api === '' ? '' : ` ${api}`)
        .replace(/ %IMG_ORIGIN%/g, img === '' ? '' : ` ${img}`);
      await writeFile(file, filled);
    },
  };
}

/**
 * Vendor chunks for the client build, so the entry and the landing/recipe chunks stay small and the libraries cache across
 * deploys. The Markdown stack is only reached from the blog article, so it loads with that page and nowhere else.
 */
const MARKDOWN_PACKAGES = [
  'react-markdown', 'remark-[^/\\\\]+', 'rehype-[^/\\\\]+', 'micromark[^/\\\\]*', 'mdast-[^/\\\\]+', 'hast-[^/\\\\]+', 'unified', 'unist-[^/\\\\]+',
  'vfile[^/\\\\]*', 'decode-named-character-reference', 'character-entities[^/\\\\]*', 'character-reference-invalid', 'is-decimal',
  'is-hexadecimal', 'is-alphanumerical', 'is-alphabetical', 'is-plain-obj', 'property-information', 'space-separated-tokens',
  'comma-separated-tokens', 'trim-lines', 'trough', 'bail', 'devlop', 'ccount', 'escape-string-regexp', 'markdown-table', 'longest-streak',
  'zwitch', 'html-url-attributes', 'style-to-[^/\\\\]+', 'inline-style-parser', 'parse-entities', 'stringify-entities', 'estree-util-[^/\\\\]+', 'extend',
];
const vendorGroups = [
  { name: 'react', test: /node_modules[\\/](?:react|react-dom|scheduler)[\\/]/, priority: 50 },
  { name: 'router', test: /node_modules[\\/]react-router[\\/]/, priority: 40 },
  { name: 'query', test: /node_modules[\\/]@tanstack[\\/]/, priority: 40 },
  { name: 'i18n', test: /node_modules[\\/](?:i18next|react-i18next|html-parse-stringify|void-elements)[\\/]/, priority: 40 },
  { name: 'markdown', test: new RegExp(`node_modules[\\\\/](?:${MARKDOWN_PACKAGES.join('|')})[\\\\/]`), priority: 40 },
  { name: 'qrcode', test: /node_modules[\\/](?:qrcode|dijkstrajs|pngjs)[\\/]/, priority: 40 },
];

export default defineConfig(({ isSsrBuild }) => ({
  plugins: [react(), blogContent(), securityHeaders()],
  server: {
    port: 5173,
    strictPort: true,
    proxy,
  },
  preview: {
    port: 4173,
    strictPort: true,
    proxy,
  },
  build: {
    target: 'es2023',
    sourcemap: true,
    // The prerender reads the manifest to find each page chunk's CSS and removes it from dist afterwards.
    manifest: true,
    // The prerender's SSR build keeps rolldown's own chunking; the browser build gets the vendor groups above.
    rolldownOptions: isSsrBuild ? {} : { output: { codeSplitting: { groups: vendorGroups } } },
  },
}));
