/// <reference types="cypress" />
// The e-mail details of the Contact page: the support block shows info@fridgefork.com, the partnerships block shows
// partners@fridgefork.com, there is no phone number, and each label ("Email:", "Partnership email:") sits on the same
// text line as its address (it used to sit higher than the link), or wraps cleanly below it on a phone. Visual baselines
// of both detail lists.
// Baselines live in __image_snapshots__. Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/ContactDetails.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import { ContactPage } from '../../src/features/contact/ContactPage';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const SUPPORT_EMAIL = 'info@fridgefork.com';
const PARTNERS_EMAIL = 'partners@fridgefork.com';

function mountContact(lang: Lang, width: number) {
  cy.viewport(width, 900);
  mountConnected(lang, createElement(ContactPage), { route: { path: '/:lang/contact', entry: `/${lang}/contact` } });
  dc('contact-page').should('be.visible');
  freezeAnimations();
}

/** The box of the first line of text inside an element (the text's own box, not the element's padding box). */
function firstLine(el: HTMLElement): DOMRect {
  const range = el.ownerDocument.createRange();
  range.selectNodeContents(el);
  const first = range.getClientRects()[0];
  if (!first) throw new Error('the element has no text');
  return first;
}

/**
 * The label (dt) and the address link of a detail row: on one line their text bottoms match within 1 px; when the
 * row is too narrow the address wraps to the next line, fully below the label.
 */
function expectLabelOnLinkLine(link: string, layout: 'same line' | 'wrapped' = 'same line') {
  dc(link).should(($link) => {
    const a = $link[0] as HTMLElement;
    const label = a.closest('div')?.querySelector('dt');
    expect(label, 'the row label').to.exist;
    const labelLine = firstLine(label as HTMLElement);
    const linkLine = firstLine(a);
    if (layout === 'same line') {
      expect(Math.abs(labelLine.bottom - linkLine.bottom), 'distance between the label text and the address text').to.be.at.most(1);
    } else {
      expect(linkLine.top, 'the wrapped address starts below the label').to.be.gte(labelLine.bottom - 1);
    }
  });
}

describe('Contact page e-mail details', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: support shows ${SUPPORT_EMAIL}, partnerships shows ${PARTNERS_EMAIL}, and there is no phone`, () => {
      mountContact(lang, 1280);

      dc('contact-support-email').should('have.attr', 'href', `mailto:${SUPPORT_EMAIL}`).and('have.text', SUPPORT_EMAIL);
      dc('contact-partners-email').should('have.attr', 'href', `mailto:${PARTNERS_EMAIL}`).and('have.text', PARTNERS_EMAIL);
      dc('contact-support-details').should('contain.text', t(lang, 'contact.support.emailLabel'));
      dc('contact-partners-details').should('contain.text', t(lang, 'contact.partners.emailLabel'));

      dc('contact-phone').should('not.exist');
      dc('contact-page').find('a[href^="tel:"]').should('not.exist');
      dc('contact-partners-details').find('dt').should('have.length', 1);
    });
  });

  it('each label sits on the same line as its address on a desktop', () => {
    mountContact('en', 1280);
    expectLabelOnLinkLine('contact-support-email');
    expectLabelOnLinkLine('contact-partners-email');
  });

  LANGS.forEach((lang) => {
    it(`${lang}: on a 360 px phone the support e-mail stays on its label's line and the partnership e-mail wraps below its label`, () => {
      mountContact(lang, 360);
      expectLabelOnLinkLine('contact-support-email');
      expectLabelOnLinkLine('contact-partners-email', 'wrapped');
    });
  });
});

describe('Contact page e-mail details visual baselines', () => {
  it('the support e-mail and working hours on a desktop', () => {
    mountContact('en', 1280);
    dc('contact-support-details').scrollIntoView().matchImage(MATCH);
  });

  it('the partnership e-mail, with no phone row, on a desktop', () => {
    mountContact('en', 1280);
    dc('contact-partners-details').scrollIntoView().matchImage(MATCH);
  });
});
