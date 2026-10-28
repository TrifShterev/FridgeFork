---
name: visual-regression-cypress
description: Enforces image-based Cypress component snapshots for significant FridgeFork frontend visual changes using @pixsame/cypress-plugin-visual-regression-diff.
license: MIT
metadata:
  author: FridgeFork
  version: "1.0.0"
---

# FridgeFork Visual Regression with Cypress

Use this skill for frontend work that changes the rendered appearance or layout of a React component. Significant visual changes must include an image-based Cypress component test using `cy.matchImage()` from `@pixsame/cypress-plugin-visual-regression-diff`.

## When this is mandatory

Require a component snapshot test when a change affects any of the following:

- layout, spacing, sizing, alignment, or responsive behavior
- colors, typography, borders, shadows, radii, icons, or images
- visible states such as loading, empty, error, disabled, selected, expanded, or focused
- component structure, content density, or visual hierarchy
- design tokens, global styles, CSS Modules, or shared UI components

Do not add a snapshot for changes that cannot alter rendered output, such as types, API clients, business logic, or test-only helpers. If the visual impact is uncertain, treat the change as significant.

## Required workflow

1. Identify the affected React component and its important visual states.
2. Prefer an existing `*.cy.tsx` component spec; otherwise create one beside the component under `web/src`.
3. Mount the component with deterministic props and the existing `cy.mount` command.
4. Assert key behavior with normal Cypress assertions.
5. Capture the affected region or component with:

   ```ts
   cy.get('[data-cy="feature-element"]').matchImage({
     deterministicRendering: true,
     forceDeviceScaleFactor: true,
     diffConfig: { includeAA: false },
   });
   ```

   Use `cy.matchImage()` only when the complete component-test document is the intended visual contract.
6. Cover each materially different state changed by the implementation. Keep snapshots focused; do not snapshot unstable network data, timestamps, random IDs, or animations.
7. When a new snapshot is intentional, create or update baselines with:

   ```powershell
   npm --prefix web exec cypress -- run --component --expose "pluginVisualRegressionUpdateImages=true"
   ```

   Review the generated images before committing them. Never use baseline updates to hide an unexpected regression.
8. Commit baseline images under the component spec's `__image_snapshots__` directory. Do not commit Cypress videos, downloads, or failure screenshots.

## Test rules

- Use component tests, not E2E tests, for isolated visual contracts.
- Keep viewport and props deterministic; use the configured component viewport unless the change is responsive.
- Prefer stable `data-cy` selectors. Add missing selectors in production code only through the frontend owner; test owners must not silently add them.
- Avoid arbitrary waits. Wait for a visible, stable state with Cypress assertions.
- Do not use `cy.screenshot()` as a substitute for `cy.matchImage()`.
- Do not set `updateImages: true` in a test. Baseline updates are explicit CLI operations.
- Preserve the repository rule that all user-visible strings are localized in `bg`, `en`, and `fi`.
- Keep snapshots small and purposeful so diffs remain reviewable.

## Review checklist

Before declaring a significant visual frontend change complete, verify:

- the component spec exercises the changed state;
- the spec contains `matchImage`;
- the baseline exists and is reviewed;
- visual comparison uses deterministic rendering and anti-aliasing noise reduction;
- `npm --prefix web run typecheck` and the targeted Cypress component spec pass.

The plugin is installed in `web/package.json`, imported by `web/cypress/support/component.ts`, and initialized in the `component.setupNodeEvents` section of `web/cypress.config.ts`.
