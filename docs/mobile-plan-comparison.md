# FridgeFork — The two mobile plans compared

> **Decided on 2026-12-30: the combined plan.** It is now written into `docs/mobile-app-plan.md`. Added at the user's request: store search (ASO), `docs/mobile-aso-plan.md`, which neither plan had.

Written 2026-12-30. Nothing is built yet.

- **Plan A**: `docs/mobile-app-plan.md`, made from the deployment plan and the earlier decisions.
- **Plan B**: `docs/mobile-native-plan.md`, made from the project prompt, with the feature matrix in `docs/mobile-feature-parity.md`.

## 1. Result

**Recommendation: keep Plan A as the base and add seven parts of Plan B (§4).**

- Plan A leads to a published app: store rules, purchases, testers, the set-up of this PC, and what the user has to do.
- Plan B is stricter about the app itself: every web feature checked, the API client, offline use and tests.
- Plan B alone ends before the stores. Plan A alone has gaps in testing and offline use.

## 2. The same in both

Expo with Expo Router and development builds · app ID `com.fridgefork.app` · one existing API and database, no second backend · a `mobile/` folder and `packages/shared`, without moving `web/` · the Kitchen design, light only · bg, en, fi from the same files · tokens in Keystore or Keychain · the five tabs of the mockups · nothing from a fridge photo is added before the user confirms · no web wrapper and no installable web app.

## 3. Differences

| Topic | Plan A | Plan B (the prompt) | Better |
|---|---|---|---|
| Goal | Released on Google Play, then the App Store | Finished and ready to publish; publishing is excluded | A |
| Steps | 12 milestones, each with a gate | 6 phases; phase 3 holds most of the app | A: smaller steps, problems show earlier |
| First step | A throw-away trial app that tests the risks | Foundation, with a trial app as its first task | A |
| Order | Guest app first, which needs no backend work; sign-in after it | Sign-in, home and account first | A: visible result while the sign-in backend is built |
| Feature check | Screen list | 38 features with API, handlers and gaps | **B** |
| My recipes (write, edit, publish) | Web only | In the app | **B**: the API is ready and the prompt asks for all features |
| API client | Generated client and errors | Also timeouts, cancelling, upload progress, safe repeat of a cut upload | **B** |
| Offline | Shopping list can be read | Also saved recipes and the fridge; products can be **ticked off** and are sent later | **B** |
| Language | From the shared files | Also sent to the server, so e-mails follow it | **B** |
| Tests | Gallery screen and Maestro | Also unit, component and API tests with Jest | **B**, but it changes a project rule (§5) |
| iPhone | Last milestone; until then only a build check | Every phase, with tests on a simulator | A: there is no iPhone yet, and the simulator tests need the $19 plan |
| Purchases | Google Play, then App Store | Not mentioned; the plan is only shown | A |
| Push | Milestone M9 | A separate project; only prepared here | **B** |
| Store rules (report comments, forms, testers) | Included | Not mentioned | A |
| Mockups approved before building | Yes | Design plan, no approval step | A |
| This PC (Java, long paths, crashes under load) | Included | Refers to A | A |
| Documents for other developers | One plan | Six documents and a final report | **B** |

## 4. The combined plan

Plan A's milestones stay, with these additions:

| # | From Plan B | Goes into |
|---|---|---|
| 1 | The feature matrix is the checklist for "same as the web" | Every milestone |
| 2 | Jest for logic, forms and the API client; Maestro for whole flows | M1, then every milestone |
| 3 | Timeouts, cancelling, upload progress, one key per photo | M1 and M6 |
| 4 | Language sent to the server (G4) | M4 |
| 5 | Offline reading, and ticking off products with later sending | M5 |
| 6 | My recipes in the app | M7. It can move to version 1.1 if time runs short |
| 7 | The six documents | Written as the parts are built, finished in M10 |

**And one part moves out:** push (M9) becomes its own project after the Google Play release, as the prompt asks. The app only keeps the place for it. It should be ready **before** the iPhone release, because it helps against Apple's "just a website" objection.

"Done" is then reached in two steps: Android at the end of M10, iPhone at the end of M11. This follows the decision "Android first"; the prompt's own definition needs both.

## 5. What the user decided

The user took the combined plan; C2 and C3 follow from it as recommended.

| # | Question | Recommendation |
|---|---|---|
| C1 | Which plan? | The combined one |
| C2 | May `mobile/` use Jest and React Native Testing Library? `AGENTS.md` allows only Cypress, which cannot test React Native | Yes, for `mobile/` only. The web stays with Cypress |
| C3 | Purchases in the first Google Play version? | Yes, as decided on 2026-12-17. If the release runs late, Google also accepts an app that only uses plans bought elsewhere. Apple does not, unless the plan is also sold in the app |

D1–D4 of Plan A stay open and are not needed before M4.

## 6. In the prompt, but not in FridgeFork

These would be new features for the web and the app, so neither plan builds them:
- menu history, and archiving or restoring menus;
- several shopping lists (there is one per account);
- product pictures in the fridge;
- a dark theme.

Day, week, month and quarter views of the planner **do** exist and are part of the app.
