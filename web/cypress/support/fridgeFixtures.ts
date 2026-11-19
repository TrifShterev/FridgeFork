/// <reference types="cypress" />
// Fixtures and stubs for the extra-fridges component specs (FridgeSwitcher, FridgeNameDialog). Owner: qa-test.
import type { FridgesResponse } from '../../src/api/generated/model/fridgesResponse';
import type { FridgeSummaryDto } from '../../src/api/generated/model/fridgeSummaryDto';

export const MAIN_FRIDGE: FridgeSummaryDto = { id: 'f-main', name: null, isMain: true, isActive: true, itemCount: 2, createdAt: '2026-01-01T00:00:00Z' };
export const COTTAGE_FRIDGE: FridgeSummaryDto = { id: 'f-cottage', name: 'Cottage', isMain: false, isActive: false, itemCount: 3, createdAt: '2026-02-01T00:00:00Z' };

/** A GET /me/fridges answer: `activeId` decides which fridge is active. */
export function fridgesBody(fridges: FridgeSummaryDto[], activeId: string, patch: Partial<FridgesResponse> = {}): FridgesResponse {
  return {
    fridges: fridges.map((fridge) => ({ ...fridge, isActive: fridge.id === activeId })),
    activeFridgeId: activeId,
    extraFridgeCount: fridges.filter((fridge) => !fridge.isMain).length,
    extraFridgeLimit: 1,
    hiddenCount: 0,
    ...patch,
  };
}

/** Serves GET /me/fridges from the returned holder (change `holder.body` to change later answers), and GET /me/fridge (empty). */
export function stubFridges(initial: FridgesResponse): { body: FridgesResponse } {
  const holder = { body: initial };
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridges' }, (req) => {
    req.reply({ body: holder.body });
  }).as('getFridges');
  cy.intercept({ method: 'GET', pathname: '/api/v1/me/fridge' }, { body: { items: [], maxItems: 100 } }).as('getFridge');
  return holder;
}
