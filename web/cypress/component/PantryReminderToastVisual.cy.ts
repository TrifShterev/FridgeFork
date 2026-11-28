/// <reference types="cypress" />
// Visual baselines of the pantry reminder toast (visual-regression-cypress skill): "Added pantry staples: Olive oil and
// Salt ... [Remove them]" at desktop and 390 px, the single-staple wording, the longest strings (Finnish at 390 px) and the
// "removed" confirmation. The real usePantryReminder hook runs inside the app's ToastProvider; time is a fake clock so
// the toast never auto-dismisses. Baselines live in __image_snapshots__. Create or refresh them only on purpose:
//   powershell -File web/cypress/scripts/component.ps1 -Spec 'PantryReminderToastVisual*'  (with pluginVisualRegressionUpdateImages=true)
import { createElement, type ReactElement } from 'react';
import type { PantryStapleAddedDto } from '../../src/api/generated/model/pantryStapleAddedDto';
import { usePantryReminder } from '../../src/features/shoppingList/usePantryReminder';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import type { Lang } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const NAMES: Record<Lang, [string, string]> = {
  en: ['Olive oil', 'Salt'],
  fi: ['Oliiviöljy', 'Suola'],
  bg: ['Зехтин', 'Сол'],
};

function staples(lang: Lang, count: 1 | 2): PantryStapleAddedDto[] {
  const [first, second] = NAMES[lang];
  const all = [
    { productId: '00000000-0000-0000-0000-0000000000a1', name: first },
    { productId: '00000000-0000-0000-0000-0000000000a2', name: second },
  ];
  return all.slice(0, count);
}

function Launcher({ added }: { added: PantryStapleAddedDto[] }): ReactElement {
  const remind = usePantryReminder();
  return createElement('button', { type: 'button', 'data-cy': 'launch', onClick: () => { remind(added); } }, 'Show');
}

function showReminder(lang: Lang, count: 1 | 2, viewport: readonly [number, number]) {
  cy.clock();
  cy.viewport(...viewport);
  cy.intercept('POST', '/api/v1/me/shopping-list/items/remove', { statusCode: 200, body: {} }).as('remove');
  mountConnected(lang, createElement(Launcher, { added: staples(lang, count) }), { user: undefined, list: undefined });
  dc('launch').click();
  dc('shopping-list-pantry-toast').should('be.visible');
  dc('shopping-list-pantry-remove-them').should('be.visible');
  cy.document().its('fonts.status').should('eq', 'loaded');
  freezeAnimations();
}

/** The toast and its action stay inside the viewport and the action inside the toast. */
function assertInside(viewportWidth: number) {
  dc('shopping-list-pantry-toast').then(($toast) => {
    const toast = $toast[0]!.getBoundingClientRect();
    expect(toast.left, 'toast left').to.be.gte(0);
    expect(toast.right, 'toast right').to.be.lte(viewportWidth);
    const action = dc('shopping-list-pantry-remove-them');
    action.then(($action) => {
      const rect = $action[0]!.getBoundingClientRect();
      expect(rect.left, 'action left').to.be.gte(toast.left);
      expect(rect.right, 'action right').to.be.lte(toast.right);
      expect(rect.bottom, 'action bottom').to.be.lte(toast.bottom);
    });
  });
}

describe('Pantry reminder toast visual baselines', () => {
  afterEach(endSession);

  it('two staples (Olive oil and Salt) on a desktop', () => {
    showReminder('en', 2, [1280, 500]);
    assertInside(1280);

    dc('shopping-list-pantry-toast').matchImage(MATCH);
  });

  it('two staples (Olive oil and Salt) at 390 px', () => {
    showReminder('en', 2, [390, 700]);
    assertInside(390);

    dc('shopping-list-pantry-toast').matchImage(MATCH);
  });

  it('a single staple at 390 px', () => {
    showReminder('en', 1, [390, 700]);
    assertInside(390);

    dc('shopping-list-pantry-toast').matchImage(MATCH);
  });

  it('Finnish strings at 390 px', () => {
    showReminder('fi', 2, [390, 700]);
    assertInside(390);

    dc('shopping-list-pantry-toast').matchImage(MATCH);
  });

  it('the "removed" confirmation at 390 px', () => {
    showReminder('en', 2, [390, 700]);
    dc('shopping-list-pantry-remove-them').click();
    cy.wait('@remove');
    dc('shopping-list-pantry-removed-toast').should('be.visible');
    freezeAnimations();

    dc('shopping-list-pantry-removed-toast').matchImage(MATCH);
  });
});
