# About and Contact pages

Public pages at `/{bg|en|fi}/about` and `/{bg|en|fi}/contact` (partners block: `/{lang}/contact#partners`).

## Run

```
npm --prefix web run dev      # http://localhost:5173/bg/about, /en/contact, /fi/contact#partners
npm --prefix web run lint     # eslint + stylelint + i18n key parity
npm --prefix web run typecheck
npm --prefix web run build
```

## Where things live

| What | Where |
|---|---|
| About page | `src/features/about/AboutPage.tsx`, `About.module.css` |
| Contact page | `src/features/contact/ContactPage.tsx`, `Contact.module.css` |
| Contact form (reusable) | `src/features/contact/ContactForm.tsx`, `contactModel.ts` (pure validation), `contactApi.ts` (stub) |
| Email addresses, social URLs | `src/features/contact/contactDetails.ts` |
| English brand signatures | `src/lib/brand.ts` (not translated, rendered with `lang="en"`) |
| Shared footer | `src/ui/SiteFooter/` |
| Language dropdown | `src/ui/LanguageSwitcher/` (`short` = dropdown, `long` = inline) |
| Title, description, canonical, hreflang | `src/app/usePageMeta.ts` (reusable by any page) |
| Text | `src/i18n/{bg,en,fi}.json`: `about.*`, `contact.*`, `site.*`, `nav.about/contact/partners` |

## Add a language

1. Add `src/i18n/xx.json` with exactly the same keys as `en.json` (`npm run lint:i18n` enforces parity).
2. Add the code to `LANGUAGES` in `src/i18n/languages.ts` and a loader to `src/i18n/i18n.ts`.
3. Add `language.xx` (the language's own name) to every JSON file.
4. hreflang is generated from `LANGUAGES` by `usePageMeta`, so the new language appears there automatically.
   `x-default` points to `DEFAULT_LANGUAGE` (`bg`).

## Replace before launch

- **Hero image:** `public/images/hero-ingredients.svg` is a placeholder. Put the real photo (jpg/webp, 4:3) in
  `public/images/`, change `src` and `width`/`height` in `AboutPage.tsx` (marked `TODO`). Keep it self-hosted
  (the CSP allows `img-src 'self'`) and keep `fetchPriority="high"`.
- **Contact form endpoint:** `contactApi.ts` is a stub that waits and resolves (`// TODO: connect to API`). There is no
  contact endpoint in `openapi/v1.json` yet. When the backend adds one, run `npm run generate:api` and call the
  generated mutation from `contactApi.ts` (or pass `onSubmit` to `<ContactForm />`). No hand-written `fetch`.
- **Privacy text:** `legal.privacy.*` is a draft that needs legal review. The contact form links to `/{lang}/privacy`.

## Pre-launch checklist

- [ ] `info@fridgefork.com` (`CONTACT_EMAIL`: support, questions and the legal pages) is live and monitored.
- [ ] `partners@fridgefork.com` (`PARTNERS_EMAIL`: the Business partnerships block) is live and monitored.
- [ ] **Domain:** the public contact address uses `fridgefork.com`, but the backend sender is `no-reply@fridgefork.app`.
      Decide which domain is the product's and align the sender, the contact address and the canonical origin.
- [ ] Social URLs in `contactDetails.ts` exist: facebook.com/fridgefork, instagram.com/fridgefork,
      linkedin.com/company/fridgefork.
- [ ] The Privacy page has final text in every language.
- [ ] GDPR consent wording on the form (`contact.form.consent`, `contact.form.dataUse`) is approved.
- [ ] hreflang and canonical use the production origin. They are built from `window.location.origin`, so check them on
      the production host. Search engines need them in the served HTML, not only after JavaScript runs; if SEO matters,
      add prerendering or put the tags in a static `index.html` per page.
