// seo/serializeJsonLd, seo/schema, seo/SeoHead and NoIndexHead: the JSON-LD text can never close its script tag, the schema
// builders emit the required schema.org fields, and the head tags follow the page meta. Owner: qa-test.
import { createElement } from 'react';
import { renderToString } from 'react-dom/server';
import { JsonLd } from '../../src/seo/JsonLd';
import {
  blogPostingSchema,
  breadcrumbListSchema,
  collectionPageSchema,
  faqPageSchema,
  organizationSchema,
  recipeSchema,
  webSiteSchema,
} from '../../src/seo/schema';
import { NoIndexHead, SeoHead } from '../../src/seo/SeoHead';
import { SEO_INDEXABLE, SITE_ORIGIN } from '../../src/seo/siteConfig';
import { serializeJsonLd } from '../../src/seo/serializeJsonLd';
import { mountApp } from '../support/mountApp';

const LS = String.fromCharCode(0x2028);
const PS = String.fromCharCode(0x2029);

describe('serializeJsonLd', () => {
  it('never contains a raw <, >, & or the U+2028 / U+2029 line separators', () => {
    const text = serializeJsonLd({ a: '<b>&amp;</b>', c: [`x${LS}y`, `x${PS}y`] });

    expect(text).not.to.contain('<');
    expect(text).not.to.contain('>');
    expect(text).not.to.contain('&');
    expect(text).not.to.contain(LS);
    expect(text).not.to.contain(PS);
  });

  it('round-trips through JSON.parse', () => {
    const data = { name: 'Soup <hot> & "tasty"', steps: [`a${LS}b`, `c${PS}d`], n: 3, nested: { ok: true, none: null } };

    expect(JSON.parse(serializeJsonLd(data))).to.deep.equal(data);
  });

  it('undefined becomes null', () => {
    expect(serializeJsonLd(undefined)).to.equal('null');
  });

  it('a string containing a closing script tag stays inert in the rendered script block', () => {
    const data = { name: '</script><script>alert(1)</script>' };
    mountApp('en', createElement(JsonLd, { data }));

    // In the browser JsonLd portals its <script> into <head>; nothing is rendered in place.
    cy.document().should((doc) => {
      const blocks = Array.from(doc.head.querySelectorAll('script[type="application/ld+json"]'));
      expect(blocks, 'one JSON-LD block in <head>').to.have.length(1);
      const html = (blocks[0] as HTMLScriptElement).outerHTML;
      expect(html.match(/<\/script>/g), 'only the closing tag of the block itself').to.have.length(1);
      expect(html).not.to.contain('<script>alert');
      expect(blocks[0]?.textContent).to.equal(serializeJsonLd(data));
      expect(doc.body.querySelector('script[type="application/ld+json"]'), 'nothing rendered in place').to.equal(null);
    });
  });
});

describe('JsonLd in the browser (portalled into <head>)', () => {
  // The server branch (no `document`: the <script> is returned in place and the prerender moves it into <head>) cannot run in a
  // browser; the prerendered pages are asserted in cypress/e2e/redesign-seo.cy.ts and seo-edge.cy.ts.
  it('the script block holds JSON a crawler can parse (no HTML entities inside it)', () => {
    const data = { '@type': 'Recipe', name: 'Soup "tasty" & <hot>' };
    mountApp('en', createElement(JsonLd, { data }));

    cy.document().should((doc) => {
      const body = doc.head.querySelector('script[type="application/ld+json"]')?.textContent ?? '';
      expect(body, 'script body').not.to.equal('');
      expect(body).not.to.match(/&(quot|amp|lt|gt|#x27);/);
      expect(JSON.parse(body)).to.deep.equal(data);
    });
  });

  it('an array of blocks renders as one script with an array body', () => {
    mountApp('en', createElement(JsonLd, { data: [{ '@type': 'A' }, { '@type': 'B' }] }));

    cy.document().should((doc) => {
      const blocks = doc.head.querySelectorAll('script[type="application/ld+json"]');
      expect(blocks).to.have.length(1);
      expect(JSON.parse(blocks[0]?.textContent ?? '')).to.deep.equal([{ '@type': 'A' }, { '@type': 'B' }]);
    });
  });
});

describe('schema builders', () => {
  it('organization and website have the @type, @id and the publisher link', () => {
    const org = organizationSchema({ sameAs: ['https://example.com/ff'] });
    expect(org).to.include({ '@context': 'https://schema.org', '@type': 'Organization', name: 'FridgeFork' });
    expect(org['@id']).to.equal(`${SITE_ORIGIN}/#organization`);
    expect(org.sameAs).to.deep.equal(['https://example.com/ff']);

    const site = webSiteSchema({ searchUrlTemplate: `${SITE_ORIGIN}/en/search?q={search_term_string}`, inLanguage: 'en' });
    expect(site['@type']).to.equal('WebSite');
    expect(site.publisher).to.deep.equal({ '@id': `${SITE_ORIGIN}/#organization` });
    expect((site.potentialAction as Record<string, unknown>)['@type']).to.equal('SearchAction');
  });

  it('breadcrumb positions start at 1 and follow the order', () => {
    const crumbs = breadcrumbListSchema([
      { name: 'Home', url: 'https://x.test/en' },
      { name: 'Mains', url: 'https://x.test/en/course/main' },
      { name: 'Soup', url: 'https://x.test/en/recipes/soup' },
    ]);

    expect(crumbs['@type']).to.equal('BreadcrumbList');
    const items = crumbs.itemListElement as { position: number; name: string; item: string }[];
    expect(items.map((item) => item.position)).to.deep.equal([1, 2, 3]);
    expect(items[2]).to.include({ name: 'Soup', item: 'https://x.test/en/recipes/soup' });
  });

  it('recipeSchema uses HowToStep with positions and the licence', () => {
    const recipe = recipeSchema({
      name: 'Soup',
      url: 'https://x.test/en/recipes/soup',
      authorName: 'Ann',
      license: 'https://creativecommons.org/licenses/by-sa/3.0/',
      ingredients: ['water', 'salt'],
      steps: ['Boil', 'Serve'],
      suitableForDiet: ['VeganDiet'],
    });

    expect(recipe['@type']).to.equal('Recipe');
    expect(recipe.author).to.deep.equal({ '@type': 'Person', name: 'Ann' });
    expect(recipe.license).to.equal('https://creativecommons.org/licenses/by-sa/3.0/');
    expect(recipe.recipeIngredient).to.deep.equal(['water', 'salt']);
    expect(recipe.recipeInstructions).to.deep.equal([
      { '@type': 'HowToStep', position: 1, text: 'Boil' },
      { '@type': 'HowToStep', position: 2, text: 'Serve' },
    ]);
    expect(recipe.suitableForDiet).to.deep.equal(['https://schema.org/VeganDiet']);
  });

  it('recipeSchema falls back to an organization author and omits an absent rating', () => {
    const recipe = recipeSchema({ name: 'Soup', url: 'https://x.test/s', ingredients: [], steps: [] });

    expect(recipe.author).to.deep.equal({ '@type': 'Organization', name: 'FridgeFork' });
    expect(recipe).not.to.have.property('aggregateRating');
    expect(recipe).not.to.have.property('nutrition');
  });

  it('collectionPageSchema has an ItemList whose count equals the items', () => {
    const page = collectionPageSchema({
      url: 'https://x.test/en/cuisine/italian',
      name: 'Italian',
      items: [
        { url: 'https://x.test/a', name: 'A' },
        { url: 'https://x.test/b', name: 'B' },
      ],
    });

    expect(page['@type']).to.equal('CollectionPage');
    const list = page.mainEntity as { '@type': string; numberOfItems: number; itemListElement: { position: number }[] };
    expect(list['@type']).to.equal('ItemList');
    expect(list.numberOfItems).to.equal(2);
    expect(list.itemListElement.map((item) => item.position)).to.deep.equal([1, 2]);
  });

  it('FAQ and blog posting carry their required fields', () => {
    const faq = faqPageSchema([{ question: 'Q?', answer: 'A.' }]);
    expect(faq['@type']).to.equal('FAQPage');
    expect((faq.mainEntity as { name: string }[])[0]).to.deep.include({ name: 'Q?' });

    const post = blogPostingSchema({ headline: 'H', url: 'https://x.test/p', datePublished: '2026-01-02' });
    expect(post['@type']).to.equal('BlogPosting');
    expect(post.dateModified).to.equal('2026-01-02');
    expect(post.author).to.deep.equal({ '@type': 'Organization', name: 'FridgeFork' });
  });
});

describe('SeoHead and NoIndexHead', () => {
  it('renders the title, description, canonical without a trailing slash, hreflang and the social tags', () => {
    mountApp(
      'en',
      createElement(SeoHead, { title: 'About', description: 'About FridgeFork.', path: '/about/', language: 'en', imageAlt: 'Alt text' }),
    );

    cy.document().should((doc) => {
      expect(doc.title).to.equal('About · FridgeFork');
      expect(doc.head.querySelector('meta[name="description"]')?.getAttribute('content')).to.equal('About FridgeFork.');
      expect(doc.head.querySelector('link[rel="canonical"]')?.getAttribute('href')).to.equal(`${SITE_ORIGIN}/en/about`);
      const hreflangs = Array.from(doc.head.querySelectorAll('link[rel="alternate"][hreflang]')).map((link) => link.getAttribute('hreflang'));
      expect(hreflangs).to.have.members(['bg', 'en', 'fi', 'x-default']);
      expect(doc.head.querySelector('meta[property="og:title"]')?.getAttribute('content')).to.equal('About · FridgeFork');
      expect(doc.head.querySelector('meta[property="og:image"]')?.getAttribute('content')).to.match(/^https?:\/\//);
      expect(doc.head.querySelector('meta[property="og:image:alt"]')?.getAttribute('content')).to.equal('Alt text');
      expect(doc.head.querySelector('meta[name="twitter:card"]')?.getAttribute('content')).to.equal('summary_large_image');
    });
  });

  it('limits hreflang to the languages the page exists in', () => {
    mountApp('en', createElement(SeoHead, { title: 'Soup', description: 'd', path: '/recipes/soup', language: 'en', languages: ['bg', 'en'] }));

    cy.document().should((doc) => {
      const hreflangs = Array.from(doc.head.querySelectorAll('link[rel="alternate"][hreflang]')).map((link) => link.getAttribute('hreflang'));
      expect(hreflangs).to.have.members(['bg', 'en', 'x-default']);
    });
  });

  it('robots is noindex,nofollow unless the build is indexable', () => {
    mountApp('en', createElement(SeoHead, { title: 'A', description: 'd', path: '/about', language: 'en' }));

    cy.document().should((doc) => {
      const robots = doc.head.querySelectorAll('meta[name="robots"]');
      expect(robots).to.have.length(1);
      const content = robots[0]?.getAttribute('content') ?? '';
      if (SEO_INDEXABLE) expect(content).to.match(/^index,follow/);
      else expect(content).to.equal('noindex,nofollow');
    });
  });

  it('noindex forces noindex,nofollow', () => {
    mountApp('en', createElement(SeoHead, { title: 'A', description: 'd', path: '/pro', language: 'en', noindex: true }));

    cy.document().should((doc) => {
      expect(doc.head.querySelector('meta[name="robots"]')?.getAttribute('content')).to.equal('noindex,nofollow');
    });
  });

  it('NoIndexHead renders noindex and no canonical', () => {
    mountApp('en', createElement(NoIndexHead, { title: 'Private' }));

    cy.document().should((doc) => {
      expect(doc.head.querySelector('meta[name="robots"]')?.getAttribute('content')).to.equal('noindex,nofollow');
      expect(doc.head.querySelector('link[rel="canonical"]')).to.equal(null);
      expect(doc.title).to.contain('Private');
    });
  });

  it('does not throw under renderToString and emits the tags', () => {
    const html = renderToString(createElement(SeoHead, { title: 'About', description: 'About FridgeFork.', path: '/about', language: 'fi' }));

    expect(html).to.contain('<title>About · FridgeFork</title>');
    expect(html).to.contain('rel="canonical"');
    expect(renderToString(createElement(NoIndexHead, {}))).to.contain('noindex');
  });
});
