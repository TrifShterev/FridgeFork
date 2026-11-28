---
project: FridgeFork
register: product            # the app pages; landing, blog, hubs and the SnapMyFridge landing use the brand sub-register (see "Register split")
aesthetic_direction: playful-tactile kitchen ("order tickets on a kitchen rail")
color_strategy: restrained   # warm tinted neutrals, one berry accent, pastels each owning one job
design_system: bespoke — the in-repo UI kit `web/src/ui` (CSS Modules + `--ff-*` tokens)
design_variance: 6
motion_intensity: 6          # one orchestrated signature moment (the spin show), quiet elsewhere
visual_density: 4
source: docs/design/kitchen/system (user-supplied, 2026-11-20) — this file locks it, it does not reinvent it
---

# FridgeFork — locked design language

*"Every screen must read as the same product if placed side by side."*

Read this file FIRST before specifying or building any screen. Any value outside it is a defect. The token
source of truth in code is `web/src/ui/tokens.css`; this file and `docs/design/kitchen/system/tokens.json`
define what goes in it.

## Design Read

Cosy, playful, honest kitchen: a friendly cook talking across the counter. The bet: one memorable
analogue ritual (ring the bell → the fork spins → tickets print and hang on a rail) makes "cook what's
already in your fridge" feel like service, not software.

## Signature

**The ticket rail.** Results are paper order tickets (white, 8px zigzag bottom edge, dashed perforation
under a mono header, berry clip on top, tilts of −1.4° / +1.2° / −0.7°) hanging from a 12px steel rail,
delivered by the hand bell → fork loader → cream ticket printer sequence. All boldness is spent here.
Everything around it stays quiet: soft cards, one accent, plain copy.

Where the signature appears (and nowhere else): Suggestions, Kitchen Home spin hero, landing "dishes"
row, recipe "related" row, menu tickets, the editor preview. Paper-ticket *styling* (mono header +
perforation) may also be used for receipt-like surfaces: shopping list progress, menu totals, the recipe
ingredients card on mobile. No other surface gets tilt, clip or rail.

## Register split

- **product** (app pages, sidebar shell): density discipline, one component vocabulary. If a Save heart
  looks different in two places, one is wrong.
- **brand** (landing, SnapMyFridge landing, blog, hubs, auth panel): larger display type (`display-xl`),
  real food photography, the bell and Caveat notes. Same tokens, same components; only composition and
  scale change.

## Color (locked)

Neutrals are warm and tinted (hue 9–49, chroma 0.005–0.02). Distribution by weight: ~60% neutrals
(page, side, card), ~30% pastel job grounds + ink, ~10% berry.

| role | token | hex | OKLCH | use |
|---|---|---|---|---|
| page | `surface-page` | #fbf5f3 | oklch(97.4% 0.007 39) | behind every screen |
| sidebar | `surface-side` | #fdf9f7 | oklch(98.5% 0.005 49) | desktop sidebar |
| card | `surface-card` | #ffffff | oklch(100% 0 0) | cards, tickets, inputs, tab bar |
| hero | `surface-blush` | #fdecee | oklch(95.7% 0.019 9) | Spin hero, ready-to-cook, Pro card |
| receipt paper | `surface-ticket` | #fffdf9 | oklch(99.4% 0.006 85) | printer paper, shopping receipt |
| text | `ink` | #1f2a44 | oklch(28.8% 0.050 266) | all headings and body |
| text muted | `ink-muted` | #5e6576 | oklch(50.7% 0.028 268) | meta lines, secondary |
| border | `line` | #f1e4e1 | oklch(92.8% 0.015 33) | card borders, dividers |
| border strong | `line-strong` | #efe1de | — | pill buttons, search outline |
| field border | `control-border` | #9a8a90 | oklch(65% 0.021 353) | text field outlines (UI 3:1) |
| perforation | `ticket-dash` | #ead6da | — | dashed ticket lines |
| **accent (only one)** | `berry` | #a3325c | oklch(49.7% 0.152 2) | primary buttons, clips, links, active fork |
| accent hover | `berry-hover` | #8a2a4f | oklch(44.2% 0.134 1) | hover/pressed |
| accent deep | `berry-deep` | #7e2547 | oklch(41.3% 0.126 1) | text on tint, active nav label |
| accent tint | `berry-tint` | #fbe3ea | oklch(93.7% 0.028 358) | active nav, tint buttons, progress track |
| fridge / Snap | `lavender` / `lavender-ink` | #efedfb / #3f3a87 | — | fridge cards, SnapMyFridge, some diet chips |
| planner / success | `mint` / `mint-ink` | #eaf4ec / #24603a | — | planner, "in your fridge", ✓, success |
| list / notices | `peach` / `peach-ink` | #fdf0e3 / #8a4b05 | — | shopping list, "Missing", plan notices |
| kitchen counts | `rose` / `berry-deep` | #fbe8ec / #7e2547 | — | My Kitchen summary |
| danger | `danger` / `danger-tint` | #b3261e / #fde8e4 | — | expires tomorrow/past, delete |
| decoration only | `gold`, `gold-deep` | #f5b82e / #e3a01c | — | bell, BETA sticker, avatar, Fork-o-meter fork. **Never text.** gold-deep always next to a number |
| category dots | `cat-dairy` `cat-vegetables` `cat-meat` `cat-pantry` | #c98a00 #3f7d2a #d1422f #7a5634 | — | dots + CategoryTile only |
| rail / LED | `rail-steel`, `led-green` | #a7aeb5 / #3fbf6a | — | rail gradient, printer LED |

**Contrast (computed, WCAG 2.x):** ink/page 13.2 · ink/blush 12.5 · ink/rose 12.1 · muted/page 5.4 ·
muted/card 5.8 · muted/blush 5.1 · muted/lavender 5.1 · muted/mint 5.2 · muted/peach 5.2 · white/berry 6.6 ·
white/berry-hover 8.3 · berry/page 6.1 · berry-deep/tint 7.7 · lavender-ink/lavender 8.4 · mint-ink/mint 6.6 ·
peach-ink/peach 6.1 · danger/danger-tint 5.6 · white/ink 14.3 · control-border/white 3.3 (UI only) ·
gold-deep/white 2.3 (decoration only, never text). Focus ring: 3px `berry` outline + 2px offset (6.1:1 on page).

Banned in this project: purple/blue glow, gradient text, any second accent hue, grey (non-berry)
shadows, dark mode until a later round, the old parchment/brown palette and the token names
`--ff-parchment-*` (removed in this round).

## Type (locked)

| role | family | package | use |
|---|---|---|---|
| display | Nunito 800/900 | `@fontsource-variable/nunito` | headings, card/ticket titles, wordmark |
| body | Nunito Sans 400–800 | `@fontsource-variable/nunito-sans` | everything else |
| ticket / utility | IBM Plex Mono 600 | `@fontsource/ibm-plex-mono` | ticket headers, printed order, menu totals, dates in history |
| script | Caveat 700 | `@fontsource/caveat` | hand-written notes ONLY: "Ring it!", "Say cheese, fridge!", "Good food. Less waste." Never UI labels |

All four ship Latin + Cyrillic subsets (BG). Self-hosted (CSP `font-src 'self'`), `font-display: swap`,
preload only Nunito Sans latin. Pairing axis: rounded display vs humanist body, plus mono for "printed".

| style | size / line-height / weight / tracking | use |
|---|---|---|
| `display-xl` | clamp(34px → 50px) / 1.02 / 900 / −0.02em | brand heroes |
| `display-l` | clamp(28px → 38px) / 1.04 / 900 / −0.02em | page titles (mobile header 22px) |
| `display-m` | 24px / 1.15 / 900 | section titles |
| `title` | 17px / 1.2 / 800 | card and ticket titles |
| `body` | 15px / 1.5 / 400 (16px in inputs to stop iOS zoom) | default |
| `body-strong` | 15px / 1.5 / 800 | buttons, links, nav |
| `small` | 13px / 1.4 / 600 | meta, ✓ uses, Missing |
| `label` | 12px / 1.3 / 800 / 0.08em uppercase | eyebrows, slot labels |
| `ticket` | 11–12px / 1.4 / 600 mono uppercase | ticket headers |
| `script` | 24–42px / 1 / 700 | notes |

Titles wrap (never truncate on desktop); BG and FI run 20–40% longer. Body measure ≤ 70ch.

## Scales (locked)

- **spacing:** 4 · 8 · 12 · 16 · 20 · 24 · 32 · 40 (`--ff-space-1..10`). Mobile screen padding 16; card padding 18–20; desktop section gap 20; landing section gap 40.
- **radius:** sm 10 · md 14 (inputs, nav items, photos) · lg 20 (small cards, mobile rows) · xl 24 (cards, tab bar) · 2xl 28 (heroes) · pill 999 (buttons, chips, search, avatar).
- **borders:** 1px `line`; fields 1.5px `control-border`; ghost buttons 1.5px `#e9cfd6`-family (`berry-tint` darkened token `line-berry`).
- **shadow (berry-tinted, never grey):** `card-hover` 0 14px 28px −18px rgb(122 37 71/.45) · `button` 0 6px 16px −8px rgb(122 37 71/.8) · `ticket` drop-shadow(0 12px 16px rgb(122 37 71/.16)) · `float` 0 10px 24px −16px rgb(31 42 68/.35) (tab bar, menus).
- **controls:** sm 40 · md 48 · lg 54 px; touch targets ≥ 44px everywhere, primary actions 48–54.
- **layout:** sidebar 256px (rail 76px at 769–1023px), content max ~1180px, phone 390 reference width, floating tab bar 68px with 12px inset.
- **motion:** durations 120 / 200 / 300 ms for UI; easing `cubic-bezier(.2,0,0,1)`. Signature-only curves: ticket drop `cubic-bezier(.2,.8,.3,1.1)` 700ms staggered 150ms; printer 4s eased; fork 3 turns + settle. No bounce anywhere else. **Every animation stops under `prefers-reduced-motion`** (results appear at once). Decorative loops (SnapCard flash, LED) run only while visible and stop after 3 cycles, except during an active spin/scan.
- **icons:** one family — line icons, 1.8px stroke at 20px (22 in tab bar), `currentColor`, in `ui/Icon/icons.tsx`. No emoji anywhere.

## Voice

- **register:** a friendly cook across the counter. Second person, short sentences, kitchen words ("Order up!", "Ring the bell.", "Your 9 products are on the pass.").
- **count honestly:** "Uses 3 of your products", "Missing: Basil", "4 of 5 recipe spins left", "3 of 8 bought". Limits always come from the API (`GET /plans`, capabilities), never hard-coded.
- **never nag guests:** say plainly what needs an account.
- **meta lines** use a middle dot: `Main · 25 min · Easy`. Ticket headers uppercase mono `#01 · MAIN · EASY`.
- **action vocabulary (fixed):** Ring the bell / Spin 3 recipes / Spin 3 menus → "Spinning…" → "Order up!" · Cook this → · Save / Saved · Add to cookbook · Plan it · Add missing to shopping list · Move bought products to my fridge · Snap my fridge → Check what we found → Add N products to my fridge.
- **no em-dashes** in visible copy (use a period or a middle dot), no buzzwords, no fake numbers.
- Status is never colour alone: ✓, "Missing:", "Expires tomorrow" are always spelled out.

## Known deviations (flagged, accepted)

- **Sidebar has 9 destinations** (> ~5): accepted because it's a persistent desktop map, grouped visually as Cook (My Kitchen, My fridge, Suggestions, Search) and Organise (Planner, Cookbooks, Shopping list, My recipes, Diets). Mobile primary nav stays at 5 tabs.
- **"How it works" uses 3 sequence tickets** (`#01 · #02 · #03`): allowed because it is a true sequence and rendered as tilted tickets on the rail, not as three equal flat cards.
