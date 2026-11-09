/// <reference types="cypress" />
// The photos of the About and Contact pages (visual-regression-cypress skill): every photo loads from /images/about or
// /images/contact and has its translated alt text in bg, en and fi; the "How does FridgeFork work?" section shows the
// app photo beside the steps; and visual baselines of the About hero, the How section (desktop and phone), the
// "More than a recipe app" cards, the closing block, the Contact hero and the partner photos.
// Baselines live in __image_snapshots__. Create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec cypress/component/AboutContactPhotosVisual.cy.ts --expose "pluginVisualRegressionUpdateImages=true"
import { createElement } from 'react';
import { AboutPage } from '../../src/features/about/AboutPage';
import { ContactPage } from '../../src/features/contact/ContactPage';
import { dc } from '../support/dc';
import { freezeAnimations } from '../support/freezeAnimations';
import { LANGS, t, type Lang } from '../support/i18n';
import { mountConnected } from '../support/mountConnected';
import { loadPublicPhotos, stubPublicPhotos } from '../support/publicPhotos';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const DESKTOP = 1280;
const PHONE = 390;

/** data-cy of each photo, its file and its alt-text key. */
const ABOUT_PHOTOS = [
  ['about-hero-image', '/images/about/hero-cooking.webp', 'about.hero.imageAlt'],
  ['about-mission-image', '/images/about/mission-fridge.webp', 'about.mission.imageAlt'],
  ['about-how-image', '/images/about/how-fridgefork-app.webp', 'about.how.imageAlt'],
  ['about-scenario-shopping-image', '/images/about/beyond-shopping.webp', 'about.beyond.cards.shopping.imageAlt'],
  ['about-scenario-restaurants-image', '/images/about/beyond-restaurants.webp', 'about.beyond.cards.restaurants.imageAlt'],
  ['about-scenario-brands-image', '/images/about/beyond-brands.webp', 'about.beyond.cards.brands.imageAlt'],
  ['about-closing-image', '/images/about/closing-dinner-together.webp', 'about.closing.imageAlt'],
] as const;

const CONTACT_PHOTOS = [
  ['contact-hero-image', '/images/contact/hero-cafe.webp', 'contact.hero.imageAlt'],
  ['contact-support-image', '/images/contact/support-get-in-touch.webp', 'contact.support.imageAlt'],
  ['contact-partners-photo-stores', '/images/contact/partners-stores.webp', 'contact.partners.photos.stores'],
  ['contact-partners-photo-restaurants', '/images/contact/partners-restaurants.webp', 'contact.partners.photos.restaurants'],
  ['contact-partners-photo-delivery', '/images/contact/partners-delivery.webp', 'contact.partners.photos.delivery'],
  ['contact-partners-photo-together', '/images/contact/partners-together.webp', 'contact.partners.photos.together'],
] as const;

/**
 * The component dev server does not serve web/public at the root, so the site photos are answered from the real files
 * (support/publicPhotos.ts). Read before every test, so each test starts with its photos in place.
 */
beforeEach(() => {
  loadPublicPhotos([...ABOUT_PHOTOS, ...CONTACT_PHOTOS].map(([, src]) => src));
  stubPublicPhotos();
});

function mountPage(lang: Lang, page: 'about' | 'contact', width: number) {
  cy.viewport(width, 900);
  mountConnected(lang, createElement(page === 'about' ? AboutPage : ContactPage), {
    route: { path: `/:lang/${page}`, entry: `/${lang}/${page}` },
  });
  dc(`${page}-page`).should('be.visible');
  freezeAnimations();
}

/** Scrolls the photo into view (the lazy ones load only then) and waits until it has loaded. */
function expectPhotoLoaded(name: string) {
  dc(name).scrollIntoView();
  dc(name).should(($img) => {
    const img = $img[0] as HTMLImageElement;
    expect(img.complete && img.naturalWidth, `${name} has loaded`).to.be.greaterThan(0);
  });
}

function expectPhotos(lang: Lang, photos: ReadonlyArray<readonly [string, string, string]>) {
  photos.forEach(([name, src, altKey]) => {
    dc(name).should('have.attr', 'src', src);
    dc(name).should('have.attr', 'alt', t(lang, altKey));
    expectPhotoLoaded(name);
  });
}

/** Loads every photo of the region first, so the snapshot never catches an empty frame. */
function snapshot(region: string, photos: string[]) {
  photos.forEach(expectPhotoLoaded);
  dc(region).scrollIntoView();
  dc(region).matchImage(MATCH);
}

describe('About and Contact page photos', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: every About photo loads with its translated alt text`, () => {
      mountPage(lang, 'about', DESKTOP);
      expectPhotos(lang, ABOUT_PHOTOS);
    });

    it(`${lang}: every Contact photo loads with its translated alt text`, () => {
      mountPage(lang, 'contact', DESKTOP);
      expectPhotos(lang, CONTACT_PHOTOS);
    });
  });

  it('the How section puts the app photo beside the steps on a desktop and below them on a phone', () => {
    mountPage('en', 'about', DESKTOP);
    expectPhotoLoaded('about-how-image');
    dc('about-steps').then(($steps) => {
      const steps = $steps[0]!.getBoundingClientRect();
      dc('about-how-image').should(($img) => {
        const img = $img[0]!.getBoundingClientRect();
        expect(img.left, 'photo starts right of the steps').to.be.gte(steps.right);
      });
    });

    mountPage('en', 'about', PHONE);
    expectPhotoLoaded('about-how-image');
    dc('about-steps').then(($steps) => {
      const steps = $steps[0]!.getBoundingClientRect();
      dc('about-how-image').should(($img) => {
        expect($img[0]!.getBoundingClientRect().top, 'photo starts below the steps').to.be.gte(steps.bottom);
      });
    });
  });
});

describe('About and Contact page photos visual baselines', () => {
  it('About hero on a desktop', () => {
    mountPage('en', 'about', DESKTOP);
    snapshot('about-hero', ['about-hero-image']);
  });

  it('About How section on a desktop: the steps in two columns beside the app photo', () => {
    mountPage('en', 'about', DESKTOP);
    snapshot('about-how', ['about-how-image']);
  });

  it('About How section on a 390 px phone: the photo below the steps', () => {
    mountPage('en', 'about', PHONE);
    snapshot('about-how', ['about-how-image']);
  });

  it('About "More than a recipe app" cards with their photos on a desktop', () => {
    mountPage('en', 'about', DESKTOP);
    snapshot('about-scenarios', ['about-scenario-shopping-image', 'about-scenario-restaurants-image', 'about-scenario-brands-image']);
  });

  it('About closing block with its photo on a desktop', () => {
    mountPage('en', 'about', DESKTOP);
    snapshot('about-closing', ['about-closing-image']);
  });

  it('Contact hero on a desktop', () => {
    mountPage('en', 'contact', DESKTOP);
    snapshot('contact-hero', ['contact-hero-image']);
  });

  it('Contact partner photos: four in a row on a desktop', () => {
    mountPage('en', 'contact', DESKTOP);
    snapshot('contact-partners-photos', CONTACT_PHOTOS.slice(2).map(([name]) => name));
  });

  it('Contact partner photos: two by two on a 390 px phone (Finnish alt texts)', () => {
    mountPage('fi', 'contact', PHONE);
    snapshot('contact-partners-photos', CONTACT_PHOTOS.slice(2).map(([name]) => name));
  });
});
