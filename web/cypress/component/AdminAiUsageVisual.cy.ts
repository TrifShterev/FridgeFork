// AI Management, Usage tab layout (geometry checks, no image baselines): at 390 px the page does not scroll sideways,
// the tables scroll inside their own region, the tiles stack, and the bar heights follow the cost. Pixel baselines are
// made only in the Linux container (tests/env/run.ps1 -UpdateImages) and are deferred until the UI redesign settles.
// Owner: qa-test.
import { createElement } from 'react';
import { UsageTab } from '../../src/features/admin/ai/UsageTab';
import { AI_USER, errorEntry, stubAiReads, usageReport, usageRow } from '../support/aiFixtures';
import { dc } from '../support/dc';
import { endSession, mountConnected } from '../support/mountConnected';

const AI = '/api/v1/admin/ai';

afterEach(endSession);

function mountUsage() {
  const rows = [usageRow('2026-12-03', { costUsd: 0 }), usageRow('2026-12-04', { costUsd: 0.5 }), usageRow('2026-12-05', { costUsd: 1 })];
  cy.intercept({ method: 'GET', pathname: `${AI}/usage` }, { body: usageReport('day', rows, usageRow('total', { calls: 30, costUsd: 1.5 })) }).as('usage');
  cy.intercept({ method: 'GET', pathname: `${AI}/usage/errors` }, { body: { from: '', to: '', items: [errorEntry()] } }).as('errors');
  stubAiReads();
  mountConnected('en', createElement(UsageTab), { user: AI_USER });
  cy.wait(['@usage', '@errors']);
}

describe('AI usage: layout', () => {
  it('has no horizontal page overflow at 390 px', () => {
    cy.viewport(390, 844);
    mountUsage();

    dc('admin-ai-usage-table').should('be.visible');
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth).to.be.at.most(doc.documentElement.clientWidth);
    });
  });

  it('draws taller bars for higher cost and only a minimal stub for a zero-cost day', () => {
    cy.viewport(1280, 900);
    mountUsage();

    dc('admin-ai-usage-bar').should('have.length', 3);
    dc('admin-ai-usage-bar').then(($bars) => {
      const heights = [...$bars].map((bar) => (bar.firstElementChild as HTMLElement).getBoundingClientRect().height);
      expect(heights[0]).to.be.at.most(2);
      expect(heights[0]).to.be.lessThan(heights[1] ?? 0);
      expect(heights[2]).to.be.greaterThan(heights[1] ?? 0);
      expect(heights[1]).to.be.greaterThan(0);
    });
  });

  it('keeps the filters and every totals tile inside the 390 px viewport', () => {
    cy.viewport(390, 844);
    mountUsage();

    dc('admin-ai-usage-totals').children().each($tile => {
      expect($tile[0]!.getBoundingClientRect().right).to.be.at.most(390);
    });
    dc('admin-ai-usage-filters').should('be.visible');
  });
});
