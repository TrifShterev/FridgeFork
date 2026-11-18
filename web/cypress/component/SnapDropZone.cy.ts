/// <reference types="cypress" />
// SnapMyFridge drop zone (features/snapFridge/SnapDropZone.tsx): the wrong type and the over-30-MB size are refused
// before anything is sent, a good photo is handed on by drop, by "Take a photo" or by "Choose a photo", the input
// attributes (accept, and capture only on the camera button), and the disabled state. Owner: qa-test.
import { createElement } from 'react';
import { IMAGE_ACCEPT } from '../../src/ui/ImagePicker/imageFile';
import { SNAP_INPUT_MAX_BYTES, SnapDropZone } from '../../src/features/snapFridge/SnapDropZone';
import { t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

const DROP = '[data-cy="snap-drop-zone"]';

/** A JPEG-typed file that holds a few bytes (the size check is the browser's, the type check is by MIME type). */
function smallJpeg(name = 'fridge.jpg'): Cypress.FileReference {
  return { contents: Cypress.Buffer.from([0xff, 0xd8, 0xff, 0xe0, 0x00, 0x10]), fileName: name, mimeType: 'image/jpeg' };
}

/** Drops a File on the zone (a DataTransfer carries it). The File is built in the browser, so a 30 MB photo costs no transfer. */
function dropFile(file: File) {
  const transfer = new DataTransfer();
  transfer.items.add(file);
  cy.get(DROP).trigger('drop', { dataTransfer: transfer });
}

describe('SnapDropZone: the photo inputs', () => {
  it('the camera button accepts JPEG, PNG and WebP and asks for the rear camera', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));

    cy.get('[data-cy="snap-file-input"]').should('have.attr', 'accept', IMAGE_ACCEPT).and('have.attr', 'capture', 'environment');
    cy.get('[data-cy="snap-file-input"]').should('have.attr', 'type', 'file');
  });

  it('the gallery button accepts the same types and does not force the camera', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));

    cy.get('[data-cy="snap-gallery-input"]').should('have.attr', 'accept', IMAGE_ACCEPT).and('not.have.attr', 'capture');
  });

  it('the accepted types are exactly JPEG, PNG and WebP', () => {
    expect(IMAGE_ACCEPT).to.equal('image/jpeg,image/png,image/webp');
  });

  it('the visible labels and the format hint come from the language bundle', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));

    cy.get(DROP).should('contain.text', t('en', 'snap.drop.take')).and('contain.text', t('en', 'snap.drop.choose'));
    cy.get(DROP).should('contain.text', t('en', 'snap.drop.formats'));
  });
});

describe('SnapDropZone: what is refused before it is sent', () => {
  it('a GIF is refused with the type message and never reaches onFile', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    cy.get('[data-cy="snap-gallery-input"]').selectFile(
      { contents: Cypress.Buffer.from('GIF89a'), fileName: 'photo.gif', mimeType: 'image/gif' },
      { force: true },
    );

    cy.get('[data-cy="snap-drop-error"]').should('have.attr', 'role', 'alert').and('have.text', t('en', 'snap.drop.errors.type'));
    cy.get('@onFile').should('not.have.been.called');
  });

  it('a photo over 30 MB is refused with the size message when dropped', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    dropFile(new File([new Uint8Array(SNAP_INPUT_MAX_BYTES + 1)], 'huge.jpg', { type: 'image/jpeg' }));

    cy.get('[data-cy="snap-drop-error"]').should('have.text', t('en', 'snap.drop.errors.size'));
    cy.get('@onFile').should('not.have.been.called');
  });

  it('a photo of exactly 30 MB is accepted (the limit is inclusive)', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    dropFile(new File([new Uint8Array(SNAP_INPUT_MAX_BYTES)], 'edge.jpg', { type: 'image/jpeg' }));

    cy.get('@onFile').should('have.been.calledOnce');
    cy.get('[data-cy="snap-drop-error"]').should('not.exist');
  });

  it('a refused photo followed by a good one clears the error and sends the good one', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    cy.get('[data-cy="snap-gallery-input"]').selectFile(
      { contents: Cypress.Buffer.from('GIF89a'), fileName: 'photo.gif', mimeType: 'image/gif' },
      { force: true },
    );
    cy.get('[data-cy="snap-drop-error"]').should('exist');

    cy.get('[data-cy="snap-gallery-input"]').selectFile(smallJpeg(), { force: true });
    cy.get('[data-cy="snap-drop-error"]').should('not.exist');
    cy.get('@onFile').should('have.been.calledOnce');
  });
});

describe('SnapDropZone: a good photo', () => {
  it('a dropped JPEG is handed to onFile', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    dropFile(new File([new Uint8Array([0xff, 0xd8, 0xff, 0xe0])], 'dropped.jpg', { type: 'image/jpeg' }));

    cy.get('@onFile').should('have.been.calledOnce');
    cy.get('@onFile').its('firstCall.args.0.name').should('equal', 'dropped.jpg');
  });

  it('a photo taken with the camera button is handed to onFile', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    cy.get('[data-cy="snap-file-input"]').selectFile(smallJpeg('camera.jpg'), { force: true });

    cy.get('@onFile').should('have.been.calledOnce');
    cy.get('@onFile').its('firstCall.args.0.name').should('equal', 'camera.jpg');
  });

  it('a PNG chosen from the gallery is handed to onFile', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    cy.get('[data-cy="snap-gallery-input"]').selectFile(
      { contents: Cypress.Buffer.from([0x89, 0x50, 0x4e, 0x47]), fileName: 'fridge.png', mimeType: 'image/png' },
      { force: true },
    );

    cy.get('@onFile').should('have.been.calledOnce');
  });
});

describe('SnapDropZone: disabled while the quota is used up', () => {
  it('the buttons are disabled and a drop is ignored', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile, disabled: true }));

    cy.get('[data-cy="snap-file-input"]').should('be.disabled');
    cy.get('[data-cy="snap-gallery-input"]').should('be.disabled');

    dropFile(new File([new Uint8Array([0xff, 0xd8])], 'ignored.jpg', { type: 'image/jpeg' }));
    expect(onFile).to.not.have.been.called;
  });
});

describe('SnapDropZone: the drag state (data-dragging)', () => {
  it('is "false" at rest', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));

    cy.get(DROP).should('have.attr', 'data-dragging', 'false');
  });

  it('becomes "true" on dragenter and stays "true" over dragover', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));

    cy.get(DROP).trigger('dragenter');
    cy.get(DROP).should('have.attr', 'data-dragging', 'true');

    cy.get(DROP).trigger('dragover');
    cy.get(DROP).should('have.attr', 'data-dragging', 'true');
  });

  it('returns to "false" on dragleave', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub() }));

    cy.get(DROP).trigger('dragenter');
    cy.get(DROP).should('have.attr', 'data-dragging', 'true');

    cy.get(DROP).trigger('dragleave');
    cy.get(DROP).should('have.attr', 'data-dragging', 'false');
  });

  it('returns to "false" on drop, and the dropped file is still handed on', () => {
    const onFile = cy.stub().as('onFile');
    mountApp('en', createElement(SnapDropZone, { onFile }));

    cy.get(DROP).trigger('dragenter');
    cy.get(DROP).should('have.attr', 'data-dragging', 'true');

    dropFile(new File([new Uint8Array([0xff, 0xd8, 0xff, 0xe0])], 'dropped.jpg', { type: 'image/jpeg' }));

    cy.get(DROP).should('have.attr', 'data-dragging', 'false');
    cy.get('@onFile').should('have.been.calledOnce');
  });

  it('stays "false" while disabled, even when something is dragged over it', () => {
    mountApp('en', createElement(SnapDropZone, { onFile: cy.stub(), disabled: true }));

    cy.get(DROP).trigger('dragenter');
    cy.get(DROP).trigger('dragover');

    cy.get(DROP).should('have.attr', 'data-dragging', 'false');
  });
});
