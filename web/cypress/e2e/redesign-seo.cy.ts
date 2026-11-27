// SEO round, end to end: the head of an indexable recipe, a gotvach.bg recipe, the recipe hubs and the SnapMyFridge landing.
// Indexable recipes of the E2E seed are Kaggle, Admin and User; gotvach.bg ones are roasted-pepper-salad, stuffed-peppers and
// baked-apples (E2eSeedData.cs). The web build of the E2E run is made with VITE_SEO_INDEXABLE=true (e2e-local.ps1).
import { POTATO_EGG_RECIPE } from '../support/e2eData';
import { expectIndexable, expectNoIndex, expectOneJsonLdGraph, expectOneTitleAndDescription, jsonLdBlocks, jsonLdNode } from '../support/head';
import { LANGS } from '../support/i18n';

const GOTVACH_SLUGS = ['roasted-pepper-salad', 'stuffed-peppers', 'baked-apples'] as const;

describe('A gotvach.bg recipe (not indexable)', () => {
  GOTVACH_SLUGS.forEach((slug) => {
    it(`${slug}: opens for a guest; noindex,nofollow, no canonical, no hreflang and no JSON-LD`, () => {
      cy.visit(`/bg/recipes/${slug}`);

      cy.dataCy('recipe-page').should('be.visible');
      cy.dataCy('recipe-title').should('be.visible');
      expectNoIndex();
      cy.get('link[rel="canonical"]').should('not.exist');
      cy.get('link[rel="alternate"][hreflang]').should('not.exist');
      cy.get('script[type="application/ld+json"]').should('not.exist');
      cy.get('head title').should('have.length', 1);
    });
  });

  it('the page carries a followed source link to gotvach.bg and no licence link', () => {
    cy.visit('/bg/recipes/stuffed-peppers');
    cy.dataCy('recipe-attribution-source').should('have.attr', 'href').and('contain', 'gotvach.bg');
    cy.dataCy('recipe-attribution-source').should('have.attr', 'rel').and('not.contain', 'nofollow');
    cy.dataCy('recipe-attribution-licence').should('not.exist');
  });
});

describe('A Kaggle recipe (indexable)', () => {
  const slug = POTATO_EGG_RECIPE.slug;

  it('has a canonical, hreflang alternates, a Recipe and a BreadcrumbList JSON-LD that parse, with the licence', () => {
    cy.visit(`/en/recipes/${slug}`);
    cy.dataCy('recipe-page').should('be.visible');

    expectIndexable();
    cy.get('link[rel="canonical"]').should('have.length', 1).and('have.attr', 'href').and('match', new RegExp(`/en/recipes/${slug}$`));
    cy.get('link[rel="alternate"][hreflang="en"]').should('have.length', 1);
    cy.get('link[rel="alternate"][hreflang="bg"]').should('have.length', 1);
    expectOneTitleAndDescription();

    expectOneJsonLdGraph();
    jsonLdBlocks().then((blocks) => {
      const recipe = jsonLdNode(blocks, 'Recipe');
      expect(recipe, 'Recipe JSON-LD').to.exist;
      expect(recipe!.name, 'name').to.eq(POTATO_EGG_RECIPE.titles.en);
      expect(String(recipe!.license ?? ''), 'licence').to.match(/^https?:\/\//);
      expect(recipe!.recipeInstructions, 'steps').to.be.an('array').that.is.not.empty;
      expect(recipe!.aggregateRating, 'no rating').to.be.undefined;
      expect(recipe!.nutrition, 'no nutrition').to.be.undefined;
      expect(jsonLdNode(blocks, 'WebPage'), 'WebPage').to.exist;
      const breadcrumb = jsonLdNode(blocks, 'BreadcrumbList');
      expect(breadcrumb, 'BreadcrumbList JSON-LD').to.exist;
      const items = breadcrumb!.itemListElement as { position: number }[];
      expect(items[0]!.position, 'positions start at 1').to.eq(1);
    });
  });

  it('shows the breadcrumb, "Updated" and the related row of up to six recipes, never itself', () => {
    cy.visit(`/en/recipes/${slug}`);

    cy.dataCy('recipe-breadcrumb').should('be.visible');
    cy.dataCy('recipe-updated').should('be.visible').invoke('text').should('not.be.empty');
    cy.dataCy('recipe-related').should('be.visible');
    cy.dataCy('recipe-related-ticket').should('have.length.within', 1, 6);
    cy.dataCy('recipe-related-ticket-link').each(($link) => {
      expect($link.attr('href')).not.to.eq(`/en/recipes/${slug}`);
    });
  });

  it('the attribution is the licence link', () => {
    cy.visit(`/en/recipes/${slug}`);
    cy.dataCy('recipe-attribution-licence').should('have.attr', 'href').and('match', /^https:\/\//);
    cy.dataCy('recipe-attribution-licence').should('have.attr', 'rel').and('contain', 'noopener');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the canonical points at the language the page is shown in`, () => {
      cy.visit(`/${lang}/recipes/${slug}`);
      cy.dataCy('recipe-page').should('be.visible');
      cy.get('link[rel="canonical"]').should('have.attr', 'href').and('match', new RegExp(`/${lang}/recipes/${slug}$`));
    });
  });
});

describe('Recipe hubs', () => {
  // The seed has at most 10 indexable EN recipes per hub (page size 48), so the real API has no second page. The browse answer
  // is therefore stubbed from the real one: the same items, but a totalCount of 300 (7 pages, enough for the page index, which
  // needs more than 5) and the page echoed. The head, pager and links under test are all front-end rules.
  it('a hub with a second page (stubbed total): page 1 has the bare canonical, page 2 has ?page=2, and the pager links are real', () => {
    cy.intercept({ method: 'GET', pathname: '/api/v1/recipes/browse' }, (req) => {
      const page = Number(new URL(req.url).searchParams.get('page') ?? '1');
      delete req.headers['if-none-match'];
      req.url = req.url.replace(/([?&])page=\d+/, '$1page=1');
      req.continue((res) => {
        const body = res.body as { page: number; totalCount: number };
        body.page = page;
        body.totalCount = 300;
      });
    }).as('browse');

    cy.visit('/en/recipes/cuisine/bulgarian');
    cy.dataCy('hub-cuisine-page').should('be.visible');
    cy.get('link[rel="canonical"]').should('have.length', 1).and('have.attr', 'href').and('match', /\/en\/recipes\/cuisine\/bulgarian$/);
    cy.dataCy('hub-next').should('have.attr', 'href', '/en/recipes/cuisine/bulgarian?page=2');
    cy.dataCy('hub-page-2').should('have.attr', 'href', '/en/recipes/cuisine/bulgarian?page=2');
    cy.dataCy('hub-sibling').should('have.length.greaterThan', 0);

    // The full page index is plain links in the DOM even while the <details> is closed (crawlable).
    cy.dataCy('hub-page-index').should('exist');
    cy.dataCy('hub-index-page').should('have.length', 6);
    cy.dataCy('hub-index-page').first().should('have.attr', 'href', '/en/recipes/cuisine/bulgarian?page=2');
    cy.dataCy('hub-index-page').last().should('have.attr', 'href', '/en/recipes/cuisine/bulgarian?page=7');

    cy.dataCy('hub-next').click();
    cy.location('search').should('eq', '?page=2');
    cy.dataCy('hub-page-current').should('have.text', '2');
    cy.get('link[rel="canonical"]').should('have.length', 1).and('have.attr', 'href').and('match', /\/en\/recipes\/cuisine\/bulgarian\?page=2$/);
    cy.dataCy('hub-prev').should('have.attr', 'href', '/en/recipes/cuisine/bulgarian');
    expectOneTitleAndDescription();
  });

  ['?page=999', '?page=abc', '?page=0'].forEach((query) => {
    it(`a bulgarian hub with ${query} is a 404 with noindex`, () => {
      cy.visit(`/en/recipes/cuisine/bulgarian${query}`);
      cy.dataCy('not-found').should('be.visible');
      expectNoIndex();
      cy.get('link[rel="canonical"]').should('not.exist');
    });
  });

  it('an unknown cuisine and an unknown course are 404s with noindex', () => {
    cy.visit('/en/recipes/cuisine/atlantis');
    cy.dataCy('not-found').should('be.visible');
    expectNoIndex();
    cy.visit('/en/recipes/course/brunchish');
    cy.dataCy('not-found').should('be.visible');
    expectNoIndex();
  });

  it('a course hub lists tickets and links to the fridge', () => {
    cy.visit('/en/recipes/course/main');
    cy.dataCy('hub-course-page').should('be.visible');
    cy.dataCy('hub-recipe').should('have.length.greaterThan', 0);
    cy.dataCy('hub-fridge-cta').should('have.attr', 'href', '/en/fridge');
    expectOneJsonLdGraph();
    jsonLdBlocks().then((blocks) => {
      const collection = jsonLdNode(blocks, 'CollectionPage');
      expect(collection, 'CollectionPage JSON-LD').to.exist;
      // The ItemList is the CollectionPage's mainEntity (nested, not a top-level graph node).
      const list = collection!.mainEntity as { '@type': string; numberOfItems: number; itemListElement: unknown[] };
      expect(list['@type'], 'ItemList mainEntity').to.eq('ItemList');
      expect(list.itemListElement, 'list items').to.have.length.greaterThan(0);
      expect(list.numberOfItems, 'numberOfItems matches the list').to.eq(list.itemListElement.length);
      expect(jsonLdNode(blocks, 'BreadcrumbList'), 'BreadcrumbList JSON-LD').to.exist;
    });
  });

  it('the hub grid items open recipe pages', () => {
    cy.visit('/en/recipes/course/main');
    cy.dataCy('hub-recipe-link').first().click();
    cy.location('pathname').should('match', /^\/en\/recipes\/[a-z0-9-]+$/);
    cy.dataCy('recipe-page').should('be.visible');
  });
});

describe('While the site is closed, the public SEO pages stay reachable', () => {
  beforeEach(() => {
    cy.intercept('GET', '/api/v1/site-status', { body: { isPublic: false, catalogueReady: true } }).as('siteStatus');
  });

  LANGS.forEach((lang) => {
    it(`/${lang}/snap-my-fridge renders the SnapMyFridge landing, not Coming soon`, () => {
      cy.visit(`/${lang}/snap-my-fridge`);
      cy.wait('@siteStatus');
      cy.dataCy('snap-landing-page').should('be.visible');
      cy.dataCy('snap-landing-title').should('be.visible');
      cy.dataCy('coming-soon').should('not.exist');
    });
  });

  it('a recipe hub renders while the site is closed', () => {
    cy.visit('/en/recipes/cuisine/bulgarian');
    cy.wait('@siteStatus');
    cy.dataCy('hub-cuisine-page').should('be.visible');
    cy.dataCy('coming-soon').should('not.exist');
  });

  it('the blog index renders while the site is closed', () => {
    cy.visit('/en/blog');
    cy.wait('@siteStatus');
    cy.dataCy('blog-page').should('be.visible');
    cy.dataCy('coming-soon').should('not.exist');
  });
});

describe('The home page', () => {
  it('has one JSON-LD graph with WebPage and WebApplication', () => {
    cy.visit('/en');
    cy.get('head title').should('have.length', 1);
    expectOneJsonLdGraph();
    jsonLdBlocks().then((blocks) => {
      expect(jsonLdNode(blocks, 'WebPage'), 'WebPage JSON-LD').to.exist;
      expect(jsonLdNode(blocks, 'WebApplication'), 'WebApplication JSON-LD').to.exist;
    });
  });
});

describe('The SnapMyFridge landing', () => {
  it('has a canonical, six FAQ items matching the FAQ JSON-LD, and a CTA to the fridge for a guest', () => {
    cy.visit('/en/snap-my-fridge');
    cy.dataCy('snap-landing-page').should('be.visible');
    cy.get('link[rel="canonical"]').should('have.length', 1).and('have.attr', 'href').and('match', /\/en\/snap-my-fridge$/);
    cy.dataCy('snap-landing-faq-item').should('have.length', 6);
    expectOneJsonLdGraph();
    jsonLdBlocks().then((blocks) => {
      expect(jsonLdNode(blocks, 'WebPage'), 'WebPage JSON-LD').to.exist;
      expect(jsonLdNode(blocks, 'BreadcrumbList'), 'BreadcrumbList JSON-LD').to.exist;
      const faq = jsonLdNode(blocks, 'FAQPage');
      expect(faq, 'FAQPage JSON-LD').to.exist;
      expect(faq!.mainEntity as unknown[], 'FAQ questions').to.have.length(6);
    });
    cy.dataCy('snap-landing-cta').first().should('have.attr', 'href', '/en/fridge');
    expectOneTitleAndDescription();
  });

  LANGS.forEach((lang) => {
    it(`/${lang}: the page is in the route's language`, () => {
      cy.visit(`/${lang}/snap-my-fridge`);
      cy.dataCy('snap-landing-title').should('be.visible');
      cy.get('html').should('have.attr', 'lang', lang);
    });
  });
});
