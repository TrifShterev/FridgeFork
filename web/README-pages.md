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
| Contact form (reusable) | `src/features/contact/ContactForm.tsx`, `contactModel.ts` (pure validation, server error mapping); sends with the generated `useSendContactMessage` in `ConnectedContactForm.tsx` |
| Email addresses, social URLs | `src/features/contact/contactDetails.ts` |
| English brand signatures | `src/lib/brand.ts` (not translated, rendered with `lang="en"`) |
| Shared footer | `src/ui/SiteFooter/` |
| Language dropdown | `src/ui/LanguageSwitcher/` (`short` = dropdown, `long` = inline) |
| Title, description, canonical, hreflang | `src/app/usePageMeta.ts` (reusable by any page) |
| Text | `src/i18n/{bg,en,fi}.json`: `about.*`, `contact.*`, `site.*`, `nav.about/contact/partners` |

## Add a language

1. Add `src/i18n/xx.json` with exactly the same keys as `en.json` (`npm run lint:i18n` enforces parity).
2. Add the code to `LANGUAGES` in `src/i18n/languages.ts` and to the `{bg,en,fi}` pattern of every loader in `src/i18n/i18n.ts` (one bundle per language and group).
3. Add `language.xx` (the language's own name) to every JSON file.
4. hreflang is generated from `LANGUAGES` by `usePageMeta`, so the new language appears there automatically.
   `x-default` points to `DEFAULT_LANGUAGE` (`bg`).

## Replace before launch

- **Hero image:** `public/images/hero-ingredients.svg` is a placeholder. Put the real photo (jpg/webp, 4:3) in
  `public/images/`, change `src` and `width`/`height` in `AboutPage.tsx` (marked `TODO`). Keep it self-hosted
  (the CSP allows `img-src 'self'`) and keep `fetchPriority="high"`.
- **Contact form (live):** `ContactForm` posts to `POST /api/v1/contact` through the generated `useSendContactMessage`
  (`ConnectedContactForm`; the presentational `ContactForm` takes an `onSubmit` prop, which component tests stub). The body is trimmed, an empty company is sent as `null`, and a
  Cloudflare Turnstile token (`TurnstileWidget`, region `contact-turnstile`) is sent as `turnstileToken`; the widget is
  reset after every attempt. The server sends the mail from `info@fridgefork.com` through Purelymail SMTP. Routing is
  server-side: the subjects `store`, `restaurant`, `producer` and `tech` go to `partners@fridgefork.com`, all others to
  `info@fridgefork.com`. Errors: 429 shows the wait in minutes, `turnstile-failed` asks to repeat the check, 400
  validation maps back onto the fields, and 503 `email-unavailable` suggests e-mailing `info@fridgefork.com` directly.
- **Privacy text:** `legal.privacy.*` is a draft that needs legal review. The contact form links to `/{lang}/privacy`.

## Pre-launch checklist

- [ ] `info@fridgefork.com` (`CONTACT_EMAIL`: support, questions and the legal pages) is live and monitored.
- [ ] `partners@fridgefork.com` (`PARTNERS_EMAIL`: the Business partnerships block) is live and monitored.
- [x] **Domain:** resolved. The product's mail domain is `fridgefork.com`: the contact form sends from
      `info@fridgefork.com` (Purelymail SMTP) and the public addresses are `info@`/`partners@fridgefork.com`.
      The old `no-reply@fridgefork.app` sender is no longer used for this form. Still check that the canonical origin
      matches the production host.
- [ ] Social URLs in `contactDetails.ts` exist: facebook.com/fridgefork, instagram.com/fridgefork,
      linkedin.com/company/fridgefork.
- [ ] The Privacy page has final text in every language.
- [ ] GDPR consent wording on the form (`contact.form.consent`, `contact.form.dataUse`) is approved.
- [ ] hreflang and canonical use the production origin. They are built from `window.location.origin`, so check them on
      the production host. Search engines need them in the served HTML, not only after JavaScript runs; if SEO matters,
      add prerendering or put the tags in a static `index.html` per page.
