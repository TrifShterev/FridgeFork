// The blog, end to end: 62 published articles (20 shared ids in en/bg/fi plus one market-only article each in bg and fi),
// none a draft. The article list is read from web/content/blog at config time (cypress.config.ts,
// Cypress.expose('blogFacts')); nothing here hard-codes it except the two market-only ids and the BG gotvach.bg exception named
// in the content plan. The web build of the E2E run is made with VITE_SEO_INDEXABLE=true (e2e-local.ps1). Owner: qa-test.
import { jsonLdBlocks, jsonLdNode } from '../support/head';
import { LANGS, type Lang } from '../support/i18n';
import { recipeWith } from '../support/recipeFixtures';
import bg from '../../src/i18n/bg.json';
import fi from '../../src/i18n/fi.json';

interface BlogFact {
  id: string;
  lang: Lang;
  slug: string;
  title: string;
  pillar: boolean;
  draft: boolean;
  table: boolean;
  list: boolean;
  inlineCta: boolean;
  faq: number;
  date: string;
  updated: string;
  pillarOf: string;
}

const FACTS = (Cypress.expose('blogFacts') as BlogFact[] | undefined) ?? [];
const PUBLISHED = FACTS.filter((fact) => !fact.draft);
const PAGE_SIZE = 12;
/** The only articles written in one language (the market articles), by id. */
const MARKET_IDS = { bg: 'bulgarian-classics-from-your-fridge', fi: 'finnish-classics-from-your-fridge' } as const;
/** The one article that may link gotvach.bg recipes (E3-BG). */
const GOTVACH_EXCEPTION = 'bulgarski-klasiki-ot-hladilnika';

/** The B2B articles (G1, G2, G3) that belong to the manage-restaurant-kitchens main article. */
const BUSINESS_IDS = ['kitchen-features-for-food-businesses', 'from-shopping-list-to-local-markets-and-suppliers', 'connect-local-food-markets-to-fridgefork'];

const inLang = (lang: Lang): BlogFact[] => PUBLISHED.filter((fact) => fact.lang === lang);
const versions = (id: string): BlogFact[] => PUBLISHED.filter((fact) => fact.id === id);
const ids = [...new Set(PUBLISHED.map((fact) => fact.id))];
const sharedIds = ids.filter((id) => versions(id).length > 1);
const marketIds = ids.filter((id) => versions(id).length === 1);
const first = (lang: Lang, predicate: (fact: BlogFact) => boolean = () => true): BlogFact => {
  const fact = inLang(lang).find(predicate);
  if (!fact) throw new Error(`No ${lang} article matches`);
  return fact;
};
const articlePath = (fact: BlogFact): string => `/${fact.lang}/blog/${fact.slug}`;

describe('The content under test', () => {
  it('is 62 published articles: 20 shared ids in en, bg and fi plus one market article each in bg and fi', () => {
    expect(FACTS, 'articles on disk').to.have.length(62);
    expect(PUBLISHED, 'published (draft: false)').to.have.length(62);
    expect(inLang('en')).to.have.length(20);
    expect(inLang('bg')).to.have.length(21);
    expect(inLang('fi')).to.have.length(21);
    expect(sharedIds).to.have.length(20);
    sharedIds.forEach((id) => expect(versions(id).map((fact) => fact.lang).sort(), id).to.deep.eq(['bg', 'en', 'fi']));
    expect(marketIds.sort()).to.deep.eq([MARKET_IDS.bg, MARKET_IDS.fi].sort());
    PUBLISHED.forEach((fact) => expect(fact.draft).to.eq(false));
  });

  it('has the three business articles in en, bg and fi, published, under the manage-restaurant-kitchens main article', () => {
    BUSINESS_IDS.forEach((id) => {
      expect(versions(id).map((fact) => fact.lang).sort(), id).to.deep.eq(['bg', 'en', 'fi']);
      versions(id).forEach((fact) => {
        expect(fact.draft, `${id} ${fact.lang} draft`).to.eq(false);
        expect(fact.pillarOf, `${id} ${fact.lang} pillar`).to.eq('manage-restaurant-kitchens');
      });
    });
  });
});

describe('The blog index', () => {
  LANGS.forEach((lang) => {
    describe(lang, () => {
      const rest = inLang(lang).filter((fact) => !fact.pillar);
      const featured = inLang(lang).filter((fact) => fact.pillar);
      const pages = Math.max(1, Math.ceil(rest.length / PAGE_SIZE));

      it(`page 1 shows ${String(featured.length)} main articles and ${String(Math.min(PAGE_SIZE, rest.length))} cards, only ${lang} articles`, () => {
        cy.visit(`/${lang}/blog`);
        cy.dataCy('blog-page').should('be.visible');
        cy.dataCy('blog-featured-card').should('have.length', featured.length);
        cy.dataCy('blog-card').should('have.length', Math.min(PAGE_SIZE, rest.length));
        const own = new Set(inLang(lang).map((fact) => fact.slug));
        cy.get('[data-cy="blog-featured-card-link"], [data-cy="blog-card-link"]').each(($link) => {
          const match = /^\/(bg|en|fi)\/blog\/([^/?#]+)$/.exec($link.attr('href') ?? '');
          expect(match, `card href ${$link.attr('href') ?? ''}`).to.not.be.null;
          expect(match?.[1]).to.eq(lang);
          expect(own.has(decodeURIComponent(match?.[2] ?? '')), `${match?.[2] ?? ''} is a ${lang} article`).to.eq(true);
        });
      });

      it(`has ${String(pages)} page(s) and the pager appears only when there is more than one`, () => {
        cy.visit(`/${lang}/blog`);
        if (pages > 1) {
          cy.dataCy('blog-pager').should('be.visible');
          cy.dataCy('blog-card-link').first().should('be.visible');
          // The old query form redirects on the client to the path form (the edge does the 301, see seo-edge).
          cy.visit(`/${lang}/blog?page=2`);
          cy.location('pathname').should('eq', `/${lang}/blog/page/2`);
          cy.location('search').should('eq', '');
          cy.dataCy('blog-card').should('have.length', Math.min(PAGE_SIZE, rest.length - PAGE_SIZE));
        } else {
          cy.dataCy('blog-pager').should('not.exist');
        }
      });
    });
  });
});

describe('Every article (structure, links, JSON-LD)', () => {
  PUBLISHED.forEach((fact) => {
    it(`${fact.lang}/${fact.slug}`, () => {
      cy.visit(articlePath(fact));
      cy.dataCy('blog-post').should('be.visible');
      cy.dataCy('blog-title').should('have.text', fact.title);

      // Contents links point at heading ids that exist in the body.
      cy.dataCy('blog-contents-list')
        .find('a')
        .each(($link) => {
          const href = $link.attr('href') ?? '';
          expect(href).to.match(/^#[^\s#]+$/);
          cy.dataCy('blog-body').find(`[id="${CSS.escape(href.slice(1))}"]`).should('have.length', 1);
        });

      // External links: https and rel noopener noreferrer. Gotvach.bg only in the one exception, and then nofollow.
      cy.dataCy('blog-post').then(($post) => {
        $post.find('a[href^="http"]').each((_index, a) => {
          expect(a.getAttribute('href'), 'external link is https').to.match(/^https:\/\//);
          expect(a.getAttribute('rel') ?? '', `rel of ${a.getAttribute('href') ?? ''}`).to.contain('noopener').and.contain('noreferrer');
        });
      });
      // No gotvach.bg link in the article (its recipe cards come from the API, which the E2E seed has no blog recipes for: the
      // card links are tested with stubbed recipes below). The E3-BG article is the only one allowed to link gotvach.bg.
      if (fact.slug !== GOTVACH_EXCEPTION) {
        cy.dataCy('blog-post').then(($post) => {
          expect($post.find('a[href*="gotvach.bg"]').length, 'no gotvach.bg link outside the exception').to.eq(0);
        });
      }
      // Internal blog links (body, related cards, breadcrumbs) never point at a missing article.
      const own = new Set(inLang(fact.lang).map((entry) => entry.slug));
      cy.get(`[data-cy="blog-post"] a[href^="/${fact.lang}/blog/"]`).each(($a) => {
        const slug = decodeURIComponent(($a.attr('href') ?? '').replace(`/${fact.lang}/blog/`, '').split(/[?#]/)[0] ?? '');
        if (slug === '') return;
        expect(own.has(slug), `${$a.attr('href') ?? ''} exists`).to.eq(true);
      });
      cy.get('[data-cy="blog-post"] a[href^="/"]').each(($a) => {
        expect($a.attr('href'), 'internal link keeps the language').to.match(new RegExp(`^/(${fact.lang}|api)(/|$|#|\\?)|^/#`));
      });

      // Every image has a size and an alt attribute.
      cy.get('[data-cy="blog-post"] img').each(($img) => {
        expect($img.attr('width'), `width of ${$img.attr('src') ?? ''}`).to.match(/^\d+$/);
        expect($img.attr('height'), `height of ${$img.attr('src') ?? ''}`).to.match(/^\d+$/);
        expect($img[0]?.hasAttribute('alt'), `alt of ${$img.attr('src') ?? ''}`).to.eq(true);
      });

      // JSON-LD: BlogPosting + FAQPage, in one head graph, matching the visible text.
      cy.get('head script[type="application/ld+json"]').should('have.length', 1);
      jsonLdBlocks().then((nodes) => {
        const posting = jsonLdNode(nodes, 'BlogPosting');
        expect(posting, 'BlogPosting').to.not.be.undefined;
        expect(posting?.headline).to.eq(fact.title);
        expect(posting?.inLanguage).to.eq(fact.lang);
        expect(String(posting?.datePublished)).to.eq(fact.date);
        expect(String(posting?.dateModified)).to.eq(fact.updated);
        const faqNode = jsonLdNode(nodes, 'FAQPage') as { mainEntity?: { name: string; acceptedAnswer: { text: string } }[] } | undefined;
        if (fact.faq > 0) {
          expect(faqNode, 'FAQPage').to.not.be.undefined;
          const entries = faqNode?.mainEntity ?? [];
          expect(entries).to.have.length(fact.faq);
          cy.dataCy('blog-faq-item').should('have.length', fact.faq);
          cy.dataCy('blog-faq-item').each(($item, index) => {
            expect($item.find('summary').text().trim()).to.eq(entries[index]?.name.trim());
            expect($item.find('p').text().trim()).to.eq(entries[index]?.acceptedAnswer.text.trim());
          });
        }
      });

      // The head: self canonical, indexable.
      cy.get('head link[rel="canonical"]').should('have.length', 1).and('have.attr', 'href').and('contain', articlePath(fact));
      cy.get('head meta[name="robots"]').each(($meta) => expect($meta.attr('content')).not.to.contain('noindex'));
    });
  });
});

describe('Recipe cards under an article (stubbed recipes)', () => {
  /** Answers GET /api/v1/recipes/{slug} for every slug with a recipe of the given source. */
  function stubRecipes(source: 'gotvach' | 'kaggle'): void {
    cy.intercept({ method: 'GET', pathname: /^\/api\/v1\/recipes\/[^/]+$/ }, (req) => {
      const slug = decodeURIComponent(new URL(req.url).pathname.split('/').pop() ?? '');
      // Not a recipe: the facets (and any other collection endpoint) go to the real API.
      if (['facets', 'browse', 'sitemap-feed'].includes(slug)) {
        req.continue();
        return;
      }
      req.reply(
        recipeWith([], {
          slug,
          title: `Stub ${slug}`,
          minutes: 40,
          contentSource: source,
          isIndexable: source !== 'gotvach',
          sourceUrl: source === 'gotvach' ? `https://gotvach.bg/r-${slug}` : null,
        }),
      );
    }).as('blogRecipe');
  }

  it('the E3-BG article shows plain gotvach.bg cards: nofollow links, a source link, no photo', () => {
    const fact = inLang('bg').find((entry) => entry.slug === GOTVACH_EXCEPTION)!;
    stubRecipes('gotvach');
    cy.visit(articlePath(fact));
    cy.dataCy('blog-recipe-plain').should('have.length.at.least', 2);
    cy.dataCy('blog-recipe-link').each(($a) => expect($a.attr('rel') ?? '').to.contain('nofollow'));
    cy.dataCy('blog-recipe-source').each(($a) => {
      expect($a.attr('href') ?? '').to.match(/^https:\/\/gotvach\.bg\//);
      expect($a.attr('rel') ?? '').to.contain('noopener');
    });
    cy.dataCy('blog-recipes').find('img').should('not.exist');
  });

  it('an ordinary article with indexable recipes shows ticket cards, followed, with no gotvach.bg link', () => {
    const fact = first('en', (entry) => entry.slug === 'pantry-staples-list');
    stubRecipes('kaggle');
    cy.visit(articlePath(fact));
    cy.dataCy('blog-recipe').should('have.length.at.least', 2);
    cy.dataCy('blog-recipes').find('a[rel~="nofollow"]').should('not.exist');
    cy.dataCy('blog-recipes').find('a[href*="gotvach.bg"]').should('not.exist');
  });
});
describe('Recipe links in the static HTML (no snapshot)', () => {
  // The E2E build has no API at prerender time, so no recipe snapshot exists: the article HTML must still carry plain links.
  it('an article with recipes has the plain-link fallback in the HTML a crawler gets', () => {
    const fact = first('en', (entry) => entry.slug === 'pantry-staples-list');
    cy.request<string>(articlePath(fact)).then((res) => {
      const doc = new DOMParser().parseFromString(res.body, 'text/html');
      expect(doc.querySelector('[data-cy="blog-recipes-fallback"]'), 'blog-recipes-fallback').to.not.be.null;
      const links = doc.querySelectorAll('[data-cy="blog-recipe-fallback-link"]');
      expect(links.length, 'fallback links').to.be.greaterThan(0);
      links.forEach((a) => expect(a.getAttribute('href') ?? '').to.match(/^\/en\/recipes\/[^/]+$/));
    });
  });
});

describe('Article parts', () => {
  LANGS.forEach((lang) => {
    describe(lang, () => {
      it('the contents links jump to their headings', () => {
        const fact = first(lang, (entry) => entry.slug !== GOTVACH_EXCEPTION);
        cy.visit(articlePath(fact));
        cy.dataCy('blog-contents-list').find('a').last().then(($a) => {
          const id = ($a.attr('href') ?? '').slice(1);
          cy.wrap($a).click();
          cy.location('hash').should((hash) => expect(decodeURIComponent(hash)).to.eq(`#${decodeURIComponent(id)}`));
          cy.get(`[id="${CSS.escape(decodeURIComponent(id))}"]`).should('be.visible');
        });
      });

      it('the inline CTA card, a table and a list render in the body', () => {
        const withCta = first(lang, (entry) => entry.inlineCta);
        cy.visit(articlePath(withCta));
        cy.dataCy('blog-body').find('[data-cy="blog-cta-inline"]').should('have.length', 1);
        cy.dataCy('blog-cta-inline-link').should('have.attr', 'href').and('match', new RegExp(`^/${lang}/`));
        const withTable = first(lang, (entry) => entry.table);
        cy.visit(articlePath(withTable));
        cy.dataCy('blog-body').find('table').should('have.length.at.least', 1);
        cy.dataCy('blog-body').find('table th').should('have.length.at.least', 1);
        const withList = first(lang, (entry) => entry.list);
        cy.visit(articlePath(withList));
        cy.dataCy('blog-body').find('ul li, ol li').should('have.length.at.least', 1);
      });

      it('the FAQ accordion opens and closes', () => {
        const fact = first(lang, (entry) => entry.faq > 0);
        cy.visit(articlePath(fact));
        cy.dataCy('blog-faq-item').first().should('not.have.attr', 'open');
        cy.dataCy('blog-faq-item').first().find('summary').click();
        cy.dataCy('blog-faq-item').first().should('have.attr', 'open');
        cy.dataCy('blog-faq-item').first().find('p').should('be.visible');
        cy.dataCy('blog-faq-item').first().find('summary').click();
        cy.dataCy('blog-faq-item').first().should('not.have.attr', 'open');
      });
    });
  });
});

describe('Article figures and contents numbering', () => {
  const PHOTO_TIPS = { en: 'fridge-photo-tips', bg: 'kak-da-snimash-hladilnika-za-ai', fi: 'hyva-jaakaappikuva-tekoalylle' } as const;
  const SOURCES = { en: 'Sources', bg: 'Източници', fi: 'Lähteet' } as const;
  const SOURCES_ARTICLE = { en: 'best-before-vs-use-by', bg: 'kak-da-izhvarlyame-po-malko-hrana', fi: 'jaakaapin-jarjestaminen' } as const;

  LANGS.forEach((lang) => {
    describe(lang, () => {
      it('the photo-tips article shows 4 lazy figures with alt, width and height', () => {
        cy.visit(`/${lang}/blog/${PHOTO_TIPS[lang]}`);
        cy.dataCy('blog-body').find('[data-cy="blog-figure"] img').should('have.length', 4);
        cy.dataCy('blog-body')
          .find('[data-cy="blog-figure"] img')
          .each(($img) => {
            expect($img.attr('alt') ?? '', 'alt').to.not.be.empty;
            expect($img.attr('width'), 'width').to.match(/^\d+$/);
            expect($img.attr('height'), 'height').to.match(/^\d+$/);
            expect($img.attr('loading'), 'loading').to.eq('lazy');
          });
      });

      it('no contents entry starts with a doubled number', () => {
        cy.visit(`/${lang}/blog/${PHOTO_TIPS[lang]}`);
        cy.dataCy('blog-contents-list')
          .find('li')
          .should('have.length.at.least', 2)
          .each(($li) => expect($li.text().trim()).not.to.match(/^\d+[.)]\s+\d+[.)]\s/));
      });

      it('the Sources entry is unnumbered', () => {
        cy.visit(`/${lang}/blog/${SOURCES_ARTICLE[lang]}`);
        cy.dataCy('blog-contents-list')
          .find('li')
          .contains(SOURCES[lang])
          .then(($a) => expect($a.text().trim()).to.not.match(/^\d/));
      });
    });
  });
});

describe('Mobile and the sticky bar', () => {
  const fact = first('en', (entry) => entry.slug === 'how-to-stop-wasting-food' || entry.pillar);

  it('390 px: the index and an article do not scroll sideways', () => {
    cy.viewport(390, 844);
    LANGS.forEach((lang) => {
      cy.visit(`/${lang}/blog`);
      cy.dataCy('blog-page').should('be.visible');
      cy.document().its('documentElement.scrollWidth').should('be.lte', 390);
    });
    cy.visit(articlePath(fact));
    cy.dataCy('blog-post').should('be.visible');
    cy.document().its('documentElement.scrollWidth').should('be.lte', 390);
  });

  it('390 px: the "Open in FridgeFork" bar appears after about half the article and can be dismissed', () => {
    cy.viewport(390, 844);
    cy.visit(articlePath(fact));
    cy.dataCy('blog-sticky-bar').should('not.exist');
    cy.document().then((doc) => {
      const room = doc.documentElement.scrollHeight - 844;
      cy.scrollTo(0, Math.round(room * 0.55));
    });
    cy.dataCy('blog-sticky-bar').should('be.visible');
    cy.dataCy('blog-sticky-bar-link').should('be.visible').and('have.attr', 'href');
    cy.dataCy('blog-sticky-bar-dismiss').click();
    cy.dataCy('blog-sticky-bar').should('not.exist');
    cy.scrollTo('bottom');
    cy.dataCy('blog-sticky-bar').should('not.exist');
  });

  [1024, 1280].forEach((width) => {
    it(`${String(width)} px: the bar is hidden (the side column has the card)`, () => {
      cy.viewport(width, 800);
      cy.visit(articlePath(fact));
      cy.scrollTo('bottom');
      cy.dataCy('blog-aside').should('exist');
      cy.get('body').then(($body) => {
        const bar = $body.find('[data-cy="blog-sticky-bar"]:visible');
        expect(bar.length, 'visible sticky bar').to.eq(0);
      });
    });
  });
});

describe('Language versions', () => {
  it('each shared article lists en, bg, fi and x-default, each pointing at its own slug', () => {
    sharedIds.forEach((id) => {
      const en = versions(id).find((fact) => fact.lang === 'en')!;
      cy.visit(articlePath(en));
      cy.get('head link[rel="alternate"][hreflang]').then(($links) => {
        const map = new Map($links.toArray().map((link) => [link.getAttribute('hreflang') ?? '', link.getAttribute('href') ?? '']));
        expect([...map.keys()].sort(), id).to.deep.eq(['bg', 'en', 'fi', 'x-default']);
        versions(id).forEach((fact) => expect(map.get(fact.lang), `${id} ${fact.lang}`).to.match(new RegExp(`/${fact.lang}/blog/${fact.slug}$`)));
        expect(map.get('x-default')).to.match(/\/blog\/[^/]+$/);
      });
    });
  });

  it('the market articles have no sibling languages', () => {
    marketIds.forEach((id) => {
      const only = versions(id)[0]!;
      cy.visit(articlePath(only));
      cy.get('head link[rel="alternate"][hreflang]').each(($link) => {
        expect(['x-default', only.lang], `${id} hreflang`).to.include($link.attr('hreflang'));
      });
    });
  });

  it('the language switch on an article goes to the sibling slug', () => {
    const id = sharedIds[0]!;
    const en = versions(id).find((fact) => fact.lang === 'en')!;
    (['bg', 'fi'] as const).forEach((to) => {
      const sibling = versions(id).find((fact) => fact.lang === to)!;
      cy.visit(articlePath(en));
      cy.switchLanguage(to);
      cy.location('pathname').should('eq', articlePath(sibling));
      cy.dataCy('blog-title').should('have.text', sibling.title);
    });
  });

  it('a market-only article has no sibling to switch to: the switch lands on the blog index', () => {
    const bgOnly = versions(MARKET_IDS.bg)[0]!;
    cy.visit(articlePath(bgOnly));
    cy.switchLanguage('en');
    cy.location('pathname').should('eq', '/en/blog');
    const fiOnly = versions(MARKET_IDS.fi)[0]!;
    cy.visit(articlePath(fiOnly));
    cy.switchLanguage('bg');
    cy.location('pathname').should('eq', '/bg/blog');
  });
});

describe('The articles in the app (BG and FI wording)', () => {
  // The wording the BC4 copy-in fixed, checked in the shipped bundles (the strings the app renders).
  it('BG: the bell is informal and the private status is "Частна"', () => {
    expect(bg.spin.bell.ring).to.eq('Звънни със звънеца');
    expect(bg.spin.bell.note).to.eq('Звънни!');
    expect(bg.spin.bell.label).to.contain('Звънни');
    expect(bg.dashboard.myStatus.private).to.eq('Частна');
    expect(bg.userRecipes.status.private).to.eq('Частна');
    expect(bg.recipe.privateTag).to.eq('Частна');
  });

  it('FI: the planner dinner slot is "Päivällinen", fridge expiry says "Parasta ennen", the add button "Omaan keittiööni"', () => {
    expect(fi.kitchen.slot.dinner).to.eq('Päivällinen');
    expect(fi.fridge.expiry.expires).to.match(/^Parasta ennen /);
    expect(fi.fridge.expiryField).to.match(/^Parasta ennen/);
    expect(fi.snap.review.expiry).to.match(/^Parasta ennen/);
    expect(fi.confirmEmail.toKitchen).to.eq('Omaan keittiööni');
  });

  it('BG: the landing page bell is the informal one', () => {
    cy.visit('/bg');
    cy.dataCy('landing-bell').first().should('contain.text', 'Звънни');
  });
});
