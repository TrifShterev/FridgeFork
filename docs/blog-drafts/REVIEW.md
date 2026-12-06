# Blog review — approval checklist

One row per article and language. Every file is `draft: true` until it's approved here.

**How to approve:** read the article (`docs/blog-drafts/{en,bg,fi}/`, or the draft page of the dev build), go through "What to check", then put your initials and the date in **Approved**. The orchestrator flips `draft: false` on approved rows only and re-runs the build checks (BC5). Rows that aren't approved stay drafts and don't block the round.

**Status values:** `Ready for review` · `Needs screenshots` · `Needs native check` (BG/FI text written by content; a native reader should confirm tone and idiom before approval) · `Approved`.

**Already checked by content on 2026-11-22 (all 53 files):**
- Feature claims against the code and the UI labels in `en.json`, `bg.json` and `fi.json`; plan limits never given as numbers.
- `seoTitle` ≤ 60 characters, `description` 150–160, no raw HTML, native ASCII slugs. The frontend parser (`web/scripts/blogContent.ts`) loads all 53 with 0 errors.
- Language versions are linked by the shared `id` (hreflang); every internal link stays in its own language.
- Recipe cards: indexable, with Reviewed BG/FI translations (except E3-BG, the gotvach.bg exception); one hub link per article.
- Hero photo: CC0 Foodiesfeed, real photo, no identifiable people (`images/CREDITS.md`).

**For every BG and FI row, also check:** natural tone (BG uses the informal „ти“, like the app; FI uses „sinä“), no calques, and that the slug reads naturally.

---

## Starter 3 and Business

### A1 · what-to-cook-with-whats-in-your-fridge (Main) · planned 2026-12-01

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `what-to-cook-with-whats-in-your-fridge` | Ready for review | The 5-step FridgeFork list matches *My fridge* and *Suggestions* | |
| BG | `kakvo-da-sgotvya-ot-tova-v-hladilnika` | Needs native check | Swap list (сметана → прясно мляко, галета → солети); "Купа с лесен дресинг" | |
| FI | `mita-tehda-jaakaapin-ruoista` | Needs native check | The card title "Kananmuna-paistettu riisi" is awkward (fix in admin → "Munapaistettu riisi"?) | |

### C1 · how-to-stop-wasting-food (Main) · planned 2026-12-02

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `how-to-stop-wasting-food` | Ready for review | Eurostat and EU-target figures | |
| BG | `kak-da-izhvarlyame-po-malko-hrana` | Needs native check | Sources are EU-level (no BG household figure found); add a BG statistic if you know a reliable one | |
| FI | `nain-vahennat-ruokahavikkia-kotona` | Needs native check | Ruokavirasto added as the date-mark source; a Luke household-waste figure could be added | |

### C2 · best-before-vs-use-by · planned 2026-12-03

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `best-before-vs-use-by` | Ready for review | Legal wording | |
| BG | `nay-dobar-do-ili-izpolzvay-predi` | Needs native check | Pack wording comes from the EC leaflet (EU Regulation 1169/2011, Annex X): „Най-добър до …“, „Годен за употреба до края на …“, „Използвай преди …“. The article explains the colloquial „Годен до“, which the app itself uses. **No BFSA consumer page on date marks was found:** BFSA is named as the control authority and linked to its home page. Add a bfsa.bg page if one exists | |
| FI | `parasta-ennen-vai-viimeinen-kayttopaiva` | Needs native check | Ruokavirasto's sale rules (best-before food may still be sold if fit to eat; use-by food may not) were taken from search summaries of the Ruokavirasto guide: confirm against the linked PDF. Also note that the UI says „Lisää viimeinen käyttöpäivä“ in the fridge but „Parasta ennen“ in Snap | |

### F1 · manage-restaurant-kitchens (Main, For business) · planned 2026-12-04

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `manage-restaurant-kitchens` | Ready for review | Company-account promises; no HACCP claim | |
| BG | `upravlenie-na-nyakolko-restorantski-kuhni` | Needs native check | B2B tone (вие form, unlike the consumer articles); „дневници за собствен контрол“ wording; BFSA as the authority | |
| FI | `useamman-ravintolakeittion-varastonhallinta` | Needs native check | "omavalvonta" wording. **Recipe swaps:** back-burner-stock → vegetable-stock, raw-tomato-sauce → tomato-sauce (the FI titles were broken) | |

## Wave 1

### A2 · pantry-staples-list · planned 2026-12-08

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `pantry-staples-list` | Ready for review | "Counted / add yourself" table | |
| BG | `osnovni-produkti-za-vseki-kiler` | Needs native check | Local extras (лютеница, печени чушки, бяло сирене, чубрица). Pantry label „В килера“. **Recipe swap:** tomato-sauce → raw-tomato-sauce (the BG title has a typo) | |
| FI | `kuivakaapin-perustarvikkeet` | Needs native check | Local extras (rypsiöljy, ruisleipä, puolukkasurvos). Pantry label „Kaapissa“. seoTitle shortened to "…: lista" | |

### A3 · how-to-organize-your-fridge · planned 2026-12-10

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `how-to-organize-your-fridge` | Ready for review | Extra fridges paragraph | |
| BG | `kak-da-podredim-hladilnika` | Needs native check | **Source swap:** the Finnish figure is replaced by the WHO "Five keys" rule (below 5 °C); no BFSA page with a home fridge temperature was found. Replace it if one exists | |
| FI | `jaakaapin-jarjestaminen` | Needs native check | +2…+6 °C comes from Ruokavirasto via Verkkouutiset. The "each extra degree costs electricity" line is uncited (Martat via a news article): keep or drop | |

### B3 · fridge-photo-privacy · planned 2026-12-12

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `fridge-photo-privacy` | Ready for review | Matches the privacy notice. Publish only when the "Draft – needs legal review" banner is gone | |
| BG | `snimkata-na-hladilnika-i-poveritelnostta` | Needs native check | Matches the BG notice („Известие за поверителност“) on every fact; Data Protection Ombudsman of Finland named as the supervisory authority | |
| FI | `jaakaappikuvan-tietosuoja` | Needs native check | Matches the FI notice („Tietosuojaseloste“). **Recipe swap:** buttered-cabbage → braised-red-cabbage (the FI title has a typo) | |

## Wave 2

### B1 · ai-food-photo-test · planned 2026-12-15

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `ai-food-photo-test` | Ready for review | **Confirm naming the models publicly**; no costs | |
| BG | `testvahme-ai-modeli-na-240-snimki-na-hrana` | Needs native check | Numbers identical to EN (decimal commas); "AI" kept as in the BG UI; brand example „Арла“ | |
| FI | `testasimme-tekoalymalleja-240-ruokakuvalla` | Needs native check | Numbers identical to EN; brand example changed to „Valio“ | |

### B2 · fridge-photo-tips · planned 2026-12-17

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `fridge-photo-tips` | Needs screenshots | Four `<!-- SCREENSHOT -->` markers (qa-test at QA-1) | |
| BG | `kak-da-snimash-hladilnika-za-ai` | Needs screenshots | Screenshots from the BG UI (markers in the header); native check | |
| FI | `hyva-jaakaappikuva-tekoalylle` | Needs screenshots | Screenshots from the FI UI (markers in the header); native check | |

### C3 · use-it-up-recipes · planned 2026-12-19

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `use-it-up-recipes` | Ready for review | Four cards for formats 1, 2, 3 and 5 | |
| BG | `retsepti-za-hrana-koyato-izticha` | Needs native check | Local touch: миш-маш (named, not linked, because those recipes are gotvach.bg) | |
| FI | `ruokaa-vanhenevista-aineksista` | Needs native check | Local touch: pyttipannu, köyhät ritarit | |

### D1 · what-should-i-eat-tonight · planned 2026-12-22

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `what-should-i-eat-tonight` | Ready for review | Spin wording | |
| BG | `kakvo-da-hapna-dovechera` | Needs native check | „Звънни със звънеца“ is used throughout; note that the UI's `spin.bell.ring` says „Позвънете със звънчето“ (formal; flagged for frontend) | |
| FI | `mita-tanaan-syotaisiin` | Needs native check | „Soita kelloa“, „Pyöräytä 3 reseptiä“ | |

### D3 · meal-planning-for-beginners (Main) · planned 2027-01-05

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `meal-planning-for-beginners` | Ready for review | Planner features | |
| BG | `planirane-na-menyuto-za-nachinaeshti` | Needs native check | Tab name „План“ vs the nav label „Планиране на менюта“ | |
| FI | `ateriasuunnittelu-aloittelijalle` | Needs native check | The UI mixes „Illallinen“ (planner slot) and „Päivällinen“ (Kitchen Home); the article follows each label | |

### D4 · three-course-menus-from-your-fridge · planned 2027-01-07

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `three-course-menus-from-your-fridge` | Ready for review | Menu rules | |
| BG | `menyuta-ot-tri-yastiya-ot-hladilnika` | Needs native check | **Recipe swap:** saffron-risotto → risotto-with-butternut-squash-leeks-and-basil (the BG title "Шафран ризото" is a calque); still one Italian menu | |
| FI | `kolmen-ruokalajin-menut-jaakaapista` | Needs native check | „Italialainen menu“, „Toisesta keittiöstä“ | |

### E1 · organize-your-recipes · planned 2027-01-12

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `organize-your-recipes` | Ready for review | My Kitchen tabs, printing | |
| BG | `kak-da-podredish-retseptite-si` | Needs native check | **Recipe swaps:** nonna-s-biscotti → classic-tiramisu, paprika-roast-chicken-with-sweet-onion → my-favorite-simple-roast-chicken (the BG titles had script/grammar errors) | |
| FI | `reseptien-jarjestaminen-yhteen-paikkaan` | Needs native check | "Pannukakku" means oven pancake in Finland; the text says „amerikkalaiset pannukakut“, but the card title is „Arkipäivän pannukakut“ | |

## Wave 3

### D2 · dinner-roulette-family-night · planned 2027-01-19

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `dinner-roulette-family-night` | Ready for review | Fork-o-meter wording | |
| BG | `vecherya-ruletka-za-tsyaloto-semeystvo` | Needs native check | Rating names „За котката“ … „Целувка за готвача!“ | |
| FI | `illallisruletti-koko-perheelle` | Needs native check | The card title „Mummon tyyliin pizza“ is stiff | |

### D5 · budget-meal-plan · planned 2027-01-21

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `budget-meal-plan` | Ready for review | No prices | |
| BG | `byudzhetno-menyu-bez-izhvarlyane` | Needs native check | No prices or currency on purpose (the header notes the 2026 euro changeover: confirm before adding any figure) | |
| FI | `edullinen-ruokalista-ilman-hukkaa` | Needs native check | No prices on purpose | |

### E2 · digitize-family-recipes · planned 2027-01-26

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `digitize-family-recipes` | Ready for review | Photo by email | |
| BG | `kak-da-zapazish-semeynite-retsepti` | Needs native check | **Recipe swap:** grandma-s-pumpkin-pie → aunt-holly-s-banana-bread (the BG title was ungrammatical). The UI uses both „Частна“ (form) and „Лична“ (status) | |
| FI | `suvun-reseptien-tallentaminen` | Needs native check | **Recipe swap:** grandmother-walters-s-biscuits → aunt-holly-s-banana-bread (the FI title named the wrong person) | |

### E3-FI · finnish-classics-from-your-fridge (FI only) · planned 2027-02-02

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| FI | `pohjoismaiset-klassikot-jaakaapista` | Needs native check | Final Finnish text, "Nordic classics" angle (0 indexable Finnish recipes). The card title „Ruotsalaiset kardemummaleivokset“ should be „kardemummapullat“ (fix in admin). The English working draft in `market-fi/` is superseded | |

### E3-BG · bulgarian-classics-from-your-fridge (BG only) · planned 2027-02-04

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| BG | `bulgarski-klasiki-ot-hladilnika` | Needs native check | Final Bulgarian text; gotvach.bg exception (8 nofollow cards, re-checked 2026-11-22); hub link to BG main courses. The English working draft in `market-bg/` is superseded | |

---

## B2B round (published 2026-12-06)

These went live straight away, at the owner's request; review them after publishing. Check every claim against the agreed wording in README §11:
- handoff only;
- "onboarding local markets and suppliers";
- ordering "on our roadmap";
- no retailer names, no prices, no plan-limit numbers.

### G1 · kitchen-features-for-food-businesses

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `kitchen-features-for-food-businesses` | Ready for review | Feature list matches the app; SnapMyFridge "rolling out", no accuracy claim | |
| BG | `funktsii-za-kuhnyata-na-vashiya-biznes` | Needs native check | B2B tone („вие“); UI terms from bg.json | |
| FI | `keittiotyokalut-ruoka-alan-yrityksille` | Needs native check | Register as in F1-FI; UI terms from fi.json | |

### G2 · from-shopping-list-to-local-markets-and-suppliers

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `from-shopping-list-to-local-markets-and-suppliers` | Ready for review | Handoff steps match `shoppingBasket.*`; "Nothing is ordered or paid yet" | |
| BG | `ot-spisaka-za-pazaruvane-do-pazara-i-dostavchika` | Needs native check | B2B tone; basket labels from bg.json | |
| FI | `ostoslistasta-toreille-ja-tukkuihin` | Needs native check | Basket labels from fi.json; tori, kauppahalli and lähiruokapiiri only as examples | |

### G3 · connect-local-food-markets-to-fridgefork

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `connect-local-food-markets-to-fridgefork` | Ready for review | Integration levels: only levels 1–2 exist today; 3–5 are "on our roadmap" | |
| BG | `svarzhete-mestniya-pazar-s-fridgefork` | Needs native check | B2B tone; no named markets or producers | |
| FI | `lahiruokamarkkinat-fridgeforkiin` | Needs native check | kauppahalli, tori and REKO only as general examples, never as partners | |

### F1 update · manage-restaurant-kitchens (2026-12-06)

| Lang | Slug | Status | What to check | Approved |
|---|---|---|---|---|
| EN | `manage-restaurant-kitchens` | Ready for review | New "From the list to your markets and suppliers" subsection; FAQ "Not yet …" | |
| BG | `upravlenie-na-nyakolko-restorantski-kuhni` | Needs native check | New subsection and FAQ wording | |
| FI | `useamman-ravintolakeittion-varastonhallinta` | Needs native check | New subsection and FAQ wording | |

---

## Shared files

| File | What to check | Approved |
|---|---|---|
| `authors.json` | One team author ("FridgeFork", Organization), links to /about. BG and FI strings need a native check | |
| `images/CREDITS.md` | 22 photos, all CC0 Foodiesfeed, no individual photographer named on any page | |

## Recipe titles to fix in admin (all have Reviewed status, so they show on recipe pages)

| Recipe | Lang | Current title | Problem |
|---|---|---|---|
| `tomato-sauce` | BG | Доматин сос | typo → „Доматен сос“ |
| `grandma-s-pumpkin-pie` | BG | Бабината тиквена пай | gender → „Бабиният тиквен пай“ |
| `nonna-s-biscotti` | BG | Бискоти на Nonna | Latin script → „Бискоти на баба“ |
| `paprika-roast-chicken-with-sweet-onion` | BG | Пиле с червен пипер и сладкия лук | → „… и сладък лук“ |
| `saffron-risotto` | BG | Шафран ризото | → „Ризото с шафран“ |
| `raw-tomato-sauce` | FI | Raw Tomato Sauce | untranslated → „Raaka tomaattikastike“ |
| `back-burner-stock` | FI | Jääkaappisivun liemi | meaningless → e.g. „Tähteistä keitetty liemi“ |
| `grandmother-walters-s-biscuits` | FI | Isoisoinne Waltersin sämpylät | wrong person → „Isoäiti Waltersin sämpylät“ |
| `buttered-cabbage` | FI | Voikehkaali | typo → „Voissa haudutettu kaali“ |
| `egg-fried-rice` | FI | Kananmuna-paistettu riisi | awkward → „Munapaistettu riisi“ |
| `swedish-cardamom-rolls` | FI | Ruotsalaiset kardemummaleivokset | → „Ruotsalaiset kardemummapullat“ |
