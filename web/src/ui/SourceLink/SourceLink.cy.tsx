/// <reference types="cypress" />
import { LANGS, t } from '../../../cypress/support/i18n';
import { mountApp } from '../../../cypress/support/mountApp';
import { SourceLink } from './SourceLink';

const GOTVACH = 'https://gotvach.bg/r-123-supa';
const GOTVACH_WWW = 'https://www.gotvach.bg/r-123-supa';
const UNSAFE: readonly (string | null | undefined)[] = [
  'http://gotvach.bg/r-123-supa',
  'javascript:alert(1)',
  'ftp://example.com/x',
  'not a url',
  '',
  null,
  undefined,
];

describe('SourceLink', () => {
  for (const lang of LANGS) {
    describe(lang, () => {
      it('catalogue kind: a followable, noopener link that names the source site', () => {
        mountApp(lang, <SourceLink href={GOTVACH} kind="catalogue" data-cy="src" />);

        cy.get('[data-cy="src"]')
          .should('have.attr', 'href', GOTVACH)
          .and('have.attr', 'target', '_blank')
          .and('have.attr', 'rel', 'noopener noreferrer')
          .and('contain.text', t(lang, 'tags.sourceSite', { site: 'gotvach.bg' }));
      });

      it('catalogue kind: strips a leading www. from the site name', () => {
        mountApp(lang, <SourceLink href={GOTVACH_WWW} kind="catalogue" data-cy="src" />);

        cy.get('[data-cy="src"]').should('contain.text', t(lang, 'tags.sourceSite', { site: 'gotvach.bg' }));
        cy.get('[data-cy="src"]').should('not.contain.text', 'www.');
      });

      it('web kind: nofollow ugc and the generic source text', () => {
        mountApp(lang, <SourceLink href="https://example.com/recipe" kind="web" data-cy="src" />);

        cy.get('[data-cy="src"]')
          .should('have.attr', 'rel', 'noopener noreferrer nofollow ugc')
          .and('have.attr', 'target', '_blank')
          .and('contain.text', t(lang, 'tags.source'));
      });

      it('defaults to the safe web variant', () => {
        mountApp(lang, <SourceLink href="https://example.com/recipe" data-cy="src" />);

        cy.get('[data-cy="src"]')
          .should('have.attr', 'rel', 'noopener noreferrer nofollow ugc')
          .and('contain.text', t(lang, 'tags.source'));
      });
    });
  }

  for (const kind of ['catalogue', 'web'] as const) {
    for (const href of UNSAFE) {
      it(`${kind}: renders nothing for ${JSON.stringify(href)}`, () => {
        mountApp('en', <SourceLink href={href} kind={kind} data-cy="src" />);

        cy.get('[data-cy="src"]').should('not.exist');
      });
    }
  }
});
