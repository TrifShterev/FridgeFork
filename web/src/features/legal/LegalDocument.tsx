import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { useLanguage } from "../../i18n/useLanguage";
import { SeoHead } from "../../seo/SeoHead";
import { LEGAL_VERSION } from "./legalVersion";
import { LegalBody } from "./LegalBody";
import { LegalLinks } from "./LegalLinks";
import styles from "./Legal.module.css";

export interface LegalSection {
  id: string;
  title: string;
  body: string;
  /** Extra content after the text (a link to a blog article). */
  extra?: ReactNode;
}

export interface LegalDocumentProps {
  /** Used for the selectors: `legal-<doc>`, `legal-<doc>-section-<id>`. */
  doc: "terms" | "privacy";
  title: string;
  /** Meta description. */
  description: string;
  lead: string;
  sections: readonly LegalSection[];
}

/** A long-form legal text: draft banner, version, contents list and numbered sections. All plain text. */
export function LegalDocument({
  doc,
  title,
  description,
  lead,
  sections,
}: LegalDocumentProps) {
  const { t } = useTranslation();

  const lang = useLanguage();

  return (
    <article
      className={styles.page}
      aria-labelledby={`legal-${doc}-title`}
      data-cy={`legal-${doc}`}
    >
      <SeoHead
        title={title}
        description={description}
        path={`/${doc}`}
        language={lang}
        basicGraph
      />
      <p className={styles.banner} role="note" data-cy="legal-draft-banner">
        {t("legal.draftBanner")}
      </p>
      <header className={styles.header}>
        <h1
          id={`legal-${doc}-title`}
          className={styles.title}
          data-cy={`legal-${doc}-title`}
        >
          {title}
        </h1>
        <p className={styles.version} data-cy="legal-version">
          {t("legal.version", { version: LEGAL_VERSION })}
        </p>
        <p className={styles.lead}>{lead}</p>
      </header>

      <div className={styles.layout}>
        <nav
          className={styles.toc}
          aria-labelledby={`legal-${doc}-contents`}
          data-cy="legal-toc"
        >
          <h2 id={`legal-${doc}-contents`} className={styles.tocTitle}>
            {t("legal.contents")}
          </h2>
          <ol className={styles.tocList}>
            {sections.map((section) => (
              <li key={section.id}>
                <a
                  href={`#${section.id}`}
                  className={styles.tocLink}
                  data-cy={`legal-toc-${section.id}`}
                >
                  {section.title}
                </a>
              </li>
            ))}
          </ol>
        </nav>

        <div className={styles.sections}>
          {sections.map((section, index) => (
            <section
              key={section.id}
              id={section.id}
              className={styles.section}
              aria-labelledby={`${section.id}-title`}
              data-cy={`legal-${doc}-section-${section.id}`}
            >
              <h2 id={`${section.id}-title`} className={styles.h2}>
                {index + 1}. {section.title}
              </h2>
              <LegalBody
                body={section.body}
                className={styles.text}
                listClassName={styles.list}
              />
              {section.extra}
            </section>
          ))}
        </div>
      </div>

      <footer className={styles.footer}>
        <a href="#main" className={styles.top} data-cy="legal-back-to-top">
          {t("legal.backToTop")}
        </a>
        <LegalLinks data-cy="legal-links" />
      </footer>
    </article>
  );
}
