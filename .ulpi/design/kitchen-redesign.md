# Kitchen redesign: build spec

> **This spec binds to `.ulpi/design/DESIGN.md`.** Read that file first.
>
> *"Every screen must read as the same product if placed side by side."*
>
> **Screen references:** `docs/design/kitchen/screens/<Name>{Desktop,Mobile}.dc.html`
> **Component references:** `docs/design/kitchen/system/components/<Comp>/`
> **Plan and wave order:** `docs/redesign-seo-plan.md`

## 0. Global build rules

**Styling**
- Use CSS Modules and `--ff-*` tokens only.
  - stylelint: no hex values and no `rgb()` outside `tokens.css`.
  - eslint: no `style` prop and no `dangerouslySetInnerHTML`.
- Mockup inline styles describe the *look*. Re-express them as tokens and classes; never copy them.

**Copy and selectors**
- Every visible string goes in `web/src/i18n/{bg,en,fi}.json`.
- Every interactive element and every asserted region gets `data-cy="<feature>-<element>"`.
- Keep the existing `data-cy` ids wherever the meaning is unchanged.

**Rendering**
- Every component must be SSR-safe for `renderToString`.
- Never touch `window`, `document`, `matchMedia` or `localStorage` during render; do it in effects only.

**Images**
- Every `<img>` has `width`, `height` and a real `alt`; use `alt=""` only when the image is decorative.
- Product images are always a `CategoryTile`.

**Responsive layout**
| Width | Layout |
|---|---|
| ≥1024px | full sidebar |
| 769–1023px | icon rail with tooltips (`aria-label` on links) |
| ≤768px | floating tab bar plus the mobile header pattern |

- No horizontal page scroll at 360px.

## 1. Shell

### 1.1 AppLayout (app pages) and PublicLayout (landing, auth, legal, about, contact, blog, hubs, snap-my-fridge, 404)

**AppLayout**
- Structure: skip link → `SidebarNav` → `main` (`TopBar`, page) → `TabBar` (mobile).
- `EmailConfirmBanner` and `ColdStartNotice` sit inside `main`, above the page. They reserve their height up front so nothing shifts (CLS).

**PublicLayout**
- Structure: skip link → `PublicHeader` → `main` → `PublicFooter`.
- `PublicHeader`
  - Left: the logo.
  - Nav: My fridge, Suggestions, Diets, Recipes (hubs), Blog, Plans.
  - Right: language, then Log in (ghost) and Sign up (primary). A signed-in user sees the avatar instead of the two buttons.
  - At ≤768px: only the logo, Log in and a menu button (a sheet with the nav). Public pages have no tab bar.
- `PublicFooter` links:
  - Diets, Recipes by cuisine, Recipes by course, Blog, SnapMyFridge, About, Contact, Partners, Terms, Privacy;
  - social links, copyright, and "Good food. Less waste." in script.

**States**
- Route loading: the top progress bar (existing).
- Auth unknown: when the `ff-session-hint` flag is present, show `ShellSkeleton`.
- Pre-launch: `ComingSoonPage` inside `PublicLayout`, with `noindex`.

### 1.2 SidebarNav (`ui/SidebarNav`, ref `SidebarNav/`)

**Structure**
- Logo.
- `<nav aria-label>` with 9 links in two visual groups (an 8px gap and a hairline between them):
  - My Kitchen, My fridge, Suggestions & spins, Search;
  - Meal planner, Cookbooks, Shopping list, My recipes, Diets.
- Then:
  - staff entries (Company, Admin) in a third group;
  - the `SnapCard`, hidden on `/fridge/snap*`;
  - the quote card;
  - footer links: Plans · Account · About · Contact · Blog.

**Active item**
- `berry-tint` ground, `berry-deep` text at 800 weight, `aria-current="page"`.
- Matching rules:
  - Planner and Cookbooks match `/dashboard?tab=planner|cookbooks` and `/dashboard/cookbooks/*`.
  - My Kitchen matches `/:lang` (signed in) and `/dashboard` with any other tab.

**Guest view**
- Planner, Cookbooks, Shopping list and My recipes show a lock icon. The `aria-label` gets ", needs a free account", and the link goes to the sign-up gate (`SaveGateProvider` reason).
- My Kitchen for a guest links to `/:lang` (the landing page).

**Rail mode (769–1023px)**
- Icons only, 76px wide. The label moves into a tooltip and the `aria-label`.
- SnapCard and the quote card are hidden.

**Keyboard and focus**
- Tab through the links in order; the focus ring is visible on the tint.

**`data-cy`**
- Keep `header-nav` on the `<nav>` and `header-nav-<key>` on each link: `fridge`, `recipes`, `search`, `dashboard`, `planner`, `cookbooks`, `shopping-list`, `my-recipes`, `diets`, `company`, `admin`.

### 1.3 TopBar (`ui/TopBar`)
- **Search pill:** 50px tall, up to 640px wide, a real `<form role="search">` with a label.
  - Submitting goes to `/search?q=`, which is gated for guests the same way as today.
- **Language switcher:** keep `header-lang-toggle`, `header-lang-panel` and `header-lang-{xx}`.
- **Avatar button (signed in):** a gold initial or the user's avatar, with a PRO or PREMIUM badge from `/me`.
  - It opens a menu (`role="menu"`): Account, Plans, Log out.
  - Keep `header-avatar` on the button and `header-logout` on the Log out item.
- **Guests:** Log in (`header-login`) and Sign up.
- **On mobile** the TopBar is replaced by the page's mobile header: a title or back button on the left, and the avatar or a context action on the right.

### 1.4 TabBar (`ui/BottomTabBar`, ref `TabBar/`)

**Look**
- Floating: 68px tall, 12px inset from the sides plus `env(safe-area-inset-bottom)`.
- Ground: `surface-card`, with `radius-xl`, `shadow-float` and a `line` border.

**Tabs:** Home · Fridge · Suggestions · Search · More.
- Active tab: a `berry-tint` pill with `berry-deep` icon and label, and `aria-current`.

**More sheet**
- A `Modal` bottom sheet holding, in order: My Kitchen, Meal planner, Cookbooks, Shopping list, My recipes, Scan history, Account, Plans, Diets, About, Blog, Company, Admin, Log out.
- Entries follow the user's permissions; guests get Sign up and Log in at the top.

**`data-cy`:** keep `tabbar`, `tabbar-<key>` and `more-<key>`.

**Never shown** on public pages or at ≥769px.

## 2. Signature components (`features/spin/`, `ui/`)

### 2.1 HandBell (ref `HandBell/`)
- **What it is:** a `<button type="button">` with the label "Ring the bell to spin the fork". It's an SVG drawing; colour is decorative, and the SVG has `aria-hidden`.
- **Props:** `onRing`, `disabled`, `size: 'lg' | 'sm'` (sm is 0.55 scale, for mobile and landing).
- **Motion:** it swings 0.8s on hover or focus-visible, and swings once on click before calling `onRing`. Under reduced motion it stays still.
- **Caption:** a "Ring it!" note in script, `aria-hidden`.
- **States:**
  - idle;
  - disabled while spinning: hidden and replaced by the ForkLoader in the same spot, with the size kept so nothing shifts;
  - disabled with no spins left: `aria-disabled` with a visible reason ("Next spin in 2 h 10 min", via `QuotaWait`).
- **`data-cy`:** `spin-bell`.

### 2.2 ForkLoader (ref `ForkLoader/`)
- **Structure:** a `role="status" aria-live="polite"` region containing:
  - a plate with a fork that spins 3 turns and settles;
  - the message lines "Opening the fridge…", "Asking the eggs…", "Sniffing the cheese…", "Waking up the kale…", "Order up!";
  - a berry fill bar, `aria-hidden`.
- **Timing:** it's driven by `useSpinShow` progress, not by a fixed CSS duration.
- **Announcements:** the live region announces only the first line and "Order up!", not every line.
- **Reduced motion:** no spin; static text "Finding recipes…".
- **`data-cy`:** `spin-loader`.

### 2.3 TicketPrinter (ref `TicketPrinter/`)
- **Look:** `aria-hidden`, cream body.
  - "FridgeFork" wordmark, a blinking `led-green` light and "PRINTING" in mono.
  - Paper on `surface-ticket` reads:
    - `ORDER · TABLE {firstName | "GUEST"}`;
    - one line per result, `#0n {title shortened to 22 chars}`, filled in when the response arrives (placeholder dashes before that);
    - a barcode.
- **Timing:** it prints over the show duration.
- **`data-cy`:** `spin-printer`.

### 2.4 useSpinShow(kind)
- **API:** `{ phase: 'idle' | 'printing' | 'dropping' | 'done', progress, skip(), run(promise) }`.
- **Sequence**
  1. `run()` sets `phase=printing`.
  2. It waits for `max(2500ms, the promise)`, then `phase=dropping` (tickets drop in 150ms apart), then `done`.
- **Skip:** a click anywhere on the rail or hero, or Esc / Enter / Space while focus is in the hero, jumps to `done`. A visible text button "Skip" sits next to the loader (`data-cy="spin-skip"`).
- **Reduced motion:** `run()` resolves straight to `done` with no minimum.
- **Errors:** if the promise rejects, go to `idle` and show the existing error toast or notice. No tickets drop.
- **Focus:** after `done`, focus moves to the rail heading ("Order up! Your 3 recipes", which has `tabindex=-1`).
- **Analytics hooks (W11):** `spin_started` and `spin_skipped`.

### 2.5 TicketRail
- **Structure:** a `<section aria-labelledby>`.
  - Heading:
    - "Printing your tickets…" while printing;
    - "Order up! Your 3 recipes" or "Order up! Your 3 menus" when done;
    - the plain section title before the first spin.
  - Then the 12px steel rail (decorative), and either the `TicketPrinter` (while printing) or a `<ul>` of tickets.
- **Grid**
  - Desktop: `repeat(auto-fit, minmax(300px, 1fr))` with a 24px gap.
  - Mobile: one column; tickets tilt at half angle.
- **Keep:** `results-recipes-heading`, `results-recipes-grid`, `results-menus-heading`, `results-menus-grid`.

### 2.6 RecipeTicket (ref `RecipeTicket/`)
- **Structure:** `<li>` → `<article>`, in this order:
  1. the berry clip (decorative);
  2. a mono header `#0n · COURSE · DIFFICULTY` with the time;
  3. the square photo (`radius-md`), or the course placeholder photo;
  4. the `title` as a link to the recipe; the whole card is not a link, only the title, with a stretched hit area;
  5. diet chips (up to 2, then "+N");
  6. "✓ Uses N of your products" (`mint-ink`);
  7. "Missing: a, b" (`peach-ink`, up to 2 names then "+N") or "✓ Nothing missing";
  8. footer: the Fork-o-meter score with its count (or "New" when the count is 0), the comment count, the save heart (an `IconButton` with `aria-pressed`, using `useSaveGate`), and "Cook this →" (a tint pill link).
- **Variants**
  - `spin`: uses, missing and the drop animation.
  - `browse`: no uses or missing lines, used on the landing page and in related recipes.
  - `preview`: no actions, used in the editor.
- **Optional `footerAction` slot:** "Add missing to list".
- **Tilt:** set by index; hover or focus-within straightens it. Tilt is disabled under reduced motion and on touch devices (`(hover: none)` → 0°).
- **States:** skeleton (ticket-shaped `Skeleton`), unavailable (greyed, "No longer available"), and saved (filled heart).
- **Accessibility:** heading level from a prop (h3 by default); the meta text is real text, not only the mono decoration.

### 2.7 MenuTicket (ref `MenuTicket/`)
- **Contents**
  - Header: `MENU n · THREE COURSES` with `TOTAL 1 H 15`.
  - The `title` (cuisine-based name, as today).
  - A strip of 3 square photos.
  - Mono course lines: `Starter · Bruschetta · 20m`.
  - A missing line or "✓ Nothing missing".
  - Footer: save, "Cook this menu →" (keeps the current link target), and the "borrowed" note where it applies.
- **States:** the same as RecipeTicket.

## 3. Shared UI kit restyle (W1-F)

| Component | Spec |
|---|---|
| Button | Pill-shaped, using `body-strong`. **Variants:** `primary` (berry, `shadow-button`, hover `berry-hover`), `ghost` (white, 1.5px `line-berry` border, hover `berry-tint`), `tint` (`berry-tint` / `berry-deep`), `dark` (ink), `danger` (danger text on a ghost button, or a solid danger in confirmation dialogs), `link`. Old names map: `outline` → ghost, `secondary` → ghost, `gold` → primary. **Sizes:** sm 40, md 48, lg 54; `xl` is an alias of lg. `loading` shows a spinner with `aria-busy`; the label stays visible. |
| Input / Select / Textarea / DateInput | Bold 14px label above the field. Fields are 48px tall, `radius-md`, 1.5px `control-border`, 16px text. Hint in 12px muted. Error: `danger` border, the message linked with `aria-describedby`, and an icon (never colour alone). |
| Chip / Tag | 12px `body-strong` on a pastel ground with the matching ink. Toggle chips use `aria-pressed`; quick-add chips have a dashed border. The plan badge is ink with white text. |
| Tabs | Segmented pill control on `surface-card` with a `line` border; the active tab is `berry-tint` / `berry-deep`. WAI-ARIA tabs, or `<nav>` links when the tabs change the URL (My Kitchen, Account). |
| Card | `surface-card`, `radius-xl`, 1px `line` border, 20px padding. Tones `lavender`, `mint`, `peach`, `rose` and `blush` have no border. `interactive` lifts 2px with `shadow-card-hover`. **A card inside a card is not allowed.** |
| SummaryCard | A Card tone with a round white 38px icon tile, `title`, one large number in `display-m`, an optional sub-line, and exactly one link at the end in `body-strong`. |
| CategoryTile | A square tile (44, 48 or 52px) on the category's pastel tint with its icon (dairy, vegetables, meat, pantry, other) in the category colour. `aria-hidden`, because the product name is beside it. |
| Modal / Toast | `radius-xl`, `shadow-float`; mobile bottom sheet. Toasts sit above the tab bar. |
| Checkbox / Stepper / ProgressBar | Checkbox: berry when checked, 24px box, 44px hit area. Stepper: a pill with 34px −/+ buttons labelled "Less {name}" / "More {name}". ProgressBar: `berry-tint` track with a berry fill, or a mint fill for "bought". |
| Avatar | Gold initial or an image, with an optional plan badge. |
| Skeleton | Uses `line` and a `surface-side` shimmer; stops under reduced motion. |

## 4. Screens, flows and states
Each screen keeps **all** of its current states (loading skeleton, empty, error with retry, locked/upsell, guest notice). Only the layout and look change, plus the additions listed for that screen.

### 4.1 Landing `/:lang` (guest) — refs `Main`, `LandingMobile`
**Flow**
1. The visitor types a product in the hero field (autocomplete).
2. Picking a product adds it to the guest fridge and shows a toast "Added to your fridge".
3. "Open my fridge" goes to `/fridge`.
4. Quick-add chips do the same in one tap.
5. Ringing the bell goes to `/fridge` when the fridge has fewer than 3 products. With 3 or more, it goes to `/recipes`, where the show starts.

**Sections, in order**
1. Hero (brand register): eyebrow, H1, lead, field, chips, photo and bell.
2. How it works (3 sequence tickets).
3. Dishes waiting in fridges like yours (3 `browse` tickets plus "See more recipes", linking to the hubs).
4. Browse recipes (SEO): cuisine and course chip links.
5. Eat the way you like (diet chips linking to `/diets`).
6. As a guest / With a free account (a 2-column comparison).
7. Plans tiers (kept).
8. From the blog (3 cards, filled in W9).
9. SnapMyFridge teaser, linking to `/snap-my-fridge`.

**States**
- Featured recipes: while loading, 3 ticket skeletons; on error, the section is hidden.
- Autocomplete: no match → "No product called '{q}'. Try another word."

**Layout families** (at least 3): split hero, rail row, chip cloud, comparison grid, card row.

### 4.2 Fridge `/fridge` — refs `FridgeDesktop`, `FridgeMobile`
**Page head:** H1 "My fridge", a lead, the FridgeSwitcher button "{name} ({n})", "New fridge" (ghost) and "Snap my fridge" (ghost, goes to `/fridge/snap`).

**Main column**
- **Add card:** Product (autocomplete, with the category name shown under each option), Amount, Expiry date (optional, native `DateInput`) and Add (dark). Quick-add chips below.
- **In your fridge:**
  - Groups by category, each headed by a coloured dot and a count.
  - Each `ProductRow` holds: a CategoryTile; the name; an expiry chip (danger when tomorrow or past, peach within 7 days) or an "Add expiry date" text button; a stepper (whole-number units step by 1, g/ml by 50, otherwise the click-to-edit `QuantityEditor`); and remove (with undo toast, as today).
  - A "Clear all" link (with confirmation).

**Side column**
- **Ready to cook** (blush): two rows, each with a ✓/○ icon and a word: "Recipes · 3+ products — Ready / 2 more", and the same for menus with 6+. Then the "Find recipes & menus" primary button.
- **Use these first:** the 3 soonest expiry dates, with relative dates ("Tomorrow", "Sun", "24 Nov"). Empty: "Add expiry dates and we'll remind you here."

**Mobile**
- Field with Add (+) and Snap (camera) icon buttons, 4 chips.
- A flat list capped at 5 rows, then "+ N more products" expands the rest.
- The Ready panel and its button.

**Removed from this page:** the time and diet filters (they live on Suggestions).

**States:** empty fridge ("Your fridge is empty. Add what you have, or snap a photo."), guest fridge full, and the extra-fridges switcher behaviour (unchanged).

### 4.3 Suggestions `/recipes` — refs `SuggestionsDesktop`, `SuggestionsMobile`
**Head:** H1 "Here's what you can cook", plus "Based on the {n} products in your {fridge} · Edit my fridge".

**Spin hero (blush)**
- Eyebrow "SERVICE IS OPEN", then the heading "Ring the bell. Spin the Fork."
- "Spin 3 recipes" (primary) and "Spin 3 menus" (ghost; disabled with a hint when there are fewer than 6 products).
- "{left} of {limit} recipe spins left" with the reset time from `resetsAt` (it's a rolling window, so say "resets 18:40", never "today"). "Rewind to previous" stays.
- The bell or the ForkLoader on the right.

**Filter chip row:** cooking time as single-select chips, and diet chips with ×, plus a "+ Diet" popover.

**Sections:** the recipe `TicketRail`, then the menus `TicketRail` with MenuTickets. Each rail runs its own `useSpinShow`.

**States**
- Initial load: auto-results render with no show; the show runs only on a user-triggered spin.
- Fewer than 3 products: the hint state, with a link to the fridge.
- Diet or time filters leave nothing: the existing empty notice plus "Clear filters".
- Quota used up: buttons disabled, `QuotaWait`, and the upsell.
- Guest: spinning needs an account, so the gate opens (existing).
- `/me` still loading: queue the click and run it once `/me` resolves; never drop it (deferred bug).

### 4.4 Recipe `/recipes/:slug` — refs `RecipeDesktop`, `RecipeMobile`
**Above the hero**
- Breadcrumbs (desktop): Home › {Course} › {Title}, linking to the course hub. Mobile has back + "Recipe" + a save icon instead.

**Hero (2 columns)**
- Left: the photo, with credit.
- Right:
  - chips for course, diets and cuisine;
  - the H1 and description;
  - meta: time, level, and the servings `Stepper` (moved here);
  - the Fork-o-meter card (average, votes, "Your rating" with 5 fork radio buttons, as in the existing `RecipeRating`);
  - actions: Save, Add to cookbook, Plan it, Print (reusing `RecipeKitchenActions` and its existing gating).

**Body (2 columns)**
- **Ingredients** (a paper-styled card): rows with status chips, "Uses N of your products", and the primary "Add missing to shopping list" (servings-aware, from `RecipeShoppingList`).
- **Method:** numbered steps.
- **Origin line and attribution:**
  - Kaggle: "Recipe adapted from the Epicurious dataset, licensed CC BY-SA 3.0", with a licence link.
  - gotvach.bg: the source link.
  - Web and User recipes: their existing notes.
- "Updated {date}".
- **Comments · {count}** (existing thread).
- **Related recipes:** 6 `browse` tickets in a row.

**States**
- Loading skeleton (existing).
- 404: the NotFound page.
- Private, pending or unavailable notices (existing).
- `!isIndexable` adds `noindex` (no visible change).

### 4.5 Kitchen Home `/:lang` (signed in) — refs `KitchenHomeDesktop`, `KitchenHomeMobile`
**Desktop**
- The spin hero and rail (as on Suggestions), with "All suggestions →".
- A grid of 4 SummaryCards (`auto-fit minmax(230px, 1fr)`):
  - **Fridge** (lavender): count, expiring soon (≤3 days), and the 3 soonest; "View my fridge →".
  - **Planner** (mint):
    - a 7-day dinner strip with a thumbnail or "+";
    - "Add this week to shopping list";
    - locked state for Free;
    - "Open planner →".
  - **Shopping list** (peach): "{n} of {m} bought", 3 checkable rows, "Move {n} bought to my fridge" and "Open list →".
  - **My Kitchen** (rose): saved recipes and saved menus as `{n}/{limit}`, cookbooks, my recipes; "Open My Kitchen →".

**Mobile**
- A time-of-day greeting with the first name.
- A bell promo card linking to `/recipes`.
- 2 stat tiles.
- "Tonight · Dinner" from the planner, or "Nothing planned tonight · Plan dinner".
- My Kitchen links.

**States:** each card loads independently with its own skeleton and error ("Couldn't load. Retry"), so one failure never blanks the page.

### 4.6 My Kitchen `/dashboard` — refs `SavedDesktop/Mobile`, `CookbooksDesktop/Mobile`, `PlannerDesktop/Mobile`
**Head:** H1 "My Kitchen", the `KitchenSearch` field, "Print my saved recipes", and a tabs `<nav>`: Recipes · Menus · Cookbooks · Planner (driven by `?tab=`).

**Recipes tab**
- "Saved recipes {n} / {limit}", then horizontal cards: photo, "SAVED 12 NOV", title, meta, Cook / Cookbook / Plan, and remove.
- The limit note (`UpsellPrompt`).
- Saved menus as MenuTickets.
- My recipes rows with status chips (Published, In review, Private, Rejected) and Edit.
- Mobile rows use a ⋯ menu.

**Cookbooks tab**
- Cards with a 3-photo collage cover (1–2 photos fill a 2-up or 1-up layout; 0 photos show the book icon on rose).
- An upsell tile when the limit is reached.
- `CookbookPage` is styled as the open-cookbook section and keeps the ↑/↓ reorder buttons, labelled "Move {title} up".

**Planner tab**
- Week view: a slot × day matrix (`90px repeat(7, 1fr)`), with a thumbnail and title in each cell, a "Menu" chip, and "+" in empty cells ("Plan something for {slot} on {day}").
- The toolbar keeps Day / Week / Month / Quarter, ‹ Today ›, and "Add this week to shopping list".
- Footer: "Your plan reaches {n} days ahead, up to {date}."
- Mobile: a date-pill strip, a Day ▾ view picker, slot cards, and "Add this day to shopping list".
- Locked state for Free (existing).

### 4.7 Shopping list `/shopping-list` — refs `ShoppingDesktop`, `ShoppingMobile`
- **Head:** H1, lead, "Copy as text" and "Print list".
- **Main:** a progress bar "{n} of {m} bought", the add field, and a **flat** list of rows: checkbox, name · amount, a source line ("For {recipe}" / "For {recipe} · {menu}" / "Added by you" / "Already in your fridge"), and remove. A checked row is struck through, and also shows a ✓ and "Bought" for screen readers.
- **Side:**
  - "Done shopping?" with "Move {n} bought products to my fridge" (disabled at 0).
  - "Fill it from your planner" with "Add this week from planner" (locked for Free).
- **Mobile:** a ⋯ menu (copy, print, clear checked, delete list) and a sticky bottom button "Move {n} bought to my fridge", above the tab bar.
- **States:** empty ("Your list is empty. Add a product, or fill it from a recipe."), list-full notice, move-to-fridge partial result (existing toast copy).
- **Redirects and links:** `/dashboard#shopping-list` redirects to `/shopping-list`. `ShoppingListFloat` links here.

### 4.8 SnapMyFridge `/fridge/snap` — refs `SnapDesktop`, `SnapMobile`; history refs `ScanHistory*`
**Flow**
1. First use shows the consent notice (existing).
2. Capture or drop a photo.
3. Scanning: a lavender `role="status"` panel with a polaroid that flashes and generic popping stickers (no product names until the results arrive), rotating lines, an indeterminate bar, and Cancel.
4. Review in 2 columns:
   - Left: a polaroid of the photo with a script caption "Fridge, {weekday date}", sticker chips for the ticked items, and the privacy note.
   - Right: the "Check what we found" card with three groups (Ready to add / Check these / Not in the catalogue).
     - Rows: checkbox, CategoryTile, name · category, Amount (text), Best before (optional).
     - Alternatives as chips; Search / Skip; "Did we miss something? Add it here"; "Add {n} products to my fridge" (primary); "Take another photo".
5. Done summary, then a link to `/fridge`.

**Kept:** the target-fridge line, the "already in fridge" tag, duplicate messages, the unsaved-changes dialog, tips, errors and retry, quota and upsell, locked and beta states.

**History page**
- Sentence rows: a mono date, a title ("Added 3 products to {fridge}" / "Scan cancelled. Nothing was added." / "We couldn't find any food in that photo") and a status chip. Expand and delete stay.
- Aside: a quota card and "Photos are never kept".

### 4.9 Search `/search` — refs `SearchDesktop`, `SearchMobile`
- **Filter card:** Name or ingredient, Course, Cuisine, Cooking time (chips), Diets (toggle chips).
- **Results:** "{n} recipes found", a grid of horizontal cards (`auto-fit minmax(340px, 1fr)`), and numbered pagination (`<nav aria-label="Pages">`, current page `aria-current`, prev and next kept).
- **Mobile:** a search field, a "Filters" button with a count badge that opens a bottom sheet, and quick chips.
- **No web toggle** in this round.
- **States:** existing (guest locked, empty, error, skeleton).

### 4.10 Diets `/diets` — refs `DietsDesktop`, `DietsMobile`
- A grid of 7 cards. Each has an icon, H3, definition, Eat / Avoid lines, and a toggle button: "Cook with this diet" ↔ "On for your fridge ✓" (`aria-pressed`, using `dietStore`).
- The disclaimer `role="note"`, and a "Not sure what to cook?" blog link (W9).

### 4.11 Auth `/login`, `/signup` — refs `AuthDesktop`, `AuthMobile`
**Layout:** two columns, with no sidebar (PublicLayout without its footer).
- **Left (brand panel):** the bell (decorative, `aria-hidden`; not clickable here), "Your kitchen is waiting.", 3 benefits and 2 mini tickets.
- **Right:** the form.

**Form**
- H1 "Welcome back!" or "Create your free account".
- A tab strip of two links, "Log in" and "Sign up", that switch routes (not ARIA tabs, since they are separate pages).
- **Login:** email, password (show/hide), "Forgot password?", Turnstile, Log in, social buttons, and "Continue as guest" (goes to `/:lang`).
- **Signup:** `SignUpWizard` with its 4 steps and `WizardProgress`.

**Kept:** 2FA steps, lockout, session-expired and password-changed notices.

**Mobile:** the logo, a small bell, then the form.

### 4.12 Plans `/pro` — refs `PlansDesktop`, `PlansMobile`
- An eyebrow, the H1 "More forks, more dinners", and "{plan} is active until {date}" when signed in.
- A Monthly / Yearly toggle (`role="group"`, `aria-pressed`, "save {discountPercent}%").
- 3 plan cards: Free, Pro (blush, "YOUR PLAN" badge when current) and Premium, each with ≤4 bullets and one CTA.
- The VAT note and the "payments coming soon" note.
- A comparison `<table>` with `<caption>`, rows from `ROWS`, values from `GET /plans`. Each row gets a "Learn more" blog link (W9).
- **Mobile:** a segmented Free / Pro / Premium control (ARIA tabs) and one card plus its list.

### 4.13 Account `/account` — refs `AccountDesktop`, `AccountMobile`
**Desktop**
- The H1, a lead, and Log out.
- A section `<nav>`: Profile · Security · Plan · Privacy & data (`?tab=`).
- The overview grid:
  - Left: the current section's content (all current fields kept: phone, address, avatar presets, and so on).
  - Right: summary cards for Your plan (usage meters for spins, saved recipes and extra fridges, plus "Member since {month year}" and "Compare plans") and Security (two-step on/off, password).

**Mobile:** an identity block, a plan pill, menu rows with subtitles (each opens its section) and footer links.

### 4.14 Editor `/my-recipes/new|:id/edit` — refs `EditorDesktop`, `EditorMobile`
**Left column**
- **The basics:** name; course and difficulty as single-select chip groups (`role="radiogroup"`); time and servings; and every existing field (description, prep/cook minutes, cuisine, visibility, language).
- **Ingredients:** rows with ProductPicker, amount, unit, Optional and remove, with ↑/↓ reorder.
- **Method:** numbered textareas.

**Right column:** a live `RecipeTicket variant="preview"` and "How publishing works" (3 steps).

**Mobile:** a sticky bottom bar with Submit (primary) and Cancel.

**No photo, diets or draft** in this round (backlog).

### 4.15 New public pages (in the brand register, using the same components)
- **SnapMyFridge landing `/snap-my-fridge`**
  - Hero: a definition sentence first, plus the SnapCard visual and polaroid.
  - "How it works": 3 sequence tickets.
  - "What it recognises and what it doesn't", with the beta date.
  - FAQ (`<details>` accordion plus `FAQPage`), blog links, and a CTA to `/fridge`.
- **Recipe hubs `/recipes/cuisine/:c` and `/recipes/course/:c`**
  - Breadcrumbs, H1 "{Cuisine} recipes", a localized intro (2–3 sentences), and sibling hub chips.
  - A grid of 24 `browse` tickets (no tilt in grids of more than 3; tilt is reserved for rails of 3 or fewer).
  - Numbered pagination with `?page=` and a self-canonical per page.
  - Empty → 404.
- **Blog index and article** (W9): the slot order from `docs/blog-drafts/README.md` §2.
  - Article column max 70ch, takeaways in a mint card, FAQ as an accordion, feature cards as SummaryCard tones.
  - Recipe cards are `browse` tickets without tilt.
- **404, Coming soon, error:** PublicLayout with a single centred card, the fork drawing, plain copy, and one primary action.

### 4.16 Undesigned pages (W7)
Admin, company, about, contact and legal pages, print pages and modals.
- They use the kit components and Card only.
- Admin and company sub-navs become the Tabs `<nav>` style.
- No signature elements, no tilt, no script font except on About ("Good food. Less waste.").
- Print pages: ink on white, mono only for ticket-like headers, no shadows.

### 4.17 ConsentBanner (W7 UI, W11 wiring)
- A bottom card (above the tab bar on mobile) with `role="region" aria-label="Cookie choices"`.
- Copy: "We'd like to measure how FridgeFork is used. No ads, no selling data."
- Two equal-weight buttons, "Accept analytics" and "No thanks" (there is no dark pattern), plus a "Privacy" link.
- Rendered after mount, reserving no layout space (fixed position), so CLS stays 0. Focus is not trapped.

## 5. Edge cases (all screens)
- **Refresh mid-spin:** results come from the query cache; the show does not replay.
- **Back from a recipe to Suggestions:** the rail shows the last results with no show and keeps its scroll position.
- **Session expiry during an action:** the existing SaveGate "session expired" dialog appears, and the action replays after login.
- **Offline or API down:** the existing `ColdStartNotice`, and error states with Retry on each card or section.
- **Long BG and FI strings:** buttons wrap to 2 lines and never truncate; the sidebar labels wrap; ticket titles are clamped to 3 lines only on tickets.
- **Language switch:** stays on the same page; recipe titles re-fetch in the new language.

## 6. Design Pre-Flight

**Identity lock**
- [x] All values come from `DESIGN.md`; off-system values: 0. The checks are stylelint's hex and `rgb()` bans, plus the visual review at W12.
- [x] One accent (berry), one radius scale, one icon family, and one type pairing (display/body), plus mono and script in limited roles.
- [x] The identity-lock sentence is present. The register split differs only in composition and scale.
- [x] `DESIGN.md` was written first; every screen section binds to it.

**Anti-slop**
- [x] 0 banned fonts (Fraunces is removed), 0 colour clichés; the parchment tokens are removed.
- [x] Layout:
  - "3 equal cards" appears only as tilted sequence or result tickets (a deliberate signature, flagged in `DESIGN.md`).
  - No nested cards: the rule is stated.
  - Numbered markers only on true sequences.
- [x] Copy: no em-dashes in UI strings (to be enforced in i18n review), no buzzwords, real counts from the API.
- [x] Slop and counterfactual tests: the ticket rail, the bell and the cream printer are specific to this brief.
- [x] The Signature is present and confined to the listed surfaces.

**State coverage**
- [x] Every screen keeps its existing loading, empty and error states, and new components define skeleton, error and unavailable states. Edge cases are listed in §5.

**Accessibility**
- [x] Contrast is listed in `DESIGN.md`. All text pairs reach ≥5.05:1; the field border reaches 3.3:1.
- [x] Focus: 3px berry ring, with keyboard paths for the bell, the skip button, ticket links, the stepper, chips and the tab bar.
- [x] Reduced motion: every animation is off and the show is skipped.
- [x] ARIA: status regions (ForkLoader, Snap), `aria-pressed` (save, chips, diet), `aria-current` (navigation), real `<table>`, `<nav>` and radiogroups.
- [x] Touch targets ≥44px; the tab bar respects the bottom safe area.

**Layout craft:** the landing page uses 5 layout families, with one focal point per view (the hero bell or the rail).

**Cognitive load:** the mobile primary nav has 5 items; the 9 sidebar items are grouped (a justified deviation). The fridge add form has 4 fields. Pricing has 3 tiers. There is one primary action per view.

**Scored self-critique** (0–4)

| Axis | Score |
|---|---|
| distinctiveness | 4 |
| hierarchy | 3 |
| consistency | 4 |
| accessibility | 3 |
| state coverage | 3 |
| copy | 3 |
| restraint | 3 |
| motion motivation | 3 |

Total 26/32, and no axis is at 2 or below.
- **Revise and justify 1:** the SnapCard and LED loops now stop after 3 cycles, because an infinite decorative loop broke the "motivated motion" rule.
- **Revise and justify 2:** tilt is off on touch devices and in grids of more than 3, because tilted dense grids hurt scanning.
- **Revise and justify 3:** "spins left today" became "resets {time}", because the quota is a rolling window and the old wording counted dishonestly.

## 7. Build handoff
- **Target agent:** the repo's `frontend` agent (`.claude/agents/frontend.md`). Project ownership rules override the skill's generic agent table: the app is a React 19 + Vite SPA with CSS Modules, no Tailwind and no Next.js.
- **Design system:** bespoke, the in-repo kit `web/src/ui`. Re-theme it with the locked tokens in `web/src/ui/tokens.css`.
- **Instruction:** *Implement exactly this spec. Theme the design system with our locked tokens; do NOT redesign or re-implement its components beyond what this spec lists.*
- **Acceptance criteria, per wave:**
  - `npm --prefix web run lint` and `npm --prefix web run typecheck` are green.
  - At 1280, 900, 390 and 360px, the screen matches its `docs/design/kitchen/screens/*.dc.html` reference in layout, tokens and copy.
  - All states listed for the screen render.
  - Reduced motion removes all animation.
  - Keyboard path works.
  - No new `data-cy` id renames without listing them in the handoff for qa-test.
