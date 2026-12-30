// @ts-check
import js from '@eslint/js';
import globals from 'globals';
import tseslint from 'typescript-eslint';
import react from 'eslint-plugin-react';
import reactHooks from 'eslint-plugin-react-hooks';
import reactRefresh from 'eslint-plugin-react-refresh';

const fetchMessage =
  'Call the API only through the Orval-generated hooks. src/api/http.ts is the single place that calls fetch.';
const storageMessage = 'Use the try/catch wrappers in src/lib/storage.ts instead of touching Web Storage directly.';

export default tseslint.config(
  {
    // Generated client and Cypress (owned by qa-test) are not linted with the app rules.
    ignores: ['dist/**', 'functions-dist/**', '**/.wrangler/**', 'src/api/generated/**', 'cypress/**', 'cypress.config.ts', 'lighthouserc.cjs', 'node_modules/**'],
  },
  js.configs.recommended,
  ...tseslint.configs.strictTypeChecked,
  ...tseslint.configs.stylisticTypeChecked,
  {
    languageOptions: {
      parserOptions: {
        project: ['./tsconfig.json', './tsconfig.node.json'],
        tsconfigRootDir: import.meta.dirname,
      },
    },
  },
  {
    files: ['src/**/*.{ts,tsx}'],
    ...react.configs.flat.recommended,
    ...react.configs.flat['jsx-runtime'],
    languageOptions: {
      ...react.configs.flat.recommended.languageOptions,
      globals: globals.browser,
    },
    settings: { react: { version: 'detect' } },
    plugins: {
      react,
      'react-hooks': reactHooks,
      'react-refresh': reactRefresh,
    },
    rules: {
      ...react.configs.flat.recommended.rules,
      ...react.configs.flat['jsx-runtime'].rules,
      ...reactHooks.configs.recommended.rules,
      'react-refresh/only-export-components': ['error', { allowConstantExport: true }],
      // Untrusted text is always rendered as plain text.
      'react/no-danger': 'error',
      'react/no-danger-with-children': 'error',
      // No inline styles: use CSS Modules and design tokens.
      'react/forbid-dom-props': ['error', { forbid: ['style'] }],
      'react/forbid-component-props': ['error', { forbid: ['style'] }],
      'react/jsx-no-target-blank': ['error', { allowReferrer: false, enforceDynamicLinks: 'always' }],
      'react/prop-types': 'off',
      'react/button-has-type': 'error',
      'react/jsx-no-useless-fragment': 'error',
      'react/no-array-index-key': 'error',
      'no-restricted-globals': [
        'error',
        { name: 'fetch', message: fetchMessage },
        { name: 'localStorage', message: storageMessage },
        { name: 'sessionStorage', message: storageMessage },
      ],
      'no-restricted-properties': [
        'error',
        { object: 'window', property: 'fetch', message: fetchMessage },
        { object: 'globalThis', property: 'fetch', message: fetchMessage },
        { object: 'window', property: 'localStorage', message: storageMessage },
        { object: 'window', property: 'sessionStorage', message: storageMessage },
      ],
      'no-restricted-imports': [
        'error',
        {
          paths: [
            { name: 'axios', message: fetchMessage },
            { name: 'react-router-dom', message: 'Import from react-router (v7).' },
          ],
          patterns: [
            {
              group: ['**/api/generated/**/index', '**/api/generated/*/index'],
              message: 'Import generated endpoints directly, not through barrel files.',
            },
          ],
        },
      ],
      '@typescript-eslint/no-explicit-any': 'error',
      '@typescript-eslint/consistent-type-imports': 'error',
      '@typescript-eslint/restrict-template-expressions': ['error', { allowNumber: true }],
    },
  },
  {
    files: ['src/api/http.ts'],
    rules: { 'no-restricted-globals': 'off' },
  },
  {
    // The edge Functions run on Cloudflare, not in the browser: they make their own anonymous GET calls to the API
    // (the Orval mutator needs the in-memory token and `window`). Nothing else in src/edge may call fetch.
    files: ['src/edge/api.ts'],
    rules: { 'no-restricted-globals': 'off' },
  },
  {
    files: ['src/lib/storage.ts'],
    rules: { 'no-restricted-globals': 'off', 'no-restricted-properties': 'off' },
  },
  {
    files: ['*.config.{js,ts,mjs}', 'scripts/**/*.{mjs,ts}', 'functions/**/*.ts', 'workers/**/*.ts', 'eslint.config.js', 'stylelint.config.mjs'],
    languageOptions: { globals: globals.node },
  },
  {
    files: ['**/*.{js,mjs}'],
    ...tseslint.configs.disableTypeChecked,
  },
);
