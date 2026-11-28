/// <reference types="cypress" />
/// <reference types="@pixsame/cypress-plugin-visual-regression-diff" />
// The recipe card with a photo: the photo fills the media area and the course label moves to a chip at its top left;
// Save stays at the top right. With no photo (or a photo that fails to load) the tinted placeholder with the big course
// label shows instead. The image is a stub (cypress/support/recipePhotos.ts), so no server is involved.
// Visual baselines (desktop and a 360 px phone): create or refresh them only on purpose:
//   npm --prefix web exec cypress -- run --component --spec src/ui/RecipeCard/RecipeCardPhoto.cy.tsx --expose "pluginVisualRegressionUpdateImages=true"
import { LANGS, t } from '../../../cypress/support/i18n';
import { mountApp } from '../../../cypress/support/mountApp';
import { freezeAnimations } from '../../../cypress/support/freezeAnimations';
import { PHOTO_PATH, stubPhotoFails, stubPhotoLoads } from '../../../cypress/support/recipePhotos';
import { RecipeCard } from './RecipeCard';

const MATCH = {
  deterministicRendering: true,
  forceDeviceScaleFactor: true,
  diffConfig: { includeAA: false },
} as const;

const HREF = '/en/recipes/photo-soup';

/** Gives the card a fixed width (the column it sits in on the results page). */
function setCardWidth(width: number, root = 'recipe-card') {
  cy.get(`[data-cy="${root}"]`).invoke('css', 'width', `${width}px`);
}

/** The first element of a jQuery set, or a failure with a readable message. */
function first(set: JQuery, what: string): HTMLElement {
  const element = set[0];
  if (element === undefined) throw new Error(`${what} is not in the DOM`);
  return element;
}

/** Waits until the photo is decoded, so a layout or snapshot never catches an image that is still loading. */
function photoDecoded(root = 'recipe-card') {
  cy.get(`[data-cy="${root}-photo"]`).should(($img) => {
    expect((first($img, 'the photo') as HTMLImageElement).naturalWidth, 'decoded photo width').to.be.greaterThan(0);
  });
}

/** The chip's left edge is left of Save and the two boxes do not overlap; both are inside the media box. */
function expectChipLeftOfSave(root = 'recipe-card') {
  cy.get(`[data-cy="${root}-course"]`).then(($chip) => {
    cy.get(`[data-cy="${root}-save"]`).then(($save) => {
      const chipElement = first($chip, 'the course chip');
      const chip = chipElement.getBoundingClientRect();
      const save = first($save, 'the Save button').getBoundingClientRect();
      const media = chipElement.parentElement;
      if (!media) throw new Error('the course chip has no media box');
      const box = media.getBoundingClientRect();

      expect(chip.left, 'chip is inside the media box (left)').to.be.at.least(box.left - 0.5);
      expect(save.right, 'Save is inside the media box (right)').to.be.at.most(box.right + 0.5);
      expect(chip.right, 'chip ends before Save starts (no overlap)').to.be.at.most(save.left + 0.5);
      expect(chip.left, 'chip is on the left').to.be.lessThan(save.left);
    });
  });
}

describe('RecipeCard with a photo', () => {
  LANGS.forEach((lang) => {
    it(`${lang}: the photo and the course chip show, and no placeholder`, () => {
      stubPhotoLoads();
      mountApp(lang, <RecipeCard title="Photo soup" href={HREF} course="main" imageUrl={PHOTO_PATH} totalMinutes={25} />);

      cy.wait('@photo');
      cy.get('[data-cy="recipe-card-photo"]')
        .should('be.visible')
        .and('have.attr', 'src', PHOTO_PATH)
        .and('have.attr', 'alt', 'Photo soup');
      cy.get('[data-cy="recipe-card-course"]').should('be.visible').and('have.text', t(lang, 'course.main'));
      cy.get('[data-cy="recipe-card-no-photo"]').should('not.exist');
    });
  });

  it('the chip shows the course in its own language, for every course', () => {
    const courses = ['starter', 'main', 'dessert', 'side'] as const;
    stubPhotoLoads();
    // Each mount replaces the previous one.
    courses.forEach((course) => {
      mountApp('fi', <RecipeCard title="Soup" href={HREF} course={course} imageUrl={PHOTO_PATH} />);
      cy.get('[data-cy="recipe-card-course"]').should('have.text', t('fi', `course.${course}`));
    });
  });

  it('the chip sits left and Save sits right in the full card, at a 200 px width', () => {
    stubPhotoLoads();
    mountApp('en', <RecipeCard title="Photo soup" href={HREF} course="main" imageUrl={PHOTO_PATH} onToggleSave={cy.stub()} />);
    setCardWidth(200);

    cy.wait('@photo');
    photoDecoded();
    expectChipLeftOfSave();
  });

  it('the chip sits left and Save sits right in the compact card, at a 200 px width', () => {
    stubPhotoLoads();
    mountApp(
      'en',
      <RecipeCard
        title="Photo soup"
        href={HREF}
        course="main"
        imageUrl={PHOTO_PATH}
        variant="compact"
        onToggleSave={cy.stub()}
      />,
    );
    setCardWidth(200);

    cy.wait('@photo');
    photoDecoded();
    expectChipLeftOfSave();
  });

  it('a photo that fails to load falls back to the placeholder: no photo, no chip', () => {
    stubPhotoFails();
    mountApp('en', <RecipeCard title="Photo soup" href={HREF} course="dessert" imageUrl={PHOTO_PATH} />);

    cy.wait('@photo');
    cy.get('[data-cy="recipe-card-no-photo"]').should('be.visible').and('contain.text', t('en', 'course.dessert'));
    cy.get('[data-cy="recipe-card-photo"]').should('not.exist');
    cy.get('[data-cy="recipe-card-course"]').should('not.exist');
  });

  it('a card with no imageUrl shows the placeholder with the big course label, and no photo or chip', () => {
    mountApp('en', <RecipeCard title="Soup" href={HREF} course="starter" />);

    cy.get('[data-cy="recipe-card-no-photo"]').should('be.visible').and('contain.text', t('en', 'course.starter'));
    cy.get('[data-cy="recipe-card-photo"]').should('not.exist');
    cy.get('[data-cy="recipe-card-course"]').should('not.exist');
  });

  it('a null imageUrl is the same as no photo', () => {
    mountApp('en', <RecipeCard title="Soup" href={HREF} course="side" imageUrl={null} />);

    cy.get('[data-cy="recipe-card-no-photo"]').should('be.visible');
    cy.get('[data-cy="recipe-card-photo"]').should('not.exist');
  });
});

describe('RecipeCard photo visual baselines', () => {
  it('a card with a photo, desktop', () => {
    stubPhotoLoads();
    cy.viewport(1000, 800);
    mountApp(
      'en',
      <RecipeCard
        title="Photo soup"
        href={HREF}
        course="main"
        imageUrl={PHOTO_PATH}
        totalMinutes={25}
        servings={4}
        difficulty="easy"
        onToggleSave={cy.stub()}
      />,
    );
    setCardWidth(320);

    cy.wait('@photo');
    photoDecoded();
    freezeAnimations();
    cy.get('[data-cy="recipe-card"]').matchImage(MATCH);
  });

  it('a card with a photo, 360 px phone', () => {
    stubPhotoLoads();
    cy.viewport(360, 800);
    mountApp(
      'en',
      <RecipeCard
        title="Photo soup"
        href={HREF}
        course="main"
        imageUrl={PHOTO_PATH}
        totalMinutes={25}
        servings={4}
        difficulty="easy"
        onToggleSave={cy.stub()}
      />,
    );
    setCardWidth(328);

    cy.wait('@photo');
    photoDecoded();
    freezeAnimations();
    cy.get('[data-cy="recipe-card"]').matchImage(MATCH);
  });
});
