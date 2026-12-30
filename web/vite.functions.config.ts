import react from '@vitejs/plugin-react';
import { blogContent } from './scripts/blogContent.ts';
import { i18nBundles } from './scripts/i18nBundles.ts';
import { defineConfig } from 'vite';

// Bundles the Cloudflare Pages Functions code (src/edge) into one self-contained module, functions-dist/edge.mjs, which the
// thin files in functions/** import. The Functions render the app's own components, so the bundle goes through Vite (CSS
// Modules class names, JSON imports and `import.meta.env` work as in the app) and not through wrangler's esbuild alone.
// scripts/prerender.ts runs this build (it needs the client manifest for `__PAGE_ASSETS__`).
export default defineConfig({
  plugins: [react(), blogContent(), i18nBundles()],
  publicDir: false,
  // The Workers runtime: `react-dom/server` resolves to its web-streams build, no Node built-ins are needed.
  resolve: { conditions: ['workerd', 'worker', 'browser'] },
  ssr: { target: 'webworker', noExternal: true },
  build: {
    ssr: 'src/edge/entry.ts',
    outDir: 'functions-dist',
    emptyOutDir: true,
    target: 'es2023',
    sourcemap: false,
    minify: true,
    manifest: false,
    // A server build is one chunk: lazy route modules and the language bundles are inlined, as Functions load nothing at run time.
    rolldownOptions: { output: { entryFileNames: 'edge.mjs', format: 'es' } },
  },
});
