/// <reference types="cypress" />
// ui/PlaceholderPhoto: the "no picture yet" stand-in. The picture is chosen by course and seed (the same seed always gives
// the same one; the course sets its own pictures, anything else the generic set), the watermark text is in each language,
// the picture is decorative (alt="", lazy) and the watermark is hidden from screen readers, the box it sits in decides its
// size, and nothing overflows a 360 px phone. No network: the pictures are the app's own assets.
import { createElement, type ReactElement } from 'react';
import { PlaceholderPhoto } from '../../src/ui/PlaceholderPhoto/PlaceholderPhoto';
import { dc } from '../support/dc';
import { LANGS, t } from '../support/i18n';
import { mountApp } from '../support/mountApp';

/** The file name of a picture of the given set: "<set>-<1..3>" with an optional build hash, then .webp. */
function fileOf(set: string): RegExp {
  return new RegExp(`/${set}-[123][^/]*\\.webp$`);
}

function placeholder(props: { course?: string | null; seed?: string; compact?: boolean; 'data-cy': string }, children?: ReactElement): ReactElement {
  return createElement(PlaceholderPhoto, { seed: 'recipe-seed', ...props }, children);
}

describe('PlaceholderPhoto: the watermark', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: the watermark says "No picture yet" in the UI language`, () => {
      mountApp(lang, placeholder({ course: 'main', seed: 'pancakes', 'data-cy': 'ph' }));

      dc('ph-watermark').should('have.text', t(lang, 'photo.noPictureYet'));
    });
  });

  it('the watermark is hidden from screen readers, and the picture is decorative and lazy', () => {
    mountApp('en', placeholder({ course: 'dessert', seed: 'tart', 'data-cy': 'ph' }));

    dc('ph-watermark').should('have.attr', 'aria-hidden', 'true');
    dc('ph').find('img').should('have.attr', 'alt', '').and('have.attr', 'loading', 'lazy');
  });

  it('the compact watermark keeps its text', () => {
    mountApp('fi', placeholder({ course: 'side', seed: 'slaw', compact: true, 'data-cy': 'ph' }));

    dc('ph-watermark').should('have.text', t('fi', 'photo.noPictureYet'));
  });

  it('children are drawn in the box, above the watermark (the course chip sits there)', () => {
    mountApp(
      'en',
      placeholder(
        { course: 'starter', seed: 'soup', 'data-cy': 'ph' },
        createElement('span', { 'data-cy': 'ph-overlay' }, 'Starter'),
      ),
    );

    dc('ph-overlay').should('have.text', 'Starter').parent().should('have.attr', 'data-cy', 'ph');
  });
});

describe('PlaceholderPhoto: the picture', () => {
  it('the same seed always gives the same picture', () => {
    mountApp('en', placeholder({ course: 'main', seed: 'recipe-a', 'data-cy': 'ph' }));
    dc('ph').find('img').invoke('attr', 'src').then((first) => {
      mountApp('en', placeholder({ course: 'main', seed: 'recipe-a', 'data-cy': 'ph' }));
      dc('ph').find('img').should('have.attr', 'src', first);
    });
  });

  it('several seeds of one course spread over its pictures (more than one, never more than its three)', () => {
    const seeds = Array.from({ length: 30 }, (_, index) => `recipe-${index}`);
    mountApp(
      'en',
      createElement(
        'div',
        { 'data-cy': 'ph-spread' },
        ...seeds.map((seed) => placeholder({ course: 'main', seed, 'data-cy': `ph-${seed}` })),
      ),
    );

    cy.get('[data-cy="ph-spread"] img').should('have.length', seeds.length);
    cy.get('[data-cy="ph-spread"] img').then(($images) => {
      const sources = new Set(Array.from($images, (image) => image.getAttribute('src')));
      expect(sources.size, 'distinct pictures').to.be.greaterThan(1);
      expect(sources.size, 'the main set has three pictures').to.be.at.most(3);
    });
  });

  const COURSES = ['starter', 'main', 'dessert', 'side', 'drink'] as const;
  COURSES.forEach((course) => {
    it(`a ${course} recipe uses a ${course} picture`, () => {
      mountApp('en', placeholder({ course, seed: `${course}-recipe`, 'data-cy': 'ph' }));

      dc('ph').find('img').should('have.attr', 'src').and('match', fileOf(course));
    });
  });

  it('an other, a missing or an unknown course uses the generic pictures', () => {
    mountApp(
      'en',
      createElement(
        'div',
        null,
        placeholder({ course: 'other', seed: 'x', 'data-cy': 'ph-other' }),
        placeholder({ course: null, seed: 'x', 'data-cy': 'ph-null' }),
        placeholder({ seed: 'x', 'data-cy': 'ph-missing' }),
        placeholder({ course: 'brunch', seed: 'x', 'data-cy': 'ph-unknown' }),
      ),
    );

    ['ph-other', 'ph-null', 'ph-missing', 'ph-unknown'].forEach((name) => {
      dc(name).find('img').should('have.attr', 'src').and('match', fileOf('generic'));
    });
  });

  it('the box it sits in decides its size: the placeholder fills a 200 x 120 box', () => {
    mountApp(
      'en',
      createElement(
        'div',
        { style: { width: 200, height: 120 } },
        placeholder({ course: 'main', seed: 'box', 'data-cy': 'ph-box' }),
      ),
    );

    dc('ph-box').should(($root) => {
      const rect = $root[0]?.getBoundingClientRect();
      expect(rect?.width, 'width').to.equal(200);
      expect(rect?.height, 'height').to.equal(120);
    });
  });
});

describe('PlaceholderPhoto: a phone', () => {
  it('does not overflow horizontally at 360 px, in the longest language, compact or not', () => {
    cy.viewport(360, 640);
    mountApp(
      'bg',
      createElement(
        'div',
        { style: { display: 'grid', gap: 12, padding: 16, width: 328, boxSizing: 'border-box' } },
        createElement(
          'div',
          { style: { height: 180 } },
          placeholder({ course: 'main', seed: 'wide', 'data-cy': 'ph-wide' }),
        ),
        createElement(
          'div',
          { style: { width: 150, height: 110 } },
          placeholder({ course: 'dessert', seed: 'narrow', compact: true, 'data-cy': 'ph-narrow' }),
        ),
      ),
    );

    dc('ph-wide').should('be.visible');
    cy.document().then((doc) => {
      expect(doc.documentElement.scrollWidth, 'page width').to.be.at.most(360);
    });
    dc('ph-narrow').then(($root) => {
      const root = $root[0];
      expect(root?.scrollWidth, 'narrow box content').to.be.at.most((root?.clientWidth ?? 0) + 1);
    });
  });
});
