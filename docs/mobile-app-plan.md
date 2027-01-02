# FridgeFork — Mobile app implementation plan

Written 2026-12-30. Status (2027-01-02): **M0 is done and every screen is approved. No app code yet; M1 is next.**

**This is the one plan to follow.** On 2026-12-30 the user chose to combine it with the plan made from the project prompt. Two files belong to it:
- `docs/mobile-feature-parity.md`: the 38 web features with API and gaps. It is the checklist for "same as the web".
- `docs/mobile-aso-plan.md`: how people find the app in the stores (ASO).

`docs/mobile-native-plan.md` (Plan B) and `docs/mobile-plan-comparison.md` only show how the decision was made.

This is the build plan for the React Native app. The strategy and the earlier decisions stay in `docs/deployment-plan.md` (§6 sign-in, §7 design, §8 React Native, §9 Google Play, §10 App Store, §13 Tracks 4–8). This file adds the order of work, what the code looks like today, the set-up of this PC and the gate of each milestone. Task numbers such as T7.1 are the ones in that plan. Where the two differ, §9 of this file lists the change.

## 1. Decisions

| # | Decision | Date |
|---|---|---|
| 1 | React Native with Expo, not Capacitor | 2026-12-16 |
| 2 | Light theme only in v1 | 2026-12-16 |
| 3 | Missing mockups come from an agent with the design skill; the user approves each screen before it is built | 2026-12-16 |
| 4 | RevenueCat for in-app purchases, Maestro for app tests | 2026-12-17 |
| 5 | The user publishes as a private person in both stores | 2026-12-23 |
| 6 | **Android is built and tested first.** The code stays shared. ~~The App Store follows after the Google Play release~~: changed by #15 | 2026-12-30 |
| 7 | **App ID `com.fridgefork.app`** in both stores, permanent. Stage builds: `com.fridgefork.app.stage`; local builds: `com.fridgefork.app.dev`. All three can be installed side by side | 2026-12-30 |
| 8 | **Test devices: the user's Android phone and the emulator on this PC.** No iPhone yet; one is needed for M11 | 2026-12-30 |
| 9 | **Combined plan:** this plan plus the feature matrix, stricter API client, offline ticking, more tests, language sync, My recipes and the documents from Plan B | 2026-12-30 |
| 10 | **Jest and React Native Testing Library are allowed in `mobile/` only.** The web keeps Cypress as its only UI test tool | 2026-12-30, as part of #9 |
| 11 | **Push notifications are a separate project** after the Google Play release and before the iPhone release. This app only keeps a place for them. The order is open again because of #15, see D5 | 2026-12-30, as part of #9 |
| 12 | **Store search (ASO) is part of the plan**, as milestone M9 | 2026-12-30 |
| 13 | **Working without a connection is part of Pro, Premium and Business only.** Free accounts and guests see a clear message (§3.6) | 2027-01-02 |
| 14 | **The cook of the app replaces the blue fridge on the landing page of the website** (T5.7), with the dinner from the user’s picture on the tray: burger, salad, fries and cake | 2027-01-02 |
| 15 | **The app comes out in both stores on the same day.** The website always shows the App Store and Google Play together | 2027-01-02 |
| 16 | **Every desktop landing page of the website has a banner about the app**: the phone screen stays on, and the app works even without internet (T5.8) | 2027-01-02 |
| 17 | **Logged-in people see links to both stores in the side menu of the website**, under the quote card (T5.9) | 2027-01-02 |

Open decisions are in §8.

## 2. What we have and what is missing

| Area | Today | Missing for the app |
|---|---|---|
| Design | Kitchen system (`tokens.json`, brand book, 14 components) and 17 phone mockups | The screens in §5.2 and the native guide |
| API | 262 operations; 139 are Admin, Company or jobs, so the app needs at most 123. Same endpoints and DTOs as the web | The gaps in §4 |
| Sign-in | Password, two-step login, Google and Facebook on the web. Apple and connected methods are being built on `feature/sign-in-providers` | A session without cookies, sign-in from the app |
| Session refresh | HttpOnly cookie plus an `Origin` check (`RefreshCookies.cs`). A native app has neither | `/auth/native/*` (§4.1) |
| Bot check | Turnstile token required by login, sign-up, contact and withdrawal | Play Integrity on Android, App Attest on iOS |
| Billing | Stripe only. `PaymentProvider.GooglePlay` and `AppStore` exist but are unused. `SubscriptionDto` does **not** say who runs the subscription | Store billing and a `provider` field (§4.3) |
| Texts | 4,382 texts per language in bg, en and fi; about 2,255 are for screens the app has | Shared from one place (§3.2) |
| Web logic | Many helpers have no browser code: quantities, dates, plan limits, planner dates, shopping list, scan review, error handling | Moving them to `packages/shared` |
| Store presence | Nothing: no store texts, no pictures, no link from the website to an app | `docs/mobile-aso-plan.md` |
| Push, comment reports, minimum app version | No push and no minimum version. A `Reports` table exists since Phase 1, but only for recipes, and no endpoint uses it | §4.4 |
| This PC | Android Studio 2026.2.3, Android SDK 37, a "Medium Phone API 37" emulator with Google Play, hardware acceleration works, Node 24 | §6 |

## 3. Architecture

### 3.1 Technology

| Part | Choice | Why |
|---|---|---|
| Framework | **Expo**, the newest stable SDK on the day M1 starts | SDK 58 (React Native 0.88) is stable. SDK 59 (React Native 0.89) is in beta and planned for early January. Do not start on a beta |
| Navigation | Expo Router with typed routes | Screens are files; deep links work without extra code |
| Data | TanStack Query with a second Orval target | The same hooks as the web |
| Tokens | `expo-secure-store` (Android Keystore, iOS Keychain) | The refresh token never goes in plain storage |
| Other local data | `expo-sqlite` as a key-value store: guest fridge, language, saved query results, waiting changes | One store for everything offline (§3.6); same schema-versioned format as the web |
| Drawing and motion | `react-native-svg`, Reanimated, `expo-image`, `expo-haptics` | Ticket edges, the bell, the fork loader, recipe photos |
| Camera | `expo-camera`, the system photo picker, resize to a 1,600 px JPEG | The picker needs no photo-library permission |
| Texts | i18next with the same JSON files | Check plural rules for bg and fi on the phone's JavaScript engine in M0; the sources disagree on whether it needs a polyfill |
| Builds | Local Gradle builds for daily work; Expo's cloud for store and iPhone builds | Local builds do not use the free cloud allowance (15 Android and 15 iOS builds a month) |

### 3.2 Folders

```
mobile/                      the Expo app, with its own package.json and lock file
  src/app/                   routes (Expo Router; the default folder since SDK 58)
  src/api/                   Orval output, the RN mutator, the token store
  src/ui/                    component kit, same names as web/src/ui
  src/features/<feature>/    same feature names as the web
  .maestro/                  app test flows (owner: qa-test)
  app.config.ts  eas.json  orval.config.ts
packages/shared/             no runtime dependencies at all
  i18n/                      bg.json, en.json, fi.json, groups.json
  src/                       helpers without browser or React code
  theme/                     generated from tokens.json
```

**No npm workspace.** `web/` and `mobile/` keep separate `package.json` and lock files, and each links `packages/shared` as a local package. Reasons:
- Expo fixes the React version (19.3.0 in SDK 58) while the web is on 19.3.1. Expo's guide warns that two React versions in one app cause runtime errors.
- CI, the deploy workflow and the Docker test images all run `npm ci` inside `web/` with `web/package-lock.json`. A workspace would move that lock file and change every one of them.

**What the move touches (T7.0).** The web build reads the texts and helpers from the new place, so `tests/env/web.Dockerfile`, `tests/env/cypress.Dockerfile`, `web/scripts/check-i18n.mjs` and the CI build must copy or read `packages/shared`. Do it in one pull request, at a moment when no other web branch is open.

**Helpers that need a small split first,** because they mix pure logic with React, storage or images: `planLimits`, `session`, `fridgeStore`, `basketModel`, `spinRounds`, the avatar presets and `countries`.

**Language functions the app does not have (found in M0).** Hermes, the app's JavaScript engine, has `Intl.NumberFormat`, `DateTimeFormat` and `Collator`, but not `PluralRules`, `DisplayNames`, `ListFormat` and `RelativeTimeFormat`.
- Plurals are right without it: i18next falls back to "1 = one, everything else = other", which is the rule in all three languages. A fourth language with more plural forms would need the real function. A test guards 1, 2, 5 and 21.
- Five places in the web code that the app shares or repeats need the others: country names (`countries.ts`, `ChooseShop.tsx`), language names (`userRecipeErrors.ts`), "a, b and c" (`usePantryReminder.ts`) and "2 days ago" (`ui/format.ts`).
- First choice: load the FormatJS replacements for these functions once at app start, with data for `bg`, `en` and `fi` only, so the shared helpers stay as they are. To be tried in M1; not tested yet.

### 3.3 Three app variants

| Variant | App ID | API | Installed from |
|---|---|---|---|
| `development` | `…app.dev` | The local API on this PC, through `adb reverse tcp:5180 tcp:5180` (emulator, or the phone on USB) | Local build |
| `preview` | `…app.stage` | `stage-api.fridgefork.com` | Local or cloud build, **only on the user's own phone** |
| `production` | `com.fridgefork.app` | The production API | Google Play |

- **Stage is behind Cloudflare Access.** The `preview` app sends its own service token as headers, also on photo requests. Anyone who has the file can read a token inside an app, so: a separate token, never on Google Play, revoked if the file leaves the user's phone. The build fails if a `production` build contains any stage value.
- **Plain HTTP** is allowed only in `development`.
- **E-mail links on stage** cannot open the app directly, because Google cannot read the link file behind Access. Stage uses the address scheme `fridgefork-stage://`; real links are tested on production.

### 3.4 Navigation

```
Root: session · language · update check · error boundary
├─ Tabs: Home · Fridge · Suggestions · Search · More
├─ Recipe              → comments, [sheet] add to plan / cookbook / list
├─ Kitchen             recipes · menus · cookbooks · planner → menu editor, cookbook
├─ Shopping list       → shop
├─ Snap (full screen)  tips → camera or gallery → preview → progress → review → done
├─ My recipes          → editor
├─ Account             profile · security · connected methods · language · privacy · plan
└─ Before sign-in      first start · log in · code · sign-up (4) · forgot · new password · confirm · legal gate
```

- The five tabs are the ones of the approved phone mockups. The shopping list is two taps away, so it also gets a shortcut on the app icon.
- Every screen has a stable address. A link to a private screen first asks for sign-in and then continues. This is also all that push needs later.

### 3.5 API client

| Topic | Rule |
|---|---|
| Timeout | 20 s; 90 s for a photo. Leaving a screen cancels its requests |
| Session | One refresh at a time. After `session-expired` back to login, without losing the guest fridge |
| Errors | No connection, timeout and server error are three different messages, with the same texts as the web |
| Cache | 60 s fresh, as on the web; refreshed when the app comes back to the foreground; cleared at logout |
| Photo | 1,600 px JPEG, upload with progress, one `Idempotency-Key` per photo. After an interruption the same key returns the same scan, so nothing counts twice |

### 3.6 Offline

**Only for Pro, Premium and Business** (the user’s decision, 2027-01-02).

| Data | Pro, Premium, Business | Free and guests |
|---|---|---|
| Shopping list | Read, **and tick products off** | A clear message (`AppOfflineFree`) |
| Fridge, and the last 50 opened or saved recipes | Read | The same message |
| Everything else | A clear offline message (`AppOffline`) | The same message |

- **The server decides:** a new right `canUseOffline` in `GET /me` and `GET /plans` (T6.8). The app never works it out from the plan’s name.
- Without a connection the app uses the right from the last time it was online. When the next answer says "no", it first sends the waiting ticks and then deletes the offline copies.
- For Free accounts nothing is kept on the phone for offline use. What is already open stays on the screen; a tick without a connection is taken back with a message.
- **A guest’s fridge exists only on the phone, so it is never deleted.** It is shown again as soon as there is a connection.
- `AppOfflineFree` names Pro and Premium but has no "See plans" button, because plans and prices cannot load without a connection. `AppPlans` lists the feature.

- Ticking off is the only change that can wait. The last one per product is sent when the connection returns; a product removed elsewhere is dropped without an error.
- Unsent changes are visible, and logout warns about them.
- More offline writing would need version numbers in the API first.

### 3.7 Tests

| Layer | Tool | Where |
|---|---|---|
| Logic: helpers, forms, session, offline queue, errors | Jest | Every pull request that touches `mobile/` or `packages/` |
| Components: forms, states, accessibility labels | React Native Testing Library | The same |
| App against the API (`Testing` environment, fake AI) | Jest | The same |
| Whole flows | Maestro | Android emulator on this PC; iPhone simulator in Expo's cloud in M11 |
| Look | Gallery screen, compared by the user | M2 |
| Camera, e-mail links, slow network, TalkBack | By hand | The user's Android phone |

API rules that xUnit already covers are not tested again.

## 4. Backend work

All additive: no existing endpoint changes for the web. One .NET agent at a time.

### 4.1 Sessions without cookies (T6.1)

- A separate group `/auth/native/*`: login, two-step code, register, refresh, logout. Same handlers and rules as the web; the refresh token is in the response body.
- **The web endpoints never return a refresh token in the body, and the native ones never read the cookie.** Otherwise a script injected into the web page could ask for the token, and the HttpOnly cookie would protect nothing. Requests with an `Origin` header are refused.
- A token family records whether it is `web` or `native`, and works only on its own endpoints. This needs a column on `RefreshToken` (domain-data).
- **An interrupted refresh:** the 30-second grace window (PR #46) helps when the app restarts at once. A phone may kill the app after the server has replaced the token but before the app has stored it, and the next start can be hours later. Test this case and decide then whether native families need a longer window. Merge PR #46 first.
- Admin and SuperAdmin accounts are refused in the app; the admin area is web only.
- **Rate limits:** login allows 10 requests a minute per IP address, and phones on a mobile network often share one. Review the limit before launch.

### 4.2 Sign-in with Google, Facebook and Apple (T4.6)

Recommended (decision D1): the app opens the **existing web flow in the system browser** for all three providers.
1. The app makes a random secret and opens `/auth/external/{provider}/start` with its hash.
2. After the provider, the server sends the browser to the app's link with a one-time code, valid for about a minute.
3. The app exchanges the code and the secret for a session, a two-step challenge or a sign-up ticket. Without the secret the code is useless.

One mechanism replaces three token checks and two extra SDKs, and Apple on Android already needs it (deployment plan §12 #10). On iPhone, Apple's own button is added in M11.

### 4.3 Purchases (T6.2)

- RevenueCat webhook → `Subscription` with provider `GooglePlay` or `AppStore`. The webhook is checked with a secret, stored once per event and processed once, like the Stripe one.
- `SubscriptionDto` gets **`provider`**. The web then shows "Managed in Google Play" and hides Cancel, Resume and Withdraw; the app shows "Managed on the web" for Stripe plans.
- **One running subscription per account.** The app does not show the purchase button when a web plan or a Business plan runs; the web checkout already refuses with `subscription-exists`. If two still arrive at once, keep the later end date and alert an admin.
- The purchase is tied to the FridgeFork account, not to the phone: RevenueCat gets the user ID.
- **Deleting the account does not cancel a store subscription.** The delete screen says so and links to the store's subscription page.
- The purchase button shows the store's own price (`docs/billing/store-prices.md`).

### 4.4 Other gaps

| Task | Work |
|---|---|
| T6.3 | Play Integrity for native login and sign-up, first on Android. The emulator and builds from this PC do not pass it, so Development, Testing and stage use a fake, as Turnstile does today |
| T6.4 | `assetlinks.json` on the web host (e-mail confirmation, password reset, sign-in return, **recipe links**). The iPhone file follows in M11 |
| New | `language` in `PUT /me/preferences`. Today a changed language never reaches the server, so e-mails keep the language of the sign-up. The web uses it too |
| T6.6 | Report a comment, hide a user's comments, "Reported" filter for admins |
| T6.7 | `minAppVersion` in `GET /site-status`, and a CI check that fails on a breaking API change |
| T6.8 | `canUseOffline` in the plan rights (`Capabilities.cs`), `GET /me` and `GET /plans`: on from Pro upwards and for Business, off for Free. No database change. Needed for M5 |

## 5. Screens

### 5.1 App v1

Tabs: Home, Fridge, Suggestions, Search, More. "Reference" is what the builder copies.

| Screen | Reference | Milestone |
|---|---|---|
| Home (guest and signed in) | Mockups Landing, KitchenHome | M3 |
| Fridge, add product, diets | Mockups Fridge, Diets | M3 |
| Suggestions and spin | Mockup Suggestions | M3 |
| Recipe with diet, allergy note and nutrition | Mockup Recipe | M3 |
| Search | Mockup Search | M3 |
| Log in, sign up, forgot password, two-step login | New mockups (§5.2) | M4 |
| Legal re-acceptance, confirm e-mail | New mockups | M4 |
| Saved recipes, menus, menu builder | Mockup Saved + new mockups | M5 |
| Cookbooks, planner | Mockups Cookbooks, Planner + new mockups | M5 |
| Shopping list, Shop the Fork | Mockup Shopping + new mockups | M5 |
| Extra fridges | Mockup Fridge + new mockup | M5 |
| SnapMyFridge and scan history | Mockups Snap, ScanHistory + new mockups | M6 |
| Account, security, connected methods, export, delete | Mockup Account + new mockup | M7 |
| Comments and ratings, report and hide | New mockups | M7 |
| Plans and purchase | Mockup Plans + new mockup | M8 |
| My recipes: write, edit, ask to publish | Mockup Editor + new mockup | M7 |

**Web only:** Admin, Company, buying Business, printing (the app shares instead), blog and landing pages. Terms, Privacy, Contact and Withdrawal open in the in-app browser.

**Offline:** see §3.6.

### 5.2 Mockups to make (T5.2)

First only what no phone page shows today. On 2027-01-02 the user asked for **every** missing app screen, so all screens of app v1 now have a mockup; nothing is taken from "the web page at 390 px" any more.
1. App icon (normal, Android adaptive and one-colour) and splash screen
2. First start: what the app does, language, camera explanation
3. Log in and sign up with the three providers
4. Connected sign-in methods
5. Plans with store purchase, "Managed on the web", Restore purchases
6. Report and hide a comment
7. Update required
8. Offline states and changes that wait
9. On the website: one page about the app, the install bar, and the landing page with the cook
10. Store screenshots and the Play banner, in three languages (at the end, from the real app)

**State (2027-01-02): 1–9 are drawn, and the user has approved every screen.** Number 10 comes at the end. 111 boards, page "Phone app" on the design canvas, and the same files in `docs/design/kitchen/screens/` (`App*.dc.html`, `InstallBarMobile.dc.html`, `WebLanding*.dc.html`, `WebSnapDesktop.dc.html`, `WebSideMenuDesktop.dc.html`). A new or changed screen needs the user’s approval before it is built. Notes for the build:
- The page holds **every** app mockup in the order of use, because the user wants to see them together before approving. 12 of them (`AppHomeGuest`, `AppHome`, `AppFridge`, `AppSuggestions`, `AppSearch`, `AppRecipe`, `AppDiets`, `AppSnap`, `AppScanHistory`, `AppSaved`, `AppCookbooks`, `AppPlanner`) are app versions of the website's phone mockups: page colour of today's tokens (the old ones are beige), room for the status bar, "Share" in place of "Print", no "Found on the web". Build the app from the `App*` files; the old files stay for the website. `AuthMobile` and `PlansMobile` are replaced by `AppLoginMobile` and `AppPlansMobile`. Numbers in all mockups (limits, prices) are examples.
- **46 screens were added on 2027-01-02.** Texts are the website's own (`en.json`) where the website has the screen. By group:
  - Without an account: `AppNeedAccount`, one sheet for every action that needs an account (save, cookbook, plan, shopping list, fork rating, comment). The sentence names the action, and the app finishes it after log in or sign-up.
  - Sign-up steps 2–4: `AppSignupProfile`, `AppSignupPlan`, `AppSignupAgreements`. Codes and e-mail links: `AppCode`, `AppCodeRecovery`, `AppForgot`, `AppForgotSent`, `AppNewPassword`, `AppLinkInvalid`, `AppEmailConfirmed`, `AppHomeConfirm` (banner), `AppLegal`.
  - Fridge and search: `AppFridgeEmpty`, `AppFridgeItem`, `AppFridgeSwitch`, `AppSuggestMenus`, `AppSearchFilter`.
  - Recipe: `AppRecipeFull` (the scrolled page: method, nutrition, Fork-o-meter, comments), `AppPlanMeal`, `AppAddCookbook`.
  - SnapMyFridge: `AppSnapLocked` (also the pattern for other features a plan does not include), `AppSnapPrivacy`, `AppSnapCamera` and `AppSnapPreview` (added during the review of group 4: the camera with the gallery and the tips, and one look at the photo before it counts), `AppSnapReview`, `AppSnapSearch`, `AppSnapDone`, `AppSnapEmpty`.
  - My Kitchen: `AppRecipeActions` (the sheet behind the three dots of a saved recipe; the recipe page itself has the buttons Cookbook, Plan and Share), `AppMenus`, `AppMenuEditor`, `AppCookbook`, `AppMyRecipes`, `AppEditor` and `AppEditorIngredient` (the fields of the website's form: no photo upload and no "Save draft", because the server has neither; optional fields are under "More details"), `AppPlannerWeek`, `AppPlannerMonth`, `AppPlannerQuarter`. `AppSaved` shows a page that is not full; the note "All … spots are full" with the link to the plans stays as a state of it. In the planner, a "Today" button appears when another period than today's is open.
  - Shopping list rules: products still to buy come first and bought ones move down (as on the website). "Delete list" asks first. "Shop missing products" is shown only when the Admin switch is on; without the plan for it, it opens a screen laid out like `AppSnapLocked` with the website's text. When a shop is remembered, the app opens step 2 at once. Search words are in the language of the shop. "Share" opens the phone's share window, which can also copy the text. Printing stays on the website.
  - Shopping: `AppListActions`, `AppListEmpty`, `AppShopChoose`, `AppShopReview`, `AppShopGo` (the shop names are invented).
  - More and account: `AppMore`, `AppMoreGuest`, `AppHelp`, `AppAccount`, `AppProfile`, `AppAvatar`, `AppSecurity`, `AppTwoStepOff`, `AppNewCodes`, `AppTwoStepPassword`, `AppTwoStep`, `AppRecoveryCodes`, `AppPrivacy`, `AppDeleteAccount`, `AppLanguage`.
- **Not drawn on purpose:** short questions and name forms (rename or delete a fridge, menu, cookbook, recipe or scan; clear the fridge; name a new fridge or cookbook). They use the sheet of `AppDisconnect`. Loading and error states follow `AppOffline` and the design system. About, Contact, Terms, Privacy and Withdrawal open in the in-app browser.
- **Different from the website; approve these with the mockups:**
  - Sign-up step 3 shows three plans instead of five cards. Monthly or yearly is chosen in `AppPlans` after the account exists, because Google Play sells the plan. The step shows the monthly price.
  - Sign-up step 2 asks for the country before the phone number, so the app can fill in the country code. Address, city and postcode sit behind "Address · Optional", closed at first.
  - Sign-up step 4: no consent is ticked beforehand, as on the website.
  - Every password field has a show/hide button.
  - **Phone number:** the user approved the step with the field required, as on the website (2027-01-02). To check before the iPhone version (M11): the server requires a phone number at sign-up, but uses it only for codes by text message, which are switched off. Apple’s rules do not allow an app to require personal data it does not need, and the GDPR asks for the same. Making it optional would be a change on the server, the website and the app.
  - Two-step login opens the authenticator app (`otpauth://` link) instead of showing a QR code; the key stays on the screen for when nothing opens. The app says "two-step login" everywhere; the website still says "two-factor authentication" in the account.
  - Turning on two-step login asks for the password first, as the server requires. An account without a password skips that sheet.
  - Code fields have a "Paste" button. The app cannot open the authenticator app from the log in screen, so there is no such button there.
  - A new password is typed twice, as on the website (the user’s choice, 2027-01-02). The eye button shows or hides both fields; the first field asks the phone’s password manager for a suggestion.
  - Sign-in methods: "Change" (password set) and "Set one" send the same e-mail link as "Forgot password". The website shows that link only when no password is set. "Connect" uses the sheet of `AppDisconnect` with a berry button and the website’s texts.
  - `AppLinkInvalid` serves both e-mail links. An old confirmation link gets the button "Send the link again", or "Log in" without a session.
  - `AppDeleteAccount` warns that the Google Play subscription goes on (only when one runs). An account without a password confirms with the word DELETE, as on the website.
  - `AppAccount` no longer repeats My recipes, SnapMyFridge history and the small links; they are in `AppMore` and `AppHelp`.
  - `AppHelp`: Contact, About, Privacy, Terms and Withdrawal open in the in-app browser. "Open-source licences", "Rate the app" (a link to the store) and the version number are new, for the app only.
  - Offline: `AppOfflineList` and `AppOfflineFridge` are the normal screens without what needs a connection (add, remove, search, "Find recipes"). `AppOfflineRecipes` is the list behind "Recipes you opened" in `AppOffline`.
  - `AppSplash` shows the app icon only, because Android shows one picture there.
  - Since 2027-01-02 these screens are for Pro and Premium only; `AppOfflineFree` is what Free accounts and guests see. `AppPlans` has the line "The app works without a connection" for both plans.
  - **The app itself is made for phones only; there is no second web app.** `AppPage` is one new page on the existing website, with the website’s own header. It shows the cook of the start screen and is switched off until the release.
  - `AppPlanPlay`: "Change plan" opens `AppPlans` and goes through the store’s own change; "Cancel in Google Play" opens the store’s subscription page. A cancelled plan says "Ends on …" in place of "Renews on …". A plan from a company uses `AppPlanWeb` with the website’s text "Your plan is managed by …".
  - `AppPlans`: the tab "Free" has no price and no purchase button. The 7 free days show only to people who can still get a trial. The yearly price is chosen at first (approved 2027-01-02).
  - `AppFridgeItem` has quick dates (tomorrow, 3 days, 1 week). `AppSnapDone` leads straight to recipes.
  - `AppLanguage` promises e-mails in the chosen language, so it needs gap G4 (`language` in `PUT /me/preferences`).
- **T5.7 · Landing page of the website with the cook** (`WebLandingDesktop`, `WebLandingMobile`; the user’s request, 2027-01-02). Does not depend on the app and can be built at any time after the approval. Owner: `frontend`, then `qa-test`.
  - Only the character changes: `LandingHero.tsx` shows the cook with the dinner tray in place of `fridge-hero-*.webp`, without the picture frame. Texts, bell, buttons and links stay.
  - New pictures in `web/public/images/landing/` in the same two widths (420 and 768 px), see-through background, made from `assets/app-start/cook-dinner-tray-full.webp` (1328 px). It is the largest picture of the first view; a first try gave 24 and 50 KB, lighter than today (41 and 94 KB).
  - The app’s start screen keeps the empty tray, because the tapped products land on it.
  - New `landing.imageAlt` in three languages: it still says "A smiling blue fridge …".
  - Delete the old pictures after a search for other uses. Update the specs `landing-featured`, `ui-review-w12` and `visual-redesign`, and the picture baselines through the container.
- **T5.8 · Banner about the app on every desktop landing page** (the user’s request, 2027-01-02). Owner: `frontend`, then `qa-test`.
  - Where: the landing page below the first section (`WebLandingDesktop`), the SnapMyFridge page below the first section (`WebSnapDesktop`) and the page about the app (`AppPageDesktop`). A landing page added later gets it too.
  - What: "Your phone screen stays on" (while you cook and while you shop) and "The app works even without internet" (list, fridge and last recipes, with Pro and Premium). **The plan must stay in the second text**, because working offline is not part of Free (#13). The texts fit at 1440 and 1024 px in all three languages.
    - bg (draft): „Екранът на телефона не угасва“ – „Докато готвиш и докато пазаруваш.“; „Приложението работи и без интернет“ – „Списъкът, хладилникът и последните рецепти, с Про и Премиум.“
    - fi (draft): ”Puhelimen näyttö pysyy päällä” – ”Kun kokkaat ja kun olet kaupassa.”; ”Sovellus toimii myös ilman nettiä” – ”Ostoslista, jääkaappi ja viimeisimmät reseptit, Pro- ja Premium-paketeissa.”
  - With a phone picture, both store buttons and the QR code. The page about the app has those right above, so its banner shows only the two points.
  - Colour: **apricot** `#ffcfae` with soft circles `#ffe3cf`, dark text, white icon circles with berry icons. Chosen by the user on 2027-01-02 out of four (butter yellow, lavender, apricot, sky blue); the first version in berry was too loud. The two colours are not tokens yet: add them.
  - Desktop only, from 1024 px. Phones have the install banner (ASO plan W2); the page about the app shows the two points on phones as well.
  - One component and one small phone picture in WebP with fixed width and height, loaded late, so that the page does not jump or get slower.
  - **Switched off until both stores are live** (M12), with the same setting as the other store links.
- **T5.9 · Both stores in the side menu** (`WebSideMenuDesktop`; the user’s request, 2027-01-02). Owner: `frontend`, then `qa-test`.
  - In `SidebarNav.tsx`, between the quote card and the small links. Only for logged-in people, and only when both stores are live (same setting as T5.8).
  - **Official badges, not plain icons:** Apple and Google do not allow their icon alone for this (rules below). 40 px high (Apple’s smallest size), one under the other, App Store first, 10 px between them. Side by side they do not fit into 224 px.
  - To make room, the side menu keeps only "Plans" and "Account" as small links. "About", "Contact" and "Blog" are already at the bottom of every page. Height of the menu, measured: 911 px in English and 959 px in Bulgarian and Finnish (the two handwritten texts need one line more there); with the three links it is 44 px more. In a lower window the menu scrolls, as it does today.
  - The links open the store page in a new tab (`rel="noopener noreferrer"`) and carry the campaign name of the side menu (ASO plan §8).
  - Hidden on the narrow icon menu (769–1023 px), on phones and in print, like the quote card today.
- **The photo needs the text of `AppSnapPrivacy` before the first one is sent**, from the camera or the gallery: it is also the camera explanation (one screen in place of two, user's choice 2027-01-02). It says "AI providers" and names no company and no country, because the service can change; the privacy policy it links to says that the service is in the United States, and that sentence must stay there. Before the store forms are filled in (ASO and release milestones), check the text against the stores' rules on sharing data with AI services. Order: `AppSnapPrivacy` → the phone's own question → `AppSnapCamera` → `AppSnapPreview` → `AppSnap`. After the first time the app opens `AppSnapCamera` at once. `AppSnap` names no food while it scans, because the answer is not there yet (same rule as `SnapLoader` on the website). When all photos of the day are used, `AppSnapCamera` is replaced by the look of `AppSnapLocked` with the time of the reset.
- The golden bell of the start screen (`bell-gold.webp`) is used everywhere in the app: Home, Suggestions, `AppOffline`, `AppEmailConfirmed`, `AppSnapDone`. The flat bell stays on the website only. `AppFridge` shows the food drawings of the start screen. The cook with the empty tray stands in the empty fridge (`AppFridgeEmpty`), and its quick-add buttons carry the same 8 food drawings. `AppSuggestMenus` is the Suggestions screen after Menus: same top with the bell, the picked button in berry. Buttons drawn 40 px high there get a touch area of 48 dp in the app.
- `AppLogout` now lies over the Account screen, where "Log out" is.
- App icon: **the cook from the logo** (`AppIconChef`), chosen by the user on 2026-12-31. `AppIconFork` stays on the canvas as "not used".
- The start screen was redrawn on the user’s request, to be as playful as the web landing page (`AppStartMobile`, `AppStartReadyMobile`, `AppStartMobileBg`, `AppStartMobileFi`). The user taps 3 products, they fly onto the cook’s tray and stay there, the speech bubble answers, and the bell starts to ring. The bell opens Suggestions, which needs 3 products (`RECIPES_AT`, as on the web). The products go into the guest fridge. The food drawings belong to a fixed list of 8 catalogue products.
- **Start screen character chosen by the user on 2027-01-02: number 36**, the cook from the logo in 3D: a berry body with the fork sign, a cook’s hat, a fork in one hand and a wooden tray in the other. The user made the cook with an image generator; number 36 joins two of those pictures (31 with the tray of 32). Tapped food lands on the tray in the order of tapping, up to all 8, and goes away with a second tap. The golden bell on the counter glows and rings after 3 foods and opens the recipes. Pictures in `assets/app-start/`: `cook-fork-tray-full.webp` (1328 px, for the app), `cook-fork-tray.webp` (920 px, in the mockups), `bell-gold.webp`, `food-*.webp`. The characters that were not chosen are only on the canvas page "Pick a character"; do not build from them.
- On the start screen the cook gets smaller first on a small phone, so that the products and the button stay visible. With "Remove animations" on, nothing moves. The language follows the phone; the button at the top changes it.
- The cut-out avocado and tomato are in `docs/design/kitchen/screens/assets/app-start/`, made from `web/public/images/landing/fridge-hero.png`.
- Prices on the plan boards are examples. The app shows the store’s own price.
- The QR codes are placeholders. The store badges in the mockups are the official English ones (downloaded 2027-01-02, kept on the canvas and not in this repository): Apple’s from `developer.apple.com`, Google’s from `play.google.com`. They are 52 px high, and 40 px in the side menu.
- **Before the build, download both badges again in en, bg and fi.** Google asks for the newest file from its Partner Marketing Hub, and the user must accept an agreement there first. Google’s file has an empty edge (41 px around a badge of 564 × 168), so scale it until both badges look equally high. One QR code opens the right store for the phone. **Badge rules, read on both official pages on 2027-01-02:**
  - Only the official badge, never the store’s icon or the Apple logo alone. Nothing in it is changed, turned or moved, and "App Store" is never translated.
  - App Store first. At least 40 px high (Apple); the Google badge is the same size or larger. Free space around each: a quarter of its height.
  - **One App Store badge per page view** (Apple). So a page with the banner (T5.8) gets a text link in its footer, not a second badge.
  - Apple asks for a trademark line where the legal texts are; Google asks for approval of some uses of its name. Check both when the badges are downloaded.
- **Texts that name a store** (`AppUpdate`, `AppPlans`, `AppPlanPlay`, `AppDeleteAccount`) exist twice: "Google Play" on Android, "App Store" on the iPhone. The boards show Android.
- The report reasons and the "Hidden people" list are new. The server part (T6.6) must match them.

**Approval, group by group** (the user chose this way on 2027-01-02; 103 screens, the icon and the start screens are approved already). Build only from a group marked "Approved".

| Group | Screens | State |
|---|---|---|
| 1 Main tabs | HomeGuest, Home, HomeConfirm, Fridge, Suggestions, Search | **Approved 2027-01-02** |
| 2 Fridge, menus and filters | FridgeEmpty, FridgeItem, FridgeSwitch, SuggestMenus, SearchFilter | **Approved 2027-01-02** |
| 3 Recipe, diets and comments | Recipe, RecipeFull, PlanMeal, AddCookbook, Diets, CommentMenu, Report, Reported, HiddenPeople | **Approved 2027-01-02** |
| 4 SnapMyFridge | SnapLocked, SnapPrivacy, CameraOff, SnapCamera, SnapPreview, Snap, SnapReview, SnapSearch, SnapDone, SnapEmpty, ScanHistory | **Approved 2027-01-02** |
| 5 My Kitchen and the planner | Saved, RecipeActions, Menus, MenuEditor, Cookbooks, Cookbook, MyRecipes, Editor, EditorIngredient, Planner, PlannerWeek, PlannerMonth, PlannerQuarter | **Approved 2027-01-02** |
| 6 Shopping list and Shop the Fork | Shopping, ListActions, ListEmpty, ShopChoose, ShopReview, ShopGo | **Approved 2027-01-02** |
| 7 Log in and sign up | NeedAccount, Login, Login (fi), LoginError, Signup, SignupProfile, SignupPlan, SignupAgreements | **Approved 2027-01-02** |
| 8 Codes, passwords and sign-in methods | Code, CodeRecovery, Forgot, ForgotSent, NewPassword, LinkInvalid, EmailConfirmed, Legal, Methods, MethodsOnly, Disconnect, TwoStepPassword, TwoStep, RecoveryCodes | **Approved 2027-01-02** |
| 9 More, account and plans | More, MoreGuest, Help, Account, Profile, Avatar, Security, TwoStepOff, NewCodes, Privacy, DeleteAccount, Language, Plans, PlansPremium, Plans (bg), PlanPlay, PlanWeb, PlanPending | **Approved 2027-01-02** |
| 10 Splash, update, offline and the website | Splash, Update, OfflineList, OfflineFridge, OfflineRecipes, Offline, OfflineFree, Logout, Page (mobile and desktop), InstallBar, WebLanding (mobile and desktop), WebSnap (desktop), WebSideMenu (desktop); again with one new row: Help, Plans, PlansPremium, Plans (bg) | **Approved 2027-01-02** (after the changes of the same day) |

### 5.3 A screen is done when
- texts exist in bg, en and fi, and nothing is cut off in Finnish or Bulgarian or with large system text;
- it works with TalkBack, and touch targets are at least 48 dp;
- loading, empty, error and offline states exist;
- motion stops when "Remove animations" is on;
- every control has a `testID` with the same name as `data-cy` on the web;
- the Android back button does what a user expects;
- it was seen on the emulator **and** on the phone.

## 6. This PC

### 6.1 Set-up (M0)

| Item | State | Action |
|---|---|---|
| Android Studio, SDK 37, emulator | Ready | – |
| JDK 17 | Installed 2026-12-30 (Microsoft OpenJDK 17.0.21) | – |
| `ANDROID_HOME`, `JAVA_HOME`, `GRADLE_USER_HOME`, `adb` on the path | Set for the user account 2026-12-30 | – |
| NDK 27.1, CMake 3.22.1, build-tools 37 | Installed by the first Gradle build | – |
| Long Windows paths | Off, and may stay off | Solved without administrator rights, see "Build settings" below |
| Disk space | C: 26 GB free, D: 50 GB free after the first builds | The Gradle cache is in `D:\AndroidCache\gradle` |
| The Android phone | Works: Sony XQ-BE52, Android 13, USB debugging on | It reaches the local API with `adb reverse`. It locks after 30 seconds, which stops a test |
| Expo account | Missing | Free plan; the user creates it |
| Maestro | Missing | Runs on Windows directly, without WSL |

**Build settings (found in M0).** They live in `D:\AndroidCache\gradle`, so they apply to this PC only and never reach the repository or CI:
- **Long paths, part 1:** `init.d/this-pc.gradle` moves the C++ work folder to `D:\AndroidCache\cxx`. In the default place, inside `node_modules`, one folder of `react-native-reanimated` is 262 characters long in the trial and 250–253 in `D:\AppsMy\FridgeFork\mobile`; Windows allows 248.
- **Long paths, part 2:** `expo.android.cmakeObjectPathMax=0` in `gradle.properties`. Expo raises CMake's limit to 1,024 characters, which the ninja version in the Android SDK cannot handle. With `0`, CMake keeps every object path within 250 characters by itself.
- **Load:** 4 Gradle workers, 4 C++ compilers (ninja ignores the Gradle limit), low priority. Build one processor type at a time with `-PreactNativeArchitectures`.
- **Two builds for two devices:** the phone needs `arm64-v8a`, the emulator `x86_64`. An arm64-only build installs on the emulator but crashes at start.
- **Builds started from the Claude desktop app** need `TEMP` and `TMP` on a normal folder (`D:\AndroidCache\tmp`). Java cannot open its local connection in the app's redirected temp folder and stops with "Unable to establish loopback connection".

**Load on this PC.** The laptop has a history of crashes under heavy load. Keep the CPU boost off, limit Gradle to 4 workers, and never run a Docker or Cypress suite at the same time as an Android build. If local builds still crash it, use the cloud builds.

### 6.2 What cannot be tested here
- **iPhone:** there is no iPhone simulator on Windows. Until M11, one cloud build for the iPhone simulator at the end of each milestone proves that the code still compiles. It needs no Apple membership, but nobody sees the app run.
- Play Integrity and real purchases need a build installed from Google Play's internal test track.

## 7. Milestones

Each one ends with its gate, a commit on its own branch (`feature/mobile-<name>`) and a pull request. Sizes: S about a day or less, M a few days, L a week or more.

| # | Milestone | Tasks | Agents | Size |
|---|---|---|---|---|
| M0 | Tools and trial | new | orchestrator + user | S |
| M1 | Foundation | T6.0, T5.1, T7.0, T7.1 | orchestrator, frontend, mobile | M |
| M2 | Look | T5.2, T5.3, T5.4, T5.5, ASO-1, ASO-2 | design, mobile | L |
| M3 | Guest app | T7.2 | mobile | M |
| M4 | Sign-in | T6.1, T4.6, T6.3, T6.4, T7.3, language, ASO-3 | domain-data → application-api → mobile | L |
| M5 | My Kitchen | T6.8, T7.4 | application-api → mobile | L |
| M6 | SnapMyFridge | T7.5 | mobile | M |
| M7 | Account, store rules, My recipes | T6.6, T6.7, T7.7 | domain-data → application-api → frontend, mobile | L |
| M8 | Purchases on Google Play | T8.1, T6.2, T7.6 | user, domain-data → application-api → mobile | L |
| M9 | **Store presence (ASO)** | T5.6, ASO-4 to ASO-7 | mobile, design, frontend, user | M |
| M10 | Quality and the Google Play test | T7.9, T8.3 | qa-test, design, user | M + waiting |
| M11 | iPhone | T4.1, T6.3 and T6.4 for iOS, T7.6 for iOS, T8.2, T8.3, ASO-8 | user, application-api, mobile, qa-test | L |
| M12 | **Release in both stores on the same day** | T8.4, ASO-7 | user, orchestrator | S + waiting |
| – | *Push reminders: separate project, after M12 (D5)* | T6.5, T7.8 | – | M |

### M0 — Tools and trial
A throw-away app in the scratch folder, not in the repo, that answers the risky questions before anything is decided for good:
- it builds on this PC and runs on the emulator and on the phone;
- it calls the local API through a generated Orval hook;
- it uses one text and one helper from a linked shared package, and the web build can use the same link;
- plurals are right in Bulgarian and Finnish; the four fonts show Cyrillic;
- a recipe ticket has its zigzag edge, tilt and berry shadow, and scrolls smoothly on the phone.

**Gate:** every point is answered with yes, or this plan is changed.

**Results (2026-12-30).** Phone: Sony XQ-BE52, Android 13, screen at 60 Hz, release build. The trial is in `D:\AppsMy\FridgeFork-trial`.

| Question | Answer |
|---|---|
| Builds on this PC | Yes, about 13 minutes for one processor type. The settings are in §6.1 |
| Runs on the phone | Yes, no crash |
| Runs on the emulator | Yes (Android 17, its own `x86_64` build), with the same results as the phone. Scrolling there is jerky (two of three frames late), so smoothness is measured only on a real phone |
| Local API through a generated Orval hook | Yes. The generated client needs only our own request function. Recipe suggestions for six Bulgarian products came back in 1.0 s |
| One shared folder for web and app | Yes, texts and a helper, with React 19.3.1 in the web build and 19.3.0 in the app |
| Plurals, dates and numbers in three languages | Yes; missing language functions: §3.2 |
| Four fonts with Cyrillic and Finnish letters | Yes, in the font files and on the screen |
| Recipe ticket: zigzag, tilt, berry shadow | Yes, with an SVG path |
| Smooth scrolling, 200 tickets with photos | Yes. SVG shadow: 0.3–1.2 % late frames in four runs. Android's own shadow filter: 0.5–1.1 % in three runs and 25 % in one |
| Secure storage, SQLite, vibration, review prompt | They answer without errors |

What the results change:
- **Shadow:** use the SVG shadow. Android's filter looks softer, but it exists only from Android 12, it cuts off the tape at the top of the ticket, and it had the one bad run. The SVG shadow still shows visible steps; M2 has to make it softer.
- **React version:** pin `react-dom` to the React version Expo fixes (19.3.0). Without the pin, `npm install` stops with a conflict.
- **Camera:** `expo-camera` brings a barcode reader of about 5 MB that we do not use. Switch it off with `barcodeScannerEnabled: false`.
- **Memory:** 514 MB after scrolling through the 200 tickets. Watch this in M3 with real lists and smaller pictures.
- **Not tested:** taking a photo, the SnapMyFridge upload, sign-in and working offline. They belong to later milestones.

### M1 — Foundation
- `AGENTS.md` and `.claude/agents/mobile.md`: the `mobile` agent owns `mobile/**`; `frontend` owns `packages/shared/**`; qa-test owns `mobile/.maestro/**`; Jest, React Native Testing Library and Maestro become the exception to "Cypress only", for `mobile/` only.
- One script turns `tokens.json` into the web CSS variables and the app theme. The web must look the same afterwards.
- `packages/shared`, the Expo app with its three variants, the tab bar, languages, the API client (§3.5) and the error handling, with the first tests of each layer (§3.7).
- CI: a `mobile` job (lint, types, texts, tests, client drift, bundle builds) that runs only for `mobile/**`, `packages/**` and `openapi/**`. Add `mobile/**` to the ignored paths of `deploy.yml`, but **not** `packages/**`, which changes the web. Dependabot leaves the packages that Expo manages alone.

**Gate:** the empty app shows five tabs in three languages on the phone against stage; the web is unchanged; CI is green.

### M2 — Look
Mockups (§5.2) and the native guide first, approved by the user. At the same time the search words are chosen and the name is checked (ASO-1), because they decide the store name and the icon. Then the component kit and a gallery screen, only in development builds, with every component in every state.

**Gate:** the user has compared the gallery with `preview.html` on the phone and signed it off.

### M3 — Guest app
The guest fridge on the phone, suggestions, menus, recipe, search, diets. No backend work.

**Gate:** the same fridge gives the same recipes as the web.

### M4 — Sign-in
Backend first (§4.1, §4.2, §4.4), then the screens. The guest fridge moves to the account on the first sign-in, as on the web. On the first start after an installation, old secrets are cleared.

**Gate:** e-mail, two-step code, sign-up and all switched-on providers work on stage. The app stays signed in after a restart, and after being killed during a refresh.

### M5, M6, M7
Same rules and limits as the web, always read from `GET /me` and `GET /plans`. The feature matrix is the checklist. M5 brings the offline part (§3.6) for Pro and Premium, with T6.8 first. If M7 gets too large, My recipes moves to version 1.1.

**Gate M5:** a menu planned on the web appears in the app, and the reverse; with a Pro account, products ticked off in flight mode arrive later; a Free account sees the message. **Gate M6:** a real fridge photo becomes confirmed products, also with camera permission refused; a cut upload can be repeated without a second scan. **Gate M7:** an account can be exported and deleted inside the app; a reported comment reaches an admin; an outdated app shows "Update required".

### M8 — Purchases
Needs the Play Console account (T0.9), the app record with the four subscriptions (T8.1) and the RevenueCat account with its data agreement.

**Gate:** a test purchase unlocks the plan on the phone and on the web; renewal, cancellation, payment failure and refund reach the server; Restore purchases works.

### M9 — Store presence (ASO)
Everything that helps people find and install the app: store texts in three languages, screenshots from the real app, the rating window, and the way from the website to the app. Details and tasks: `docs/mobile-aso-plan.md`.

**Gate:** texts and pictures are approved by the user and follow the store rules; a recipe link opens the app; the website parts are built and still switched off.

### M10 — Quality and the Google Play test
1. Maestro flows for the main paths on the emulator; TalkBack, large text and slow-network checks; a run on the phone.
2. Internal test track: purchases and Play Integrity with the real signing key.
3. **Closed test: at least 12 testers, 14 days in a row.** Invite 15 or more, because the count must not fall below 12.
4. Apply for production access. Google says the review usually takes 7 days or less.
5. Finish the documents for other developers: architecture, navigation, API, build and release, tests. Each is written together with its part and completed here.

The Google Play version is then ready and waits for the iPhone version (M12).

**The closed test needs the public web launch (T3.5) first.** Until `Launch:Public` is on, production refuses guests and sign-ups, and testers cannot use stage. This dependency was missing in the deployment plan.

### M11 — iPhone
- **Get an iPhone before this milestone starts, better by M8** (borrowed or second-hand is enough; check that it runs an iOS version the app supports). The whole release now waits for it. The camera, purchases, push, Apple sign-in and TestFlight cannot be checked without one.
- Join the Apple Developer Program now, not earlier: the yearly fee starts then. Exception: Apple sign-in on the web and on Android needs the membership too.
- Apple sometimes refuses apps that are "just a website". The camera, working without a connection and purchases speak against that; say so in the review notes. Push would help too (D5).
- Maestro flows on an iPhone simulator need Expo's Starter plan ($19 a month) for this time.
- **The App Store has no Bulgarian product page.** Bulgarian users see the English one; a custom page with Bulgarian pictures helps (ASO-8).
- Apple's own sign-in button, App Attest, App Store subscriptions, link file, privacy labels, TestFlight, review.
- From April 2027 Apple accepts only apps built with the iOS 27 SDK. Expo SDK 58 and later are made for it.

**Gate:** all §5.3 checks again on the iPhone; Apple has approved the version, and it is held back for M12.

### M12 — Release in both stores
1. Both versions are approved and held back: "managed publishing" in Play Console, "release manually" in App Store Connect.
2. Release both on the same day. Later updates go to 10 %, then 50 %, then everyone.
3. When both store pages can be opened: switch on the install banners, the desktop banner (T5.8), the app page and the store buttons on the website, for both stores together.
4. Four weeks later: the first look at search words, installs and ratings (ASO-9).

**Gate:** the app installs from both stores, and both links on the website work.

### Order and what can run side by side

```
now ──► M0 ──► M1 ──► M2 ──► M3 ──► M4 ──► M5 ──► M6 ──► M7 ──► M8 ──► M9 ──► M10 ──► M11 ──► M12 ──► push
         │                                                       ▲              ▲       ▲
         ├─ mockups (T5.2, T5.3), search words can start now     │              │       │
         ├─ T6.1, T6.7 can run during M2 (backend only)          │              │       │
user ────┴─ Google's answer (T0.10) → Play account (T0.9) ───────┘              │       │
            public web launch (T3.5), 15 testers ───────────────────────────────┘       │
            iPhone, Apple membership (T0.8) ────────────────────────────────────────────┘
```

M1 waited for the sign-in providers (PR #47) and PR #46. Both are merged since 2027-01-02, so M1 can start.

## 8. Open decisions

| # | Question | Recommendation | Needed by |
|---|---|---|---|
| D1 | Social sign-in in the system browser, or with each provider's own SDK (the current text of deployment plan §6.3 and §6.4)? | **System browser** on Android for all three (§4.2). Less code, no Facebook SDK in the privacy forms. Cost: one extra browser window. Google's own one-tap sheet can follow later | M4 |
| D2 | May someone who had a free trial on the web get another one from the store? | **Yes.** The store decides by its own account; blocking it is not reliable | M8 |
| D3 | Crash reports | **Start with those in Play Console**: no new SDK and no new processor. Add a service only if they are not enough | M10 |
| D4 | Statistics in the app | **None in v1.** The web's Google Analytics stays on the web | M10 |
| D5 | Push reminders before or after the joint release? They were planned between Google Play and the iPhone | **After.** Before it would delay both stores. If Apple refuses the app as "just a website", do push first | M10 |

## 9. Changes to the deployment plan

To be written into `docs/deployment-plan.md` once the sign-in round, which is editing that file, is merged:
- §11 and Track 8: Android is built first; one release in both stores on the same day.
- §8 R0: a linked `packages/shared` without an npm workspace.
- §6.3 item 4 and §6.4: the system browser, if D1 is accepted.
- T8.3 depends on T3.5 (public launch).
- T0.8 (Apple membership) moves to M11, unless Apple sign-in on the web is wanted earlier.
- T0.9: Google checks that a new personal account has access to a real Android phone (Android 10 or newer, not rooted). The user's phone is enough.
- T5.4: compare the kit on Android; the iPhone check moves to M11.
- T6.5 and T7.8 (push) become a separate project after the joint release (D5).
- §8 R2: My recipes moves from "web only" into the app.
- §7.3 #10, T5.6, T8.1, T8.2: the listing follows `docs/mobile-aso-plan.md`. The App Store gets en and fi only, because it has no Bulgarian.
- §12 #7: Jest and React Native Testing Library in `mobile/`, next to Maestro.

## 10. What the user has to do

| When | What |
|---|---|
| Now | Ask Google Play support whether a personal account fits an app with calories and meal planning (T0.10, text in deployment plan §9.1). The answer may take time, and a "no" means an organization account |
| M0 | Create the free Expo account; allow the installs in §6.1; turn on USB debugging on the phone |
| M2 | Approve the mockups, the gallery and the search words; check the name "FridgeFork" in both stores and as a trademark; a free Google Ads account for Keyword Planner |
| Before M8 | Play Console account ($25 once) with identity and phone check, payments profile, EU trader details; RevenueCat account and data agreement |
| M9 | Approve the store texts and pictures in three languages |
| Before M10 | Public web launch; 15 or more testers with Android phones |
| By M8, at the latest before M11 | An iPhone; Apple Developer Program (€99 a year). **The release in both stores waits for them** |

**New processors for the Privacy text:** Expo (updates), RevenueCat, Google (Play Integrity) and later Apple. Push adds its own later. Put them in **one** legal update together with the sign-in providers (T4.7), so users accept only once.

**Running costs:** Expo is free up to 15 Android and 15 iOS cloud builds a month, then $19 a month. RevenueCat is free up to $2,500 of tracked revenue a month, then 1 %.

## 11. Risks

| Risk | Answer |
|---|---|
| Google wants an organization account for a food app with calories | Ask now (T0.10); a D-U-N-S number is the fallback |
| Fewer than 12 testers on any of the 14 days restarts the wait | Invite 15 or more; keep a reserve list |
| The laptop crashes during native builds | §6.1; cloud builds as the fallback |
| Very long Windows paths break native builds | Happened in M0 and is solved (§6.1). A new native library can bring it back; the same settings should cover it |
| Moving texts and helpers collides with open web branches | One pull request in a quiet moment (M1) |
| iPhone problems are found late and now delay Google Play too | An iPhone by M8; a cloud build after every milestone; no Android-only library without an iPhone counterpart |
| Nobody finds the app among many similar ones | Start with Bulgarian, where few apps compete; bring people from the website's recipe pages (ASO plan §3, §6) |
| An app version stays in use for years | No breaking API changes (T6.7), `minAppVersion` |
| Expo releases three SDKs a year | One planned upgrade between milestones, never inside one |

## 12. Sources

Read on 2026-12-30:
- Expo: [SDK 58](https://expo.dev/changelog/sdk-58), [SDK 59 beta](https://expo.dev/changelog/sdk-59-beta), [versions table](https://docs.expo.dev/versions/latest/), [environment set-up](https://docs.expo.dev/get-started/set-up-your-environment/), [monorepos](https://docs.expo.dev/guides/monorepos/), [pricing](https://expo.dev/pricing), [app integrity](https://docs.expo.dev/versions/latest/sdk/app-integrity/)
- Google: [device check for new accounts](https://support.google.com/googleplay/android-developer/answer/14316361), [12 testers for 14 days](https://support.google.com/googleplay/android-developer/answer/14151465), [target API level](https://support.google.com/googleplay/android-developer/answer/11926878) (new apps: API 36; SDK 58 targets 36)
- Apple: [upcoming requirements](https://developer.apple.com/news/upcoming-requirements/), [review guidelines](https://developer.apple.com/app-store/review/guidelines/)
- [Maestro installation](https://docs.maestro.dev/maestro-cli/how-to-install-maestro-cli), [RevenueCat with Expo](https://www.revenuecat.com/docs/getting-started/installation/expo), [RevenueCat pricing](https://www.revenuecat.com/pricing), [FormatJS on Hermes](https://formatjs.github.io/docs/guides/react-native-hermes)
