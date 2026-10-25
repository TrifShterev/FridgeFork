import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';

// The API runs on :5180 in development. Proxying keeps the refresh cookie same-origin.
const apiTarget = process.env.FRIDGEFORK_API_URL ?? 'http://localhost:5180';

const proxy = {
  '/api': { target: apiTarget },
  '/health': { target: apiTarget },
};

export default defineConfig({
  plugins: [react()],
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
  },
});
