/// <reference types="cypress" />
// AdminPager: the jump field (shown for long lists), an out-of-range jump shows an inline error with aria-invalid and does not
// change the page, a valid jump calls onPage and onPaged, typing clears the error, and "Page X of Y" is not a live region.
// Owner: qa-test.
import { createElement } from 'react';
import { AdminPager } from '../../src/features/admin/AdminListControls';
import { dc } from '../support/dc';
import { t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

function mountPager(page: number, totalPages: number) {
  const onPage = cy.stub().as('onPage');
  const onPaged = cy.stub().as('onPaged');
  mountApp('en', createElement(AdminPager, { page, totalPages, onPage, onPaged, 'data-cy': 'p' }));
  dc('p-pager').should('be.visible');
}

describe('AdminPager: the page label', () => {
  it('shows "Page X of Y" and is not a live region', () => {
    mountPager(2, 5);
    dc('p-page').should('have.text', t('en', 'admin.queue.pageOf', { page: 2, total: 5 }));
    dc('p-page').should('not.have.attr', 'role');
    dc('p-page').should('not.have.attr', 'aria-live');
    dc('p-pager').find('[role="status"]').should('not.exist');
  });
});

describe('AdminPager: previous and next', () => {
  it('next and previous call onPage with the neighbour page, then onPaged', () => {
    mountPager(2, 5);
    dc('p-next').click();
    cy.get('@onPage').should('have.been.calledWith', 3);
    cy.get('@onPaged').should('have.been.calledOnce');
    dc('p-prev').click();
    cy.get('@onPage').should('have.been.calledWith', 1);
  });

  it('previous is disabled on page 1 and next on the last page', () => {
    mountPager(1, 5);
    dc('p-prev').should('be.disabled');
    mountPager(5, 5);
    dc('p-next').should('be.disabled');
  });
});

describe('AdminPager: jump to a page', () => {
  it('a short list (two pages or fewer) has no jump field', () => {
    mountPager(1, 2);
    dc('p-jump').should('not.exist');
  });

  it('a valid jump calls onPage and onPaged and empties the field', () => {
    mountPager(1, 10);
    dc('p-jump').type('7');
    dc('p-jump-go').click();
    cy.get('@onPage').should('have.been.calledOnceWith', 7);
    cy.get('@onPaged').should('have.been.calledOnce');
    dc('p-jump').should('have.value', '');
    dc('p-jump-error').should('not.exist');
  });

  ['11', '0', '-3'].forEach((value) => {
    it(`out of range (${value}): inline error, aria-invalid, no page change`, () => {
      mountPager(2, 10);
      dc('p-jump').type(value);
      dc('p-jump-go').click();
      dc('p-jump-error').should('be.visible').and('contain.text', t('en', 'admin.pager.outOfRange', { total: 10 }));
      dc('p-jump').should('have.attr', 'aria-invalid', 'true').and('have.attr', 'aria-describedby', 'p-jump-error');
      cy.get('@onPage').should('not.have.been.called');
      cy.get('@onPaged').should('not.have.been.called');
    });
  });

  it('typing clears the error and its aria-invalid', () => {
    mountPager(2, 10);
    dc('p-jump').type('99');
    dc('p-jump-go').click();
    dc('p-jump-error').should('exist');
    dc('p-jump').type('{backspace}');
    dc('p-jump-error').should('not.exist');
    dc('p-jump').should('not.have.attr', 'aria-invalid');
  });

  it('jumping to the current page changes nothing', () => {
    mountPager(4, 10);
    dc('p-jump').type('4');
    dc('p-jump-go').click();
    cy.get('@onPage').should('not.have.been.called');
  });
});

describe('AdminPager: native validation must not pre-empt the inline error', () => {
  it('the jump form does not use the browser validation bubble (min/max would swallow the submit)', () => {
    mountPager(2, 10);
    dc('p-jump').type('11');
    dc('p-jump').closest('form').then(($form) => {
      const form = $form[0] as HTMLFormElement;
      // Either the form opts out of native validation, or an out-of-range value must still be submittable.
      expect(form.noValidate || form.checkValidity(), 'noValidate, or the value passes native validation').to.eq(true);
    });
  });
});
