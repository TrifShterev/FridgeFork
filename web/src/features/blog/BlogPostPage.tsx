import { useTranslation } from 'react-i18next';
import { Link, useLoaderData } from 'react-router';
import { NotFoundPage } from '../../app/NotFoundPage';
import { paths } from '../../app/paths';
import { authorOf, relatedPosts } from '../../blog/data';
import { blogPostAlternates, formatBlogDate } from '../../blog/seo';
import type { BlogPostData } from '../../blog/types';
import { useLanguage } from '../../i18n/useLanguage';
import { JsonLd } from '../../seo/JsonLd';
import { absoluteUrl, buildPageUrl, OG_IMAGE_SIZE } from '../../seo/meta';
import { blogPostGraph } from '../../seo/schema';
import { NoIndexHead, SeoHead } from '../../seo/SeoHead';
import { Card } from '../../ui/Card/Card';
import { PlaceholderPhoto } from '../../ui/PlaceholderPhoto/PlaceholderPhoto';
import { BlogBody } from './BlogBody';
import { BlogCard } from './BlogCard';
import { BlogCrumbs } from './BlogCrumbs';
import { BlogFeatureCard } from './BlogFeatureCard';
import { BlogRecipes } from './BlogRecipes';
import type { blogPostLoader } from './blogPostLoader';
import { BlogStickyBar } from './BlogStickyBar';
import styles from './BlogPostPage.module.css';

/** Headings that carry their own number ("1. Check the fridge") would be numbered twice by an <ol>, so such a list is plain. */
const OWN_NUMBER = /^\d+[.)]\s/;

function ContentsList({ post, dataCy }: { post: BlogPostData; dataCy: string }) {
  const numbered = post.headings.some((heading) => OWN_NUMBER.test(heading.text));
  const List = numbered ? 'ul' : 'ol';
  return (
    <List className={numbered ? `${styles.contentsList} ${styles.contentsPlain}` : styles.contentsList} data-cy={dataCy}>
      {post.headings.map((heading) => (
        <li key={heading.id}>
          <a href={`#${heading.id}`} className={styles.contentsLink}>
            {heading.text}
          </a>
        </li>
      ))}
    </List>
  );
}

/** `/:lang/blog/:slug`. The order of the parts follows docs/blog-drafts/README.md section 2. */
export function BlogPostPage() {
  const { t } = useTranslation();
  const lang = useLanguage();
  const post = useLoaderData<typeof blogPostLoader>();

  if (post === null) {
    return (
      <>
        <NoIndexHead />
        <NotFoundPage />
      </>
    );
  }

  const author = authorOf(post.author);
  const route = `/blog/${encodeURIComponent(post.slug)}`;
  const url = buildPageUrl(lang, route);
  const alternates = post.draft ? [] : blogPostAlternates(post.id);
  const languages = alternates.flatMap((alternate) => (alternate.hreflang === 'x-default' ? [] : [alternate.hreflang as typeof lang]));
  const related = post.draft ? [] : relatedPosts(post);
  const hasContents = post.headings.length > 0;
  const published = formatBlogDate(post.date, lang);
  const updated = formatBlogDate(post.updated, lang);

  return (
    <article className={styles.page} aria-labelledby="blog-post-title" data-cy="blog-post">
      <SeoHead
        title={post.seoTitle}
        fullTitle={post.seoTitle}
        description={post.description}
        path={route}
        language={lang}
        languages={languages}
        alternates={alternates}
        type="article"
        noindex={post.draft}
        {...(post.ogImage
          ? { image: post.ogImage, imageAlt: post.imageAlt, imageSize: OG_IMAGE_SIZE }
          : post.image
            ? { image: post.image.src, imageAlt: post.imageAlt, imageSize: { width: post.image.width, height: post.image.height } }
            : {})}
      />
      <JsonLd
        data={blogPostGraph({
          pageName: post.seoTitle,
          posting: {
            headline: post.title,
            url,
            description: post.description,
            ...(post.image ? { image: absoluteUrl(post.image.src) } : {}),
            datePublished: post.date,
            dateModified: post.updated,
            ...(author ? { authorName: author.name, authorType: author.type } : {}),
            inLanguage: lang,
            keywords: post.tags,
          },
          faq: post.faq.map((entry) => ({ question: entry.q, answer: entry.a })),
          crumbs: [
            { name: t('recipe.crumbHome'), url: buildPageUrl(lang, '') },
            { name: t('blog.crumbBlog'), url: buildPageUrl(lang, '/blog') },
            { name: post.title, url },
          ],
        })}
      />

      <BlogCrumbs
        items={[{ name: t('recipe.crumbHome'), to: paths.home(lang) }, { name: t('blog.crumbBlog'), to: paths.blog(lang) }, { name: post.title }]}
      />

      <div className={styles.layout}>
        <div className={styles.main}>
          {post.draft ? (
            <Card compact tone="peach" role="note" data-cy="blog-draft-notice">
              {t('blog.draftNotice')}
            </Card>
          ) : null}

          <header className={styles.header}>
            <h1 id="blog-post-title" className={styles.title} data-cy="blog-title">
              {post.title}
            </h1>
            <p className={styles.summary} data-cy="blog-summary">
              {post.description}
            </p>
            <p className={styles.meta} data-cy="blog-meta">
              {author ? (
                <span className={styles.metaItem} data-cy="blog-author">
                  {author.href ? (
                    <Link to={`/${lang}${author.href}`} className={styles.metaLink}>
                      {t('blog.by', { author: author.name })}
                    </Link>
                  ) : (
                    t('blog.by', { author: author.name })
                  )}
                </span>
              ) : null}
              <time dateTime={post.date} className={styles.metaItem} data-cy="blog-published">
                {t('blog.published', { date: published })}
              </time>
              {post.updated !== post.date ? (
                <time dateTime={post.updated} className={styles.metaItem} data-cy="blog-updated">
                  {t('blog.updated', { date: updated })}
                </time>
              ) : null}
              <span className={styles.metaItem} data-cy="blog-read-time">
                {t('blog.readTime', { count: post.readMinutes })}
              </span>
            </p>
          </header>

          <figure className={styles.hero} data-cy="blog-hero">
            {post.image ? (
              // The hero is the article's LCP element: React hoists this hint into <head>.
              <link rel="preload" as="image" href={post.image.src} fetchPriority="high" />
            ) : null}
            {post.image ? (
              <img
                className={styles.heroImage}
                src={post.image.src}
                width={post.image.width}
                height={post.image.height}
                alt={post.imageAlt}
                fetchPriority="high"
                decoding="async"
                data-cy="blog-hero-image"
              />
            ) : (
              <div className={styles.heroPlaceholder} role="img" aria-label={post.imageAlt}>
                <PlaceholderPhoto seed={post.id} priority data-cy="blog-hero-placeholder" />
              </div>
            )}
          </figure>

          <Card as="section" tone="mint" aria-labelledby="blog-takeaways-title" className={styles.takeaways} data-cy="blog-takeaways">
            <h2 id="blog-takeaways-title" className={styles.boxTitle}>
              {t('blog.takeaways')}
            </h2>
            <ul className={styles.takeawayList}>
              {post.takeaways.map((item) => (
                <li key={item}>{item}</li>
              ))}
            </ul>
          </Card>

          {hasContents ? (
            <details className={styles.contentsMobile} data-cy="blog-contents-mobile">
              <summary className={styles.contentsSummary}>{t('blog.contents')}</summary>
              <ContentsList post={post} dataCy="blog-contents-mobile-list" />
            </details>
          ) : null}

          <BlogBody tree={post.tree} lang={lang} cta={post.cta} nofollowRecipes={post.allowNonIndexableRecipes} />

          <BlogRecipes slugs={post.recipes} lang={lang} plain={post.allowNonIndexableRecipes} />

          {post.faq.length > 0 ? (
            <section className={styles.faq} aria-labelledby="blog-faq-title" data-cy="blog-faq">
              <h2 id="blog-faq-title" className={styles.sectionTitle}>
                {t('blog.faq')}
              </h2>
              {post.faq.map((entry) => (
                <details key={entry.q} className={styles.faqItem} data-cy="blog-faq-item">
                  <summary className={styles.faqQuestion}>{entry.q}</summary>
                  <p className={styles.faqAnswer}>{entry.a}</p>
                </details>
              ))}
            </section>
          ) : null}
        </div>

        <aside className={styles.aside} aria-label={t('blog.contents')} data-cy="blog-aside">
          {hasContents ? (
            <nav aria-labelledby="blog-contents-title" className={styles.contentsSide} data-cy="blog-contents">
              <h2 id="blog-contents-title" className={styles.contentsTitle}>
                {t('blog.contents')}
              </h2>
              <ContentsList post={post} dataCy="blog-contents-list" />
            </nav>
          ) : null}
          <BlogFeatureCard cta={post.cta} lang={lang} variant="aside" />
        </aside>
      </div>

      <BlogFeatureCard cta={post.cta} lang={lang} variant="end" />

      {related.length > 0 ? (
        <section className={styles.related} aria-labelledby="blog-related-title" data-cy="blog-related">
          <h2 id="blog-related-title" className={styles.sectionTitle}>
            {t('blog.related')}
          </h2>
          <ul className={styles.relatedGrid}>
            {related.map((entry) => (
              <li key={entry.slug}>
                <BlogCard post={entry} headingLevel={3} data-cy="blog-related-card" />
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      <BlogStickyBar cta={post.cta} lang={lang} />
    </article>
  );
}
