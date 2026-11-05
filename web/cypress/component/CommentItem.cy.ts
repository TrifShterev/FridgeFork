/// <reference types="cypress" />
// features/comments/CommentItem (one comment): the normal, edited, removed and Author-badge states, "replying to", the
// deleted-user label, the actions that appear only when a handler is passed, plain-text bodies (line breaks kept, markup
// never rendered), three languages, a narrow phone and axe. No network: the item only reports clicks.
import { createElement } from 'react';
import type { CommentDto } from '../../src/api/generated/model/commentDto';
import { CommentItem } from '../../src/features/comments/CommentItem';
import { AUTHOR, EDITED, OWN, REMOVED, REPLY, ROOT, comment } from '../support/commentFixtures';
import { dc } from '../support/dc';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';

interface MountOptions {
  lang?: Lang;
  isReply?: boolean;
  actions?: boolean;
}

function mountItem(item: CommentDto, { lang = 'en', isReply = false, actions = false }: MountOptions = {}) {
  return mountApp(
    lang,
    createElement(CommentItem, {
      comment: item,
      isReply,
      ...(actions
        ? {
            onReply: cy.stub().as('onReply'),
            onEdit: cy.stub().as('onEdit'),
            onDelete: cy.stub().as('onDelete'),
          }
        : {}),
    }),
  );
}

describe('CommentItem: the states of a comment', () => {
  it('normal: author, relative time and the body; no edited mark, no badge, no replying-to, no actions', () => {
    mountItem(ROOT);

    dc('recipe-comment').should('have.attr', 'id', `comment-${ROOT.id}`).and('not.have.attr', 'data-removed');
    dc('recipe-comment-author').should('have.text', 'Ann');
    dc('recipe-comment-time').should('have.attr', 'datetime', ROOT.createdAt).and('not.be.empty');
    dc('recipe-comment-body').should('have.text', ROOT.body);
    dc('recipe-comment-edited').should('not.exist');
    dc('recipe-comment-author-badge').should('not.exist');
    dc('recipe-comment-replying-to').should('not.exist');
    dc('recipe-comment-reply').should('not.exist');
    dc('recipe-comment-edit').should('not.exist');
    dc('recipe-comment-delete').should('not.exist');
  });

  it('the article is named for screen readers: "Comment by Ann"', () => {
    mountItem(ROOT);

    dc('recipe-comment').should('have.attr', 'aria-label', t('en', 'comments.by', { name: 'Ann' }));
  });

  it('edited: shows the "edited" mark, with the edit time as its tooltip', () => {
    mountItem(EDITED);

    dc('recipe-comment-edited').should('have.text', t('en', 'comments.edited')).and('have.attr', 'title').and('not.be.empty');
    dc('recipe-comment-body').should('have.text', EDITED.body);
  });

  it('removed: only the "Comment deleted" placeholder, flagged data-removed, no body, author, time or actions', () => {
    mountItem(REMOVED, { actions: true, isReply: true });

    dc('recipe-comment').should('have.attr', 'data-removed', 'true').and('have.attr', 'aria-label', t('en', 'comments.removed'));
    dc('recipe-comment-removed').should('have.text', t('en', 'comments.removed'));
    dc('recipe-comment-body').should('not.exist');
    dc('recipe-comment-author').should('not.exist');
    dc('recipe-comment-time').should('not.exist');
    dc('recipe-comment-edited').should('not.exist');
    dc('recipe-comment-replying-to').should('not.exist');
    dc('recipe-comment-reply').should('not.exist');
    dc('recipe-comment-edit').should('not.exist');
    dc('recipe-comment-delete').should('not.exist');
  });

  it('a removed comment never prints text even if the server sent one by mistake', () => {
    mountItem(comment({ isRemoved: true, body: 'SHOULD-NOT-BE-SHOWN', authorName: 'LeakyName' }));

    cy.get('body').should('not.contain.text', 'SHOULD-NOT-BE-SHOWN').and('not.contain.text', 'LeakyName');
  });

  it('author badge: the recipe author gets the "Author" tag next to the name', () => {
    mountItem(AUTHOR);

    dc('recipe-comment-author').should('have.text', 'Granny');
    dc('recipe-comment-author-badge').should('have.text', t('en', 'comments.authorBadge'));
  });

  it('no badge for other commenters', () => {
    mountItem(comment({ isRecipeAuthor: false }));

    dc('recipe-comment-author-badge').should('not.exist');
  });
});

describe('CommentItem: replying to', () => {
  it('a reply names the comment it answers: "replying to Ann"', () => {
    mountItem(REPLY, { isReply: true });

    dc('recipe-comment-replying-to').should('contain.text', t('en', 'comments.replyingTo', { name: 'Ann' }));
  });

  it('without a name (erased or nameless account) it falls back to the generic "a comment"', () => {
    mountItem(comment({ ...REPLY, replyToName: null }), { isReply: true });

    dc('recipe-comment-replying-to').should('contain.text', t('en', 'comments.replyingTo', { name: t('en', 'comments.replyingToGeneric') }));
  });

  it('a thread root never shows "replying to"', () => {
    mountItem(ROOT, { isReply: false });

    dc('recipe-comment-replying-to').should('not.exist');
  });

  it('a comment shown as a reply but with no target shows no label', () => {
    mountItem(comment({ replyToId: null, replyToName: null }), { isReply: true });

    dc('recipe-comment-replying-to').should('not.exist');
  });
});

describe('CommentItem: who is shown as the author', () => {
  it('an erased account is "Deleted user"', () => {
    mountItem(comment({ authorName: null, isAuthorDeleted: true }));

    dc('recipe-comment-author').should('have.text', t('en', 'comments.deletedUser'));
  });

  it('an account without a display name is the neutral "Cook"', () => {
    mountItem(comment({ authorName: null, isAuthorDeleted: false }));

    dc('recipe-comment-author').should('have.text', t('en', 'comments.anonymous'));
  });
});

describe('CommentItem: actions', () => {
  it('shows Reply, Edit and Delete only for the handlers that are passed', () => {
    mountApp('en', createElement(CommentItem, { comment: OWN, onReply: cy.stub().as('onReply') }));
    dc('recipe-comment-reply').should('be.visible');
    dc('recipe-comment-edit').should('not.exist');
    dc('recipe-comment-delete').should('not.exist');

    mountApp('en', createElement(CommentItem, { comment: OWN, onEdit: cy.stub().as('onEdit'), onDelete: cy.stub().as('onDelete') }));
    dc('recipe-comment-reply').should('not.exist');
    dc('recipe-comment-edit').should('have.text', t('en', 'comments.edit'));
    dc('recipe-comment-delete').should('have.text', t('en', 'comments.delete'));
  });

  it('each button reports its own click once', () => {
    mountItem(OWN, { actions: true });

    dc('recipe-comment-reply').click();
    dc('recipe-comment-edit').click();
    dc('recipe-comment-delete').click();

    cy.get('@onReply').should('have.been.calledOnce');
    cy.get('@onEdit').should('have.been.calledOnce');
    cy.get('@onDelete').should('have.been.calledOnce');
  });

  it('Reply names the person for screen readers', () => {
    mountItem(ROOT, { actions: true });

    dc('recipe-comment-reply').should('have.attr', 'aria-label', t('en', 'comments.replyTo', { name: 'Ann' }));
  });

  it('while an editor is shown it replaces the body and the action buttons', () => {
    mountApp(
      'en',
      createElement(CommentItem, {
        comment: OWN,
        onReply: () => undefined,
        onEdit: () => undefined,
        editor: createElement('div', { 'data-cy': 'the-editor' }, 'editing'),
      }),
    );

    dc('the-editor').should('be.visible');
    dc('recipe-comment-body').should('not.exist');
    dc('recipe-comment-reply').should('not.exist');
    dc('recipe-comment-edit').should('not.exist');
  });
});

describe('CommentItem: the body is plain text', () => {
  it('keeps line breaks and spaces (white-space: pre-wrap) and shows them as typed', () => {
    mountItem(comment({ body: 'First line\nSecond line\n\n  indented third' }));

    dc('recipe-comment-body').should('have.css', 'white-space', 'pre-wrap').and('have.text', 'First line\nSecond line\n\n  indented third');
    dc('recipe-comment-body').invoke('height').should('be.greaterThan', 40);
  });

  it('markup is shown as text and never run: <img onerror>, <script> and <b>', () => {
    const body = '<img src=x onerror="window.__pwned=true"> <script>window.__pwned=true</script> <b>bold</b>';
    mountItem(comment({ body }));

    dc('recipe-comment-body').should('have.text', body);
    cy.get('[data-cy="recipe-comment"] img, [data-cy="recipe-comment"] script, [data-cy="recipe-comment"] b').should('not.exist');
    cy.window().should((win) => {
      expect((win as unknown as { __pwned?: boolean }).__pwned).to.equal(undefined);
    });
  });

  it('an author name with markup is text too', () => {
    mountItem(comment({ authorName: '<i>Mallory</i>' }));

    dc('recipe-comment-author').should('have.text', '<i>Mallory</i>');
    cy.get('[data-cy="recipe-comment"] i').should('not.exist');
  });

  it('a very long word wraps instead of widening the page on a 320 px phone', () => {
    cy.viewport(320, 640);
    mountItem(comment({ body: 'x'.repeat(400), authorName: 'An-extremely-long-display-name-that-goes-on-and-on-and-on' }), { actions: true });

    dc('recipe-comment').should('be.visible');
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(320);
    });
  });
});

describe('CommentItem: languages and accessibility', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: the labels follow the UI language`, () => {
      mountItem(comment({ ...AUTHOR, editedAt: '2026-11-01T13:30:00Z', replyToId: ROOT.id, replyToName: 'Ann' }), {
        lang,
        isReply: true,
        actions: true,
      });

      dc('recipe-comment-author-badge').should('have.text', t(lang, 'comments.authorBadge'));
      dc('recipe-comment-edited').should('have.text', t(lang, 'comments.edited'));
      dc('recipe-comment-replying-to').should('contain.text', t(lang, 'comments.replyingTo', { name: 'Ann' }));
      dc('recipe-comment-reply').should('have.text', t(lang, 'comments.reply'));
      dc('recipe-comment-edit').should('have.text', t(lang, 'comments.edit'));
      dc('recipe-comment-delete').should('have.text', t(lang, 'comments.delete'));
    });

    it(`${lang}: the placeholder text follows the UI language`, () => {
      mountItem(REMOVED, { lang });

      dc('recipe-comment-removed').should('have.text', t(lang, 'comments.removed'));
    });
  });

  it('every state passes axe', () => {
    mountApp(
      'en',
      createElement(
        'ul',
        { 'data-cy': 'items', style: { listStyle: 'none', padding: 16, margin: 0, display: 'grid', gap: 12 } },
        ...[ROOT, EDITED, AUTHOR, REPLY, REMOVED, OWN].map((item) =>
          createElement(
            'li',
            { key: item.id },
            createElement(CommentItem, {
              comment: item,
              isReply: item.replyToId !== null,
              onReply: () => undefined,
              ...(item.canEdit ? { onEdit: () => undefined } : {}),
              ...(item.canDelete ? { onDelete: () => undefined } : {}),
            }),
          ),
        ),
      ),
    );

    dc('recipe-comment').should('have.length', 6);
    cy.injectAxe();
    cy.checkA11y('[data-cy="items"]', { includedImpacts: ['serious', 'critical'] });
  });
});
