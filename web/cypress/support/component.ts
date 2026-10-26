/// <reference types="vite/client" />
// Support file loaded before every component spec (src/**/*.cy.tsx). Owner: qa-test.
// Component specs for the design system arrive with the first UI-kit specs; global styles are imported here so
// components render with the real design tokens.
import '../../src/ui/tokens.css';
import '../../src/app/global.css';
import 'cypress-axe';
