# FridgeFork — Mobile feature parity matrix

Audited 2026-12-30 from the code (working tree of `feature/sign-in-providers`): `web/src/app/routes.ts`, `web/src/features/**`, `openapi/v1.json` and the endpoint files in `src/FridgeFork.Api/Endpoints`. The checklist for "same as the web" in `docs/mobile-app-plan.md`.

How to read it:
- **Web**: folder in `web/src/features`. **API**: paths under `/api/v1`. **Backend**: the handlers in `src/FridgeFork.Application`.
- **State** — ✅ the API is enough · ➕ a small backend extension is needed (number = gap in §4) · ⛔ not in the app.

## 1. Features the app gets

### Start, account and rights

| # | Feature | Web | What it does | API | Backend | App screens | Native part | State |
|---|---|---|---|---|---|---|---|---|
| F1 | Sign-up | `auth/signup` | Four steps: account, profile (address, avatar), plan, agreements. Password rules, countries | `POST /auth/register`, `/auth/register/external`, `/auth/external/ticket`, `/me/avatar` | `RegisterHandler`, `RegisterExternalHandler`, `ReadExternalTicketHandler` | Sign-up, 4 steps | Password autofill, photo picker | ➕ G1, G3 |
| F2 | Log in, log out | `auth` | E-mail and password; growing lock-out after wrong attempts | `POST /auth/login`, `/logout`, `/refresh` | `LoginHandler`, `RefreshSessionHandler`, `LogoutHandler` | Log in | Secure token storage | ➕ G1, G3 |
| F3 | Two-step login | `auth`, `account` | Authenticator code or recovery code; set up and switch off. SMS exists but is off | `POST /auth/login/2fa`, `/me/2fa/*` | `LoginTwoFactorHandler`, `StartTwoFactorHandler`, `ConfirmTwoFactorHandler`, `DisableTwoFactorHandler` | Code entry, set-up | Open the authenticator app instead of showing a QR code | ➕ G1 |
| F4 | Google, Facebook, Apple | `auth` | Redirect flow; never links by e-mail. Apple and connected methods are being built | `GET /auth/providers`, `/auth/external/*`, `/me/logins` | `ExternalSignIn`, `Users/Logins/*` | Log in, sign-up, connected methods | System browser and app link | ➕ G2 |
| F5 | Password recovery | `auth` | Link by e-mail, 1 hour, once | `POST /auth/password/forgot`, `/reset` | `ForgotPasswordHandler`, `ResetPasswordHandler` | Forgot, new password | Link opens the app | ✅ |
| F6 | E-mail confirmation | `auth` | Needed for writing recipes and comments | `POST /auth/email/confirm`, `/me/email/confirm/resend` | `ConfirmEmailHandler`, `ResendEmailConfirmationHandler` | Banner, confirmation | Link opens the app | ✅ |
| F7 | Legal re-acceptance | `legal` | All writes are blocked until new terms are accepted | `POST /me/legal-acceptance` | `AcceptLegalDocumentsHandler` | Full-screen gate | – | ✅ |
| F8 | Plan rights | `auth/session.ts`, `ui/LockedFeature` | Free, Pro, Premium, Business; limits only from the server | `GET /me`, `/plans` | `Capabilities.cs`, `PlanLimitsOptions.cs` | Locked state on every gated screen | – | ✅ |

### Home, fridge, SnapMyFridge

| # | Feature | Web | What it does | API | Backend | App screens | Native part | State |
|---|---|---|---|---|---|---|---|---|
| F9 | Home | `home` | Guest: landing. Signed in: bell card, fridge and list counts, tonight's dinner, kitchen links | `GET /me/dashboard`, `/me/fridge`, `/me/shopping-list`, `/me/meal-plan`, `/me/spins/quota` | `GetDashboardHandler` and others | Home | Pull to refresh | ✅ |
| F10 | My Fridge | `fridge` | Products by category, amount and unit, best-before date, "use these first", quick add, clear | `/me/fridge`, `/me/fridge/items`, `GET /products` | `GetFridgeHandler`, `AddFridgeItemsHandler`, `UpdateFridgeItemHandler`, `RemoveFridgeItemHandler`, `ClearFridgeHandler`, `SearchProductsHandler` | Fridge, add sheet, edit sheet | Swipe to remove, date picker | ✅ |
| F11 | Guest fridge and merge | `fridge` | The fridge lives on the device; moves to the account at sign-in | `POST /me/fridge/items` | `AddFridgeItemsHandler` | Fridge | Local storage | ✅ |
| F12 | Extra fridges | `fridge` | Create, rename, delete, switch the active one; number per plan | `/me/fridges`, `/me/fridges/active` | `CreateFridgeHandler`, `RenameFridgeHandler`, `DeleteFridgeHandler`, `SetActiveFridgeHandler` | Fridge switcher sheet | – | ✅ |
| F13 | SnapMyFridge | `snapFridge` | Photo → proposals in three groups → user review → confirm. Pro and above; daily quota | `/me/fridge/scans`, `/{id}`, `/{id}/confirm`, `/quota` | `ScanFridgePhotoHandler`, `ConfirmScanHandler`, `GetScanQuotaHandler` | Tips, camera, preview, progress, review | Camera, photo picker, resize, upload progress | ✅ |
| F14 | Scan history | `snapFridge` | Paged list, delete | `GET /me/fridge/scans`, `DELETE /{id}` | `ListScansHandler`, `DeleteScanHandler` | Scan history | – | ✅ |

### Recipes

| # | Feature | Web | What it does | API | Backend | App screens | Native part | State |
|---|---|---|---|---|---|---|---|---|
| F15 | Suggestions and spin | `results`, `spin` | 3 recipes and 3 menus for the fridge, new rounds, time and diet filters, daily spins | `POST /suggestions`, `GET /me/spins/quota` | `GetSuggestionsHandler`, `MatchingEngine`, `MenuBuilder` | Suggestions | Bell and printer animation, haptics | ✅ |
| F16 | Search | `search` | Name or ingredient, time, diets; paged | `GET /recipes/search` | `SearchCatalogueHandler` | Search, filter sheet | Endless list | ✅ |
| F17 | Recipe | `recipe` | Ingredients per servings, in fridge or missing, steps, diets, allergy note, credits | `GET /recipes/{slug}` | `GetRecipeHandler` | Recipe | Screen stays on while cooking, share | ✅ |
| F18 | Nutrition | `ui/NutritionPanel` | kcal and macros per serving, behind a switch | in `GET /recipes/{slug}` | `Nutrition/*` | Panel on the recipe | – | ✅ |
| F19 | Diets | `diets` | 7 diets; choice kept on the device | – | – | Filter sheet, diets page | – | ✅ |
| F20 | Rating | `recipe` | Fork-o-meter, change, remove | `/me/recipe-ratings/{id}` | `RateRecipeHandler`, `RemoveRecipeRatingHandler` | Recipe | – | ✅ |
| F21 | Comments | `comments` | Read, write, reply, edit, delete; e-mail on replies | `/recipes/{id}/comments`, `/me/comments/{id}`, `/me/preferences` | `ListCommentsHandler`, `PostCommentHandler`, `EditMyCommentHandler`, `DeleteMyCommentHandler` | Comments | – | ➕ G7 |
| F22 | Saved recipes | `dashboard` | Save and unsave, limit per plan, hidden ones after a downgrade | `/me/saved-recipes/{id}`, `/me/dashboard` | `SaveRecipeHandler`, `RemoveSavedRecipeHandler` | Kitchen → Recipes | – | ✅ |
| F23 | My recipes | `userRecipes` | Write a recipe, automatic translation, ask to publish, status | `/me/recipes`, `/{id}/visibility-request`, `/{id}/retry-translation` | `SubmitUserRecipeHandler`, `UpdateUserRecipeHandler`, `RequestMyRecipeVisibilityHandler` | My recipes, editor | Long form with the keyboard | ✅ |
| F24 | Company recipes | `dashboard` | Recipes shared inside a company, for its members | `GET /me/company-recipes` | in `CompanyEndpoints.cs` | Kitchen → Recipes | – | ✅ |

### Menus, planner, shopping

| # | Feature | Web | What it does | API | Backend | App screens | Native part | State |
|---|---|---|---|---|---|---|---|---|
| F25 | Saved menus | `kitchen/menus` | Save a suggested menu, rename, remove | `/me/saved-menus/{id}` | `SaveMenuHandler`, `RenameSavedMenuHandler`, `RemoveSavedMenuHandler` | Kitchen → Menus | – | ✅ |
| F26 | Menus you build | `kitchen/menus` | Name and courses from saved recipes | `/me/menus` | `CreateKitchenMenuHandler`, `UpdateKitchenMenuHandler`, `DeleteKitchenMenuHandler` | Menu editor | – | ✅ |
| F27 | Cookbooks | `kitchen/cookbooks` | Recipes and menus in books, order, notes | `/me/cookbooks`, `/recipe-entries` | `CreateCookbookHandler`, `UpdateCookbookHandler`, `AddRecipeToCookbookHandler` | Kitchen → Cookbooks | Drag to reorder | ✅ |
| F28 | Meal planner | `kitchen/planner` | **Day, week, month and quarter** views; four meals; servings and time; move and delete; days ahead per plan | `/me/meal-plan`, `/entries` | `GetMealPlanHandler`, `AddMealPlanEntryHandler`, `UpdateMealPlanEntryHandler`, `DeleteMealPlanEntryHandler` | Kitchen → Planner | Swipe between days; month and quarter as an overview | ✅ |
| F29 | Planner → shopping list | `kitchen/planner` | Adds what is missing for a date range | `POST /me/meal-plan/shopping-list` | `AddMealPlanToShoppingListHandler` | Planner, Home | – | ✅ |
| F30 | Kitchen search | `kitchen` | Search in saved recipes, menus and cookbooks | `GET /me/kitchen/search` | `SearchKitchenHandler` | Kitchen | – | ✅ |
| F31 | Shopping list | `shoppingList` | **One** list per account, at most 200 products, by category, amounts added up by the server, tick off, servings per recipe, move bought products to the fridge | `/me/shopping-list` and below | `GetShoppingListHandler`, `AddShoppingListItemsHandler`, `SetShoppingListItemCheckedHandler`, `RemoveShoppingListItemsHandler` | Shopping list | Works without a connection (Pro and Premium), screen stays on, share | ✅ |
| F32 | Shop the Fork | `shoppingBasket` | Pick a shop, review, hand over. Off by default | `/me/shopping-basket`, `/retailers`, `/preference` | `GetShoppingBasketHandler`, `ListShopRetailersHandler` | Shop | Opens the shop's app or website | ✅ |

### Profile, plan, information

| # | Feature | Web | What it does | API | Backend | App screens | Native part | State |
|---|---|---|---|---|---|---|---|---|
| F33 | Profile and avatar | `account` | Name, phone, address, preset or own picture | `/me/profile`, `/me/avatar` | `UpdateProfileHandler`, `UploadAvatarHandler`, `SetAvatarPresetHandler` | Profile | Photo picker | ✅ |
| F34 | Language | `ui/LanguageSwitcher` | bg, en, fi in the web address. The server stores a language **only at sign-up** | – | `IdentityUserRegistrations.cs` | Settings | Phone language on first start | ➕ G4 |
| F35 | Data copy, delete account | `account` | Download as a file; delete with password | `GET /me/export`, `DELETE /me` | `ExportMyDataHandler`, `DeleteMyAccountHandler` | Privacy | Share sheet for the file | ✅ |
| F36 | Plans | `pro` | Comparison and prices per region | `GET /plans` | plan options | Plans | – | ✅ |
| F37 | Subscription | `billing`, `account` | Status, cancel, resume, withdraw, failed payment | `/me/subscription` and below | `GetMySubscriptionHandler`, `CancelMySubscriptionHandler` | Plan | Store purchase | ➕ G8 |
| F38 | About, contact, legal | `about`, `contact`, `legal` | Texts and a contact form with a bot check | `POST /contact` | `SendContactMessageHandler` | Links | In-app browser for these text pages | ✅ |

## 2. Web features that stay out of the app

| Feature | Web | Why |
|---|---|---|
| Admin and SuperAdmin area | `admin` | Desktop work with large tables; accounts with these roles do not sign in on the app |
| Company administration | `company` | Desktop work; company members use the normal app |
| Business purchase, Stripe checkout | `billing` | Sold to companies on the web |
| Blog, landing pages, recipe hubs, sitemaps | `blog`, `landing`, `hubs` | Made for search engines |
| Printing | `shoppingList`, `recipe` | The app shares instead |
| Cookie banner, Google Analytics | `consent`, `analytics` | No cookies and no Analytics in the app |

## 3. In the prompt, but not in FridgeFork today

| The prompt mentions | What exists | Proposal |
|---|---|---|
| Menu history, archiving and restoring menus | Nothing on the web or in the API | Do not build. It would be a new product feature for web and app together |
| Plan and menu switching | Changing a planner entry; choosing the active **fridge** | Same as the web |
| Several shopping lists | One list per account | Same as the web |
| Editing amounts on the shopping list | Amounts come from recipes and servings; a product added by hand has none | Same as the web |
| Product images in My Fridge | `ProductDto` has no image; the web shows a category tile | Category tiles |
| Search and filter inside My Fridge | Only grouping by category and "use these first" | A small local filter in the app; no API needed |
| Editing the **name** of a detected product | The user picks another catalogue product; free names are not possible | Same as the web; the server accepts catalogue products only |
| Dark theme | The web has none | Light only |
| Web app without installation | A `manifest.webmanifest` with `display: standalone` exists; there is no service worker | Leave it. Nothing is added |

## 4. Backend gaps

| # | Gap | Smallest extension | Database |
|---|---|---|---|
| G1 | The refresh token exists only as an HttpOnly cookie with an `Origin` check | `/auth/native/*` with the token in the body, refused when an `Origin` header is present | One column on `RefreshTokens` (web or native) |
| G2 | Provider sign-in ends on the website | One-time code to the app link, exchanged for a session | – |
| G3 | Login and sign-up need a Turnstile token, which only a web page can make | Play Integrity and App Attest as a second kind of proof | – |
| G4 | A changed language never reaches the server, so e-mails keep the sign-up language | `language` in `PUT /me/preferences`. Useful for the web too | – (`PreferredLanguage` exists) |
| G5 | Old app versions cannot be stopped | `minAppVersion` in `GET /site-status` | – |
| G6 | No push | Not in this project: a separate one after the release in both stores | later |
| G7 | Comments cannot be reported. An unused `Reports` table exists, but only for recipes | Report a comment, hide a user | New or extended table |
| G8 | Billing knows Stripe only; `SubscriptionDto` does not say who runs the plan | `provider` in the DTO; store events → `Subscription` | – (`PaymentProvider` already has both stores) |
| G9 | No plan right for working without a connection | `canUseOffline` in `GET /me` and `GET /plans` (Pro, Premium, Business) | – |

G5, G7 and G8 are not in the prompt. The stores ask for G7 and G8; G5 protects the API from versions that are years old.

## 5. Mockups that differ from the code

- **Plans:** the phone mockup shows Pro with 5 spins, 3 saved recipes and 2 cookbooks. The code has 9, 49 and 19. The app takes every number from `GET /plans`.
- **Log in:** only the password form; no provider buttons.
- **Editor, Diets, Search:** match the current features.
