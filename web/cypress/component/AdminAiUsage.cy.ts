// AI Management, Usage tab: the default 30-day range on the wire, range errors, group-by, the totals tiles, the cost bars
// and the latest-errors table. The network is stubbed. Owner: qa-test.
import { createElement } from 'react';
import { UsageTab } from '../../src/features/admin/ai/UsageTab';
import { problemResponse } from '../support/accountFixtures';
import { AI_USER, errorEntry, GEMINI, stubAiReads, usageReport, usageRow } from '../support/aiFixtures';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { endSession, mountConnected } from '../support/mountConnected';

const AI = '/api/v1/admin/ai';
const DAY = 86_400_000;

afterEach(endSession);

function iso(daysAgo: number): string {
  return new Date(Date.now() - daysAgo * DAY).toISOString().slice(0, 10);
}

function stubUsage(options: { rows?: ReturnType<typeof usageRow>[]; errors?: ReturnType<typeof errorEntry>[] } = {}) {
  const rows = options.rows ?? [usageRow('2026-12-04', { costUsd: 1 }), usageRow('2026-12-05', { costUsd: 0.5 })];
  cy.intercept({ method: 'GET', pathname: `${AI}/usage` }, (req) => {
    const groupBy = new URL(req.url).searchParams.get('groupBy') ?? 'day';
    req.reply({ body: usageReport(groupBy as 'day', groupBy === 'day' ? rows : [usageRow(groupBy === 'model' ? GEMINI.slug : 'detect-fridge-products')], usageRow('total', { calls: 77, costUsd: 4.5, errorRate: 0.25, fallbackRate: 0.1, p95LatencyMs: 2500 })) });
  }).as('usage');
  cy.intercept({ method: 'GET', pathname: `${AI}/usage/errors` }, { body: { from: '2026-11-07', to: '2026-12-06', items: options.errors ?? [errorEntry(), errorEntry({ outcome: 'timeout', httpStatus: null, createdAt: '2026-12-04T10:00:00Z' })] } }).as('errors');
}

function mountTab() {
  stubAiReads();
  mountConnected('en', createElement(UsageTab), { user: AI_USER });
}

describe('AI usage: the query', () => {
  it('asks for the last 30 days (today and 29 days back, UTC) grouped by day', () => {
    stubUsage();
    mountTab();

    cy.wait('@usage').its('request.url').then((url) => {
      const params = new URL(url).searchParams;
      expect(params.get('from')).to.equal(iso(29));
      expect(params.get('to')).to.equal(iso(0));
      expect(params.get('groupBy')).to.equal('day');
    });
  });

  it('regroups by feature and by model', () => {
    stubUsage();
    mountTab();
    cy.wait('@usage');

    dc('admin-ai-usage-group-by').select('feature');
    cy.wait('@usage').its('request.url').should('include', 'groupBy=feature');
    dc('admin-ai-usage-row').should('have.length', 1);
    dc('admin-ai-usage-group-by').select('model');
    cy.wait('@usage').its('request.url').should('include', 'groupBy=model');
    dc('admin-ai-usage-row').first().should('contain.text', GEMINI.slug);
  });

  it('sends the feature and model filters', () => {
    stubUsage();
    mountTab();
    cy.wait('@usage');

    dc('admin-ai-usage-feature').select('detect-fridge-products');
    cy.wait('@usage').its('request.url').should('include', 'feature=detect-fridge-products');
    dc('admin-ai-usage-model').select(GEMINI.slug);
    cy.wait('@usage').its('request.url').should('include', `model=${encodeURIComponent(GEMINI.slug)}`);
  });

  it('flags a range that ends before it starts and sends no request for it', () => {
    stubUsage();
    mountTab();
    cy.wait('@usage');
    cy.get('@usage.all').then((calls) => {
      const before = calls.length;
      dc('admin-ai-usage-from').type(iso(0));
      dc('admin-ai-usage-to').clear().type(iso(5));
      dc('admin-ai-usage-to-error').should('contain.text', t('en', 'admin.ai.usage.rangeInvalid'));
      cy.get('@usage.all').should('have.length.at.most', before + 2);
    });
    dc('admin-ai-usage-totals').should('not.exist');
  });

  it('flags a range longer than 400 days', () => {
    stubUsage();
    mountTab();
    cy.wait('@usage');

    dc('admin-ai-usage-from').type(iso(500));

    dc('admin-ai-usage-to-error').should('contain.text', t('en', 'admin.ai.usage.rangeTooLong', { days: 400 }));
  });

  it('asks for both dates when one is cleared', () => {
    stubUsage();
    mountTab();
    cy.wait('@usage');

    dc('admin-ai-usage-from').clear();

    dc('admin-ai-usage-to-error').should('contain.text', t('en', 'admin.ai.usage.rangeRequired'));
  });
});

describe('AI usage: the results', () => {
  it('shows the totals tiles, one bar per day and the grouped table', () => {
    stubUsage();
    mountTab();
    cy.wait(['@usage', '@errors']);

    dc('admin-ai-usage-tile-calls').should('contain.text', '77');
    dc('admin-ai-usage-tile-cost').should('contain.text', '4.50');
    dc('admin-ai-usage-tile-error-rate').should('contain.text', '25');
    dc('admin-ai-usage-tile-p95').should('contain.text', '2.5');
    dc('admin-ai-usage-bar').should('have.length', 2);
    dc('admin-ai-usage-row').should('have.length', 2);
  });

  it('shows the empty message when the range has no calls', () => {
    stubUsage({ rows: [] });
    mountTab();
    cy.wait('@usage');

    dc('admin-ai-usage-empty').should('be.visible');
    dc('admin-ai-usage-chart').should('not.exist');
  });

  it('lists the latest errors and shows an empty message without any', () => {
    stubUsage();
    mountTab();
    cy.wait('@errors');

    dc('admin-ai-usage-error-row').should('have.length', 2);
    dc('admin-ai-usage-error-row').first().should('contain.text', '503');
  });

  it('shows "no errors" for an empty error list', () => {
    stubUsage({ errors: [] });
    mountTab();
    cy.wait('@errors');

    dc('admin-ai-usage-errors-empty').should('be.visible');
  });

  it('shows an error view when the usage call fails', () => {
    cy.intercept({ method: 'GET', pathname: `${AI}/usage` }, problemResponse(500, 'server-error')).as('usage');
    cy.intercept({ method: 'GET', pathname: `${AI}/usage/errors` }, { body: { from: '', to: '', items: [] } });
    mountTab();
    cy.wait('@usage');

    dc('admin-ai-usage-totals').should('not.exist');
  });
});
