/// <reference types="cypress" />
// Visual baselines of one comment (visual-regression-cypress skill): a thread with every state on a desktop (normal,
// Author badge, edited, a reply with "replying to", the owner's actions, the "Comment deleted" placeholder), a 360 px
// phone, and the Bulgarian and Finnish labels. Baselines live in __image_snapshots__. Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/CommentItemVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement, type ReactElement } from 'react';
import type { CommentDto } from '../../src/api/generated/model/commentDto';
import { CommentItem } from '../../src/features/comments/CommentItem';
import { AUTHOR, EDITED, OWN, REMOVED, REPLY, ROOT, comment } from '../support/commentFixtures';
import { freezeAnimations } from '../support/freezeAnimations';
import type { Lang } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const GROUP = 'comment-item-visual';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const noop = () => undefined;

// The relative time ("2 days ago") depends on today's date, so mountComments pins the text of every <time> before the snapshot.
function item(source: CommentDto, isReply = false): ReactElement {
  return createElement(
    'li',
    { key: source.id },
    createElement(CommentItem, {
      comment: source,
      isReply,
      onReply: noop,
      ...(source.canEdit ? { onEdit: noop } : {}),
      ...(source.canDelete ? { onDelete: noop } : {}),
    }),
  );
}

/** Fixed-width, page-coloured frame so the screenshot is the same on every machine; the relative times are pinned. */
function mountComments(width: number, items: readonly (readonly [CommentDto, boolean])[], lang: Lang = 'en') {
  mountApp(
    lang,
    createElement(
      'ul',
      {
        'data-cy': GROUP,
        style: {
          listStyle: 'none',
          margin: 0,
          padding: 16,
          width,
          boxSizing: 'border-box',
          display: 'grid',
          gap: 12,
          background: 'var(--ff-color-surface-page)',
        },
      },
      ...items.map(([source, isReply]) => item(source, isReply)),
    ),
  );
  cy.get('[data-cy="recipe-comment"]').should('have.length', items.length);
  // The relative time depends on today's date: pin its text so the image never drifts.
  cy.document().then((doc) => {
    doc.querySelectorAll('[data-cy="recipe-comment-time"]').forEach((time) => {
      time.textContent = '2 days ago';
    });
  });
  freezeAnimations();
}

const THREAD = [
  [ROOT, false],
  [AUTHOR, true],
  [EDITED, false],
  [REPLY, true],
  [OWN, false],
  [REMOVED, false],
] as const;

describe('CommentItem visual baselines', () => {
  it('every state on a desktop: normal, Author badge, edited, reply, own actions and the placeholder', () => {
    cy.viewport(720, 900);
    mountComments(680, THREAD);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('a reply with its "replying to" label and a multi-line body', () => {
    cy.viewport(640, 360);
    mountComments(600, [[comment({ ...REPLY, body: 'First line\nSecond line\nThird line' }), true]]);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('the placeholder alone', () => {
    cy.viewport(640, 200);
    mountComments(600, [[REMOVED, false]]);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('a 360 px phone: root, author reply and own comment stacked', () => {
    cy.viewport(380, 900);
    mountComments(360, [
      [ROOT, false],
      [AUTHOR, true],
      [OWN, false],
    ]);

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('Bulgarian labels on a desktop', () => {
    cy.viewport(720, 700);
    mountComments(
      680,
      [
        [comment({ ...AUTHOR, editedAt: '2026-11-01T13:30:00Z', replyToId: ROOT.id, replyToName: 'Ана' }), true],
        [OWN, false],
        [REMOVED, false],
      ],
      'bg',
    );

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });

  it('Finnish labels on a 360 px phone (the longest strings)', () => {
    cy.viewport(380, 900);
    mountComments(
      360,
      [
        [comment({ ...AUTHOR, editedAt: '2026-11-01T13:30:00Z', replyToId: ROOT.id, replyToName: 'Anna' }), true],
        [OWN, false],
        [REMOVED, false],
      ],
      'fi',
    );

    cy.get(`[data-cy="${GROUP}"]`).matchImage(MATCH);
  });
});
