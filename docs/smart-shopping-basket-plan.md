# Smart Shopping Basket — architecture analysis and implementation plan

<!-- Source of truth for the Smart Shopping Basket round. Branch: feature/smart-shopping-basket. -->

> **Status:** approved 4 Dec 2026 (revision 2), on `feature/smart-shopping-basket`.
> - **Phase 1 is what ships to production.** Phase 2 and later start at some point, only with a signed partner agreement. **They do not block a production deploy** (your decision, 9 Dec 2026). To deploy, follow §11.
> - **Phase 1a** done 4 Dec 2026.
> - **Phase 1b** done 5 Dec 2026 (dev database). The FI top 500 was drafted by AI. An Admin reviewed it on `/admin/shop-hints`, which since 5 Dec also edits product names and search terms in BG, EN and FI in one call (`PUT /admin/products/{id}/catalogue-hints`).
>   - Reviewed: FI terms 500/500, BG 499, EN 496, typical packs 412. 133 product names were corrected.
>   - Gate: reviewed FI terms cover 100 % of shopping-list items (≥ 90 % required).
>   - The reviewed hints and corrected names are carried to other databases through `db/catalogue/shop-hints.json` (`export-shop-hints` / `import-shop-hints`, see §11).
> - **Phase 1c** done 9 Dec 2026. **Phase 1 retailers are S-kaupat (FI) and eBag (BG) only**, by your decision of 9 Dec 2026.
>   - Both sample links were checked in a browser and recorded in §18. Both are entered as Public, enabled retailers in the dev database.
>   - `AllowedHostSuffixes` now holds `valioaimo.fi` (replacing `heinotukku.fi`) and `ebag.bg`.
>   - The Meira Nova and Valio Aimo (formerly Heinon Tukku) research is in §4.
>   - **Added later**, not part of Phase 1:
>     - **K-Ruoka:** its terms ban automated use, so a person checks its search link by hand.
>     - **Meira Nova and Valio Aimo:** both shops need a business login to check the search link.
>   - Setting up other environments: see §11.
> - **Phase 1 complete** 9 Dec 2026. The three deferred tests are in: the organization grant E2E, the 390 px mobile layout and the shipped `AllowedHostSuffixes`. Every claim in the blog article "From shopping list to local markets and suppliers" (G2) is covered by a test (`web/cypress/e2e/smart-basket-promises.cy.ts` and the existing specs). A search word the user edits in step 2 is now also the word the shop link searches for (the basket response carries `searchUrlTemplate`, see §9).
> **Retailer research:** done on 3 Dec 2026. Retailer claims are marked **[V]** (verified, with a source in §18) or **[U]** (unverified or assumed).
>
> **Revision 2 changes:**
> - Retailers are filtered by **country**. The pre-selected country is the user's own.
> - Retailers are an **Admin-managed list**, with Public or Restricted visibility.
> - Restricted retailers (e.g. Meira Nova, Heino Tukku) are granted by Admin **per user or per organization**.
> - The feature is **Pro and above**.
> - AI is used **only offline**, to draft search terms, pack sizes and (later) product mappings. An Admin reviews every draft before users see it.

---

## 1. Context

**What it is.**
- A Pro user picks a country and a shop. FridgeFork prepares the shopping list's missing products for that shop.
- The user then finishes shopping and pays on the retailer's own site or app.
- FridgeFork never orders, pays or checks out.

**Bottom line from the research.**
- No Finnish grocery retailer offers a public API that lets a third-party app write into a user's list or basket [V: none found for S Group, Kesko, Wolt or Lidl].
- So the proposed architecture is right about where it should end up, but wrong about where to start: it builds a connector, catalogue, token and transfer layer that today would have nothing to connect to.

**Recommendation: hand off first, add connectors when there is a contract.**
- **Phase 1** ships a useful feature with no partnership, no outbound HTTP and no credentials:
  - An Admin-managed retailer list per country.
  - A retailer-ready list, with one deep link per item into the retailer's own search.
  - Copy and share.
  - Pack estimates that an Admin has reviewed.
- Catalogue, store, token and transfer layers are designed now but built only once there is a signed agreement and API documentation.

**Decisions taken (4 Dec 2026):**

| # | Decision |
|---|---|
| T1 | **Pro and above** only (`Roles.AtLeast(Pro)`). Below Pro, users see a locked card with an upsell. |
| T2 | Retailers are filtered by country. The default is the user's `CountryCode`, and the user can switch to another country that has retailers. |
| T3 | Admin and above manage the retailer list. **Public** retailers are shown to every Pro user in that country. **Restricted** retailers (wholesale or B2B, e.g. Meira Nova, Heino Tukku) are shown only to users Admin has granted them to: directly, or through the user's organization. |
| T4 | AI runs **offline only**, in batch jobs. It drafts shop search terms, typical pack sizes and (Phase 2) retailer product mappings. **Only drafts an Admin has reviewed are shown to users.** AI is never called per request. |

**What the codebase has today (verified):**

| Area | Fact | Where |
|---|---|---|
| Shopping list | Kept on the server, one per signed-in user, one item per catalogue product (key `(UserId, ProductId)`). Each item has its source recipe lines, per-recipe servings and a fridge snapshot. | `Domain/Users/ShoppingListItem.cs`, `ShoppingListItemSource.cs`, `ShoppingListRecipe.cs` |
| Missing items, dedupe, quantities | Already solved. `FridgeShortfall` works out what is missing using quantities. `ShoppingQuantities` sums per unit and converts only g↔kg and ml↔l. `ShoppingListView.BuildAsync` gives each item's total to buy. | `Application/ShoppingList/ShoppingList.cs:520`, `FridgeShortfall.cs`, `ShoppingQuantities.cs` |
| Planner and cookbooks → list | Planner: `AddMealPlanToShoppingListHandler`. Cookbooks: the client sends recipe ids to `POST /me/shopping-list/items`. | `Application/Kitchen/MealPlanHandlers.cs:214` |
| User country | `ApplicationUser.CountryCode` (ISO 3166-1 alpha-2, upper case). Required at e-mail sign-up and editable in the profile. Accounts created before sign-up collected it may have none. `Organization` also has a country. | `Infrastructure/Persistence/ApplicationUser.cs:43`, `Application/Users/Registration/SignUpInput.cs:92`, `Domain/Organizations/Organization.cs` |
| Organizations | `ApplicationUser.OrganizationId`. `CompanyAccess` re-reads the organization and whether it is active on every request. | `Application/Companies/CompanyAccess.cs` |
| Product model | Category (5 groups), `IsPantryStaple`, `DietTraits`, names and synonyms per language. **No GTIN, brand, pack size, price or allergen codes.** | `Domain/Catalogue/Product.cs`, `ProductTranslation.cs` |
| Languages | `Language` = Bg, En, Fi. | `Domain/Common/Language.cs` |
| Gating | Capability matrix `Capabilities.For`, exposed on `/me`. `RequireLevel`. | `Application/Users/Capabilities.cs`, `UserAccess.cs` |
| AI batch | The importer's AI stages can be resumed and use the OpenRouter batch API (`translate`, `classify-diets`). Drafts are then reviewed in the admin review queue. | `Importer/Program.cs`, `Infrastructure/Ai/` |
| Audit | `IAuditLogWriter` + `AuditActions` constants. | `Application/Abstractions/Auditing/IAuditLogWriter.cs` |
| Secrets at rest | Data Protection keys are **not persisted**, so they cannot be used for long-lived retailer tokens as things stand. | `Infrastructure/Auth/AuthServiceCollectionExtensions.cs:49` |
| Web list UI | Copy as text, print, move to fridge. No Web Share. Safe external links through `SourceLink`. The UI kit has `RadioCardGroup`, `WizardProgress`, `Select`, `Tag`, `LockedFeature`, `UpsellCta`. | `web/src/features/shoppingList/`, `web/src/ui/` |
| Mobile | There is no React Native code yet. | — |

**Rules this plan keeps (non-negotiable):**
1. Only products the user confirms are handed off.
2. No silent substitutions.
3. Product IDs are never invented.
4. Prices are always labelled as estimates.
5. Nothing is marked bought, and nothing is added to My Kitchen, because of a handoff.
6. An external basket is never cleared or overwritten.
7. No scraping, no private endpoints, no browser automation, and no automated requests to retailer sites (including health checks). K-Ruoka bans "koneellinen käyttö" (automated use) and Wolt's terms §13.6 ban bots [V].
8. Retailer code is kept apart from core logic.
9. A restricted retailer is invisible, and answers 404, to anyone without a grant.
10. Users see AI output only after an Admin has reviewed it.

---

## 2. Gap analysis

| Need | Exists? | Gap |
|---|---|---|
| Missing ingredients, deduped, with quantities | ✅ | Reuse `ShoppingListView` as it is. |
| Country of the user | ✅ | Add a fallback for users with no `CountryCode` (§6). |
| Retailer list per country, visibility, grants | ❌ | New tables, admin endpoints and admin UI. |
| Search terms that match how people search in a shop | ⚠️ | The Fi names come from Bulgarian recipe naming. Needs a reviewed `ShopSearchTerm` per product and language. AI drafts it, an Admin reviews it. |
| Pack sizes | ❌ | A reviewed `TypicalPack` per product. Real retailer pack sizes only come in Phase 2. |
| Retailer products, GTIN, prices, stores | ❌ | No permitted source of this data today. Phase 2 (partner). |
| Account linking, tokens, transfer history | ❌ | Phase 3. |
| Share or export | ⚠️ copy only | Add Web Share and a text export shaped for a retailer. |

---

## 3. Recommended architecture

```mermaid
flowchart LR
  subgraph Clients
    W[React web<br/>features/shoppingBasket<br/>features/admin/retailers]
    M[React Native<br/>later]
  end
  subgraph Api
    E[/me/shopping-basket/*/]
    AD[/admin/retailers/*<br/>/admin/shop-hints/*/]
  end
  subgraph Application
    P[GetShoppingBasketHandler]
    RV[RetailerVisibility<br/>country + public/grant rule]
    L[RetailerLinkBuilder pure]
    K[PackEstimator pure]
    V[ShoppingListView existing]
    AR[Admin retailer + grant + hint-review handlers]
    PORTS["Phase 2+ role ports:<br/>IRetailerCatalogue, IRetailerStores,<br/>IRetailerAccountLink,<br/>IRetailerListWriter, IRetailerBasketWriter"]
  end
  subgraph Offline
    IMP[Importer verb draft-shop-hints] --> AI[ai-integration<br/>IShopHintDrafter batch]
  end
  subgraph Infrastructure
    DB[(Retailers, RetailerAccessGrants,<br/>UserShoppingPreferences,<br/>ShopSearchTerm/TypicalPack + status)]
    C["Infrastructure/Retailers/&lt;code&gt;<br/>(Phase 2+)"]
  end
  W & M --> E --> P --> V & RV & L & K
  W --> AD --> AR --> DB
  RV --> DB
  IMP --> DB
  PORTS -.-> C
  W -- "user's browser opens https link" --> RS[(Retailer site/app)]
```

**Data flow (Phase 1):**
1. `GET /me/shopping-basket/retailers` returns the countries the caller can choose from, the default country, and the retailers visible in it.
2. `GET /me/shopping-basket?retailer={code}` loads the retailer, applying the visibility rule; anything else is 404. It builds the caller's list with `ShoppingListView.BuildAsync` and adds, for each unchecked item:
   - the reviewed search term in the retailer's search language,
   - the reviewed pack estimate,
   - the handoff link.
3. The client reviews the list and opens links, copies or shares. For a term the user edited, it builds the link from `searchUrlTemplate`. **The only server write is the remembered retailer preference.**

**Why not one fat `IRetailerConnector`?**
- Small role ports plus capability-by-registration avoid "NotSupported" branches and keep fakes trivial.
- In Phase 1 a retailer is only **data**: a row an Admin edits, holding a URL template.

---

## 4. Retailer integration research (3 Dec 2026)

### Finland

| Retailer | Kind | Public API | Partner API | Write to list/basket | Handoff | Phase 1 entry |
|---|---|---|---|---|---|---|
| **S-kaupat** (SOK / S Group; Prisma groceries are sold here) | Consumer | None found [V by absence] | None found; would mean contacting SOK [U] | None for third parties. S Group's own recipes have "klikkaa ainekset kerralla koriin" ("add the ingredients to the basket in one click"), and Yhteishyvä Ruoka → S-ostoslista [V] | **Search `https://www.s-kaupat.fi/hakutulokset?queryString=<q>` works** [V], though it is not documented as an integration. Product URLs are `/tuote/<slug>/<13-digit code>`; the code looks like an EAN [U] | **Public, enabled** |
| **K-Ruoka** (Kesko) | Consumer | `developer.kesko.fi` has a "Grocery trade APIs" category [V]. What it contains can't be seen without signing in [U] | Probably needs an agreement [U] | No third-party write found. Own recipes have "Lisää ainekset ostoskoriin" ("add the ingredients to the basket"); shared list links exist in the app [V], but their format is not public [U] | Search URL **not confirmed** [U] | Public, **disabled** until you check the search URL by hand |
| **Meira Nova** (Kesko-owned foodservice wholesaler) | Wholesale (B2B) | Orders also flow in from kitchen systems (Aromi, Jamix) [V], which are not open to third parties [U] | [U] | [U] | **Login-only web shop for business customers** [V]: login at `meiranova.fi/tee-tilaus`. It has product search, order templates and live availability. The search URL can only be checked from a business account [U] | **Restricted**. An Admin adds it only after someone with an account checks the search URL by hand |
| **Valio Aimo** (formerly Heinon Tukku; Valio bought it in 2021) | Wholesale (B2B) | [U] | [U] | [U] | **The cash-and-carry web shop is now `https://pikatukku.valioaimo.fi/en/`** [V, by you, 9 Dec 2026], with cash-and-carry stores in Helsinki and Vantaa. Only Valio Aimo customers with a customer number can use it; the login is shared with My Aimo [V]. The old `heinontukku.fi` is superseded. The search URL is unconfirmed [U] | **Restricted**, same as Meira Nova. Replace `heinotukku.fi` with `valioaimo.fi` in `AllowedHostSuffixes`; a suffix also covers `pikatukku.` |
| **Wolt** | Marketplace | Merchant-only APIs [V] | Retail access on request [V] | No consumer basket API [V] | Venue pages only; terms §13.6 ban bots [V] | Not now |
| Lidl FI; Kauppahalli24; Foodie.fi | — | No online grocery shop [V]; Kauppahalli24 and Foodie are closed [V] | — | — | — | None |
| Instacart, Samsung Food, Chicory | Recipe-to-cart services | North America only; no Finnish retailers [U, very likely] | — | — | — | None |

### Bulgaria

Researched on 4 Dec 2026 (Phase 1c, task R-BG). Pages were only read, never automated: one fetch per page, and one search box test in a browser.

**Finding:** the big chains (Kaufland, BILLA, Fantastico) don't run their own online grocery shop. They sell online only through Glovo or Wolt. **eBag** is the only large Bulgarian online supermarket with its own shop.

| Retailer | Kind | Own online grocery shop | Search URL | Terms / robots | API or partner route | Phase 1 entry |
|---|---|---|---|---|---|---|
| **eBag** (Convenience JSC) | Consumer | **Yes** [V]: Sofia, Plovdiv, Pazardzhik, Pernik, Blagoevgrad, Bansko, Dupnitsa and others | **Search `https://ebag.bg/search/?products%5Bquery%5D=<q>` works** [V, 9 Dec 2026]: found by typing in the site's search box. Opened directly, it gives 570 results for мляко, 122 for хляб, and 117 for кисело мляко (a space as `%20`). `?q=` and `?query=` are dropped on load. robots.txt only blocks faceted params (`refinementList`, `sortBy`, ...) [V] | General terms: no clause on bots, scraping or linking found [V]. `/en/llm-info` asks AI assistants to link to ebag.bg for prices and availability [V] | **eBag MCP server** (`https://ebag.bg/mcp`, OAuth per customer) [V]. It can search products, fill the cart and shopping lists, and check slots; it cannot place or pay for orders. Partner page: `/en/partners` [V] | **Public, enabled**. Home `https://ebag.bg/`, search language BG. `ebag.bg` is in `AllowedHostSuffixes` |
| **Kaufland BG** | Consumer | **No**. Online orders "only through Glovo" [V] | Site search `/tursene.html` is for leaflets and info, not ordering [V] | No search rules in robots.txt [V] | None [V by absence] | None (the Glovo route is below) |
| **BILLA BG** | Consumer | **No**. Online orders "only through Glovo" [V] | — | robots.txt has a sitemap only [V] | None | None |
| **Fantastico** | Consumer | **No own shop found** [U]. Its stores are on Glovo (Plovdiv) and Wolt (Sofia) [V]. The homepage blocked automated reading | — | robots.txt allows everything [V] | None found | None |
| **Lidl BG** | Consumer | **Unclear** [U]. The site has an "Online shop" area, but no food delivery is stated | robots.txt blocks `/q/search?id=*` [V] | Not read | None | None until checked by hand |
| **METRO BG** (MShop) | Wholesale (B2B) | **Yes, for business customers** with a METRO card [V via help.metro.bg / metro.bg/dostavka search snippets] | [U]. metro.bg blocked automated reading | [U] | None found | **Restricted** candidate (like Meira Nova). An Admin adds it after checking the URLs by hand |
| **Glovo / Wolt** (Kaufland, BILLA, Fantastico stores) | Marketplace | — | Store pages are **per city** (`glovoapp.com/<lang>/bg/<city>/stores/kaufland-<code>`) [V]. In-store search has no URL format [V] | Wolt §13.6 bans bots (see Finland) | Merchant-only APIs | **Not now**: a per-country retailer with one `{q}` template doesn't fit per-city store pages |
| Pingo (Plovdiv), Randi (Sofia) | Local consumer | Yes, one city each [V] | [U] | Not read | None | Low priority |
| T Market; Supermag; bgm.bg | — | T Market: physical stores only [V]. Supermag targets offices [V]. bgm.bg blocked reading | — | — | — | None |

**Consequences for the plan:**
- Bulgaria in Phase 1 is **eBag only**, once its search URL is confirmed by hand. METRO is optional, as a Restricted entry for business users.
- **eBag's MCP server is the first sign of a real write path** (cart and shopping lists) in either country. It is built for a customer's own AI assistant, and it signs in per customer with OAuth. Using it from FridgeFork's server would still be a Phase 2 integration, so it needs eBag's agreement (contact via `/en/partners`). The Phase 2 rule stands: no work without a signed agreement.
- Nothing changes in code: Bulgarian retailers are still data. `ebag.bg` is in `ShoppingBasket:AllowedHostSuffixes` since 9 Dec 2026.

### Product data

- **GS1 Finland Synkka / GS1 Data** [V]: costs €3,000 per year as a data receiver. No store prices or availability. What the data may be shown for, and which fields it has, are [U].
- **Open Food Facts** [V]: about 21.8k Finnish products, under ODbL with share-alike, incomplete, with no prices. Use it only as a source of evidence for pack sizes during offline drafting, never as "the product you'll get".

### Trademarks

K-Ruoka's terms require written consent to use Kesko trademarks [V]. Retailer names are therefore shown as **plain text, with no logos**, until we have written permission.

---

## 5. Database design (domain-data)

Phase 1 is one migration, `SmartBasket_Retailers`.

| Table / column | Shape | Notes |
|---|---|---|
| `Retailers` | `Id` guid PK; `Code varchar(40)` unique; `Name nvarchar(80)`; `CountryCode char(2)`; `Kind` {Consumer, Wholesale}; `Visibility` {Public, Restricted}; `IsEnabled`; `SortOrder int`; `HomeUrl nvarchar(300)`; `SearchUrlTemplate nvarchar(300)`; `ProductUrlTemplate nvarchar(300) null`; `SearchLanguage` (Language); `Capabilities int` (flags; Phase 1 = SearchLink); `CreatedAt`, `UpdatedAt` | Index on `(CountryCode, IsEnabled, SortOrder)`. Not user data. |
| `RetailerAccessGrants` | `Id` guid PK; `RetailerId` FK → Retailers (cascade); `UserId` FK → AspNetUsers, null; `OrganizationId` FK → Organizations, null; `GrantedAt`; `GrantedByUserId` (no FK, like AuditLog); `Note nvarchar(200) null` (e.g. "customer no. given by user") | **CHECK: exactly one of `UserId` / `OrganizationId` is set.** Unique filtered indexes on `(RetailerId, UserId)` and `(RetailerId, OrganizationId)`. If User→Grant and Org→Grant cascades would create multiple cascade paths, domain-data uses `NoAction` on one path and deletes those rows in the store or eraser. |
| `UserShoppingPreferences` | PK `(UserId, CountryCode)`; `RetailerId` FK (cascade); `UpdatedAt` | One remembered shop per country. User FK cascades. |
| `ProductTranslations.ShopSearchTerm` + `ShopSearchTermStatus` | `nvarchar(80) null` + {Draft, Reviewed} | Users see only Reviewed values. Without one, the fallback is the product name. |
| `Products.TypicalPackAmount` / `TypicalPackUnit` + `TypicalPackStatus` | Complex `Quantity?` (`decimal(10,3)` + `Unit`) + {Draft, Reviewed} | Users see only Reviewed values. |

**GDPR**
- **Export:** the caller's `UserShoppingPreferences` and their **direct** grants (retailer name and grant date). Grants made through the organization are the organization's data, not the user's.
- **Erasure:** handled by cascade or by the eraser, as noted above.

**Designed now, migrated later**
- **Phase 2:** `RetailerProductMappings`:
  - Columns: ProductId, RetailerId, RetailerProductId, Gtin, Pack, Brand, Source {AiDraft, Admin, Partner}, Status {Draft, Reviewed}, VerifiedAt.
  - Only fields the partner contract lets us cache, with a TTL purge.
  - Prices and availability are never stored.
  - `UserShoppingPreferences.StoreId` is added only if the partner exposes stores.
- **Phase 3:**
  - `RetailerConnections`: encrypted refresh token.
  - `BasketTransfers`: unique `(UserId, IdempotencyKey)`.
  - `BasketTransferLines`.
  - All three go into the GDPR export and are erased by cascade after the token is revoked.

---

## 6. Backend plan (application-api; ai-integration offline)

### Visibility rule (`RetailerVisibility`, one place, used by every handler)

A retailer is visible to the caller only if **all** of these hold:
1. The retailer is enabled.
2. Its `CountryCode` is the requested country.
3. Its visibility is **Public**, **or** a grant exists for the caller's `UserId`, **or** a grant exists for the caller's `OrganizationId` and that organization is active.

The caller must be Pro or above (`RequireLevel(Pro)`, otherwise 403).

Anything not visible answers **404**, exactly like an unknown code, so restricted retailers can't be enumerated.

### Default country

The country is chosen in this order:
1. `?country=` in the request.
2. The user's `CountryCode`.
3. The organization's country.
4. The UI language: `fi`→FI, `bg`→BG.
5. Otherwise, no country is pre-selected and the user picks one.

The country list offered is **only countries with at least one retailer visible to the caller**.

### Endpoints

| Endpoint | Handler | Auth | Notes |
|---|---|---|---|
| `GET /api/v1/me/shopping-basket/retailers?country=` | `ListRetailersHandler` | Pro+ | Returns `{ country, countries[], retailers[{code,name,kind,homeUrl,capabilities}], preferredRetailerCode }`. Country names are localised on the client with `Intl.DisplayNames`. |
| `GET /api/v1/me/shopping-basket?retailer=` | `GetShoppingBasketHandler` | Pro+ | Read-only. Returns `items[{productId,name,category,isPantryStaple,toBuy,sourceCount,searchTerm,searchTermReviewed,packEstimate{pack,packs,buys}?,links{search,product?}}]` and `skippedChecked`. Unchecked items only. |
| `PUT /api/v1/me/shopping-basket/preference` | `SetShoppingPreferenceHandler` | Pro+ | Body `{retailerCode}`. The retailer must be visible to the caller; its country becomes the key. |
| `GET/POST/PUT /api/v1/admin/retailers[/{id}]` | Admin retailer CRUD | **Admin+** | No hard delete: disable instead. Templates are validated (below). AuditLog: `RetailerCreated` / `RetailerUpdated`. |
| `GET/POST/DELETE /api/v1/admin/retailers/{id}/grants[/{grantId}]` | Grant handlers | Admin+ | Grant to a user (looked up by e-mail or id) or to an organization. 409 if the grant already exists. Revoke. AuditLog: `RetailerAccessGranted` / `RetailerAccessRevoked`. Granting on a Public retailer is allowed and harmless; the UI hides the option. |
| `GET /api/v1/admin/shop-hints?lang=&status=Draft&sort=listed` | Review queue | Admin+ | Drafts, ordered by how many shopping lists contain the product. |
| `PUT /api/v1/admin/products/{id}/shop-hints` | Approve or edit | Admin+ | Body `{lang, shopSearchTerm?, typicalPack?, approve}` → Reviewed. AuditLog: `ProductShopHintsReviewed`. |

### Pure services

- **`RetailerLinkBuilder`:** puts `Uri.EscapeDataString(term)` into the template. Builds only `https` links, and only to the host of the retailer's `HomeUrl`. Never takes a URL from the client.
- **`ShopSearchTerms`:** term in `retailer.SearchLanguage`, in this order:
  1. The reviewed `ShopSearchTerm`.
  2. The product name in that language.
  3. The English name.

  If the term fell back, it sets `searchTermReviewed = false`.
- **`PackEstimator`:** works only when `ShoppingQuantities.AreComparable(toBuy, pack)`. Then `packs = ceil(max(toBuy)/pack)` and `buys = packs × pack`. Otherwise it returns "check pack size". It never converts between pieces and grams.

### Template validation (admin input)

- `HomeUrl` must be absolute `https`.
- Search and product templates must be `https` on the **same host as `HomeUrl`**, with exactly one `{q}` placeholder, in the query or the last path segment.
- No credentials or fragments.
- A configurable host allowlist `ShoppingBasket:AllowedHostSuffixes` gives defence in depth, so a compromised admin account can't send users to a look-alike domain. If the list is empty, any https host is allowed.

### Options and capability

- `ShoppingBasketOptions` holds `Enabled` and `AllowedHostSuffixes`. It is read lazily in `Program.cs`, and nothing in it touches the database.
- `CanUseSmartBasket = level ≥ Pro && options.Enabled` in `Capabilities.For`.

### Offline AI (ai-integration + domain-data)

- **The port:** `IShopHintDrafter` lives in `Application/Translation/ShopHints/`, which ai-integration already owns, so the ownership map doesn't change.
  - **Inputs:** product names and synonyms in Bg/En/Fi, and the category.
  - **Output:** a JSON schema with `{productId, lang, shopSearchTerm, typicalPack{amount,unit}|null, confidence}`.
  - **Model and settings:** the batch API, with the same model and fallback as translation, length-checked, and no user text in the prompt.
  - **Implementation:** in `Infrastructure/Ai/`, with a fake for tests.
- **The importer verb:** `draft-shop-hints [--lang fi] [--top 500] [--only-missing]` (domain-data):
  - Can be resumed (`.local/importer/`).
  - Writes **Draft** only, and never overwrites a Reviewed value.
  - Run by an operator, never at request time.
- **Phase 2:** the same pattern drafts `RetailerProductMappings` from partner catalogue data. They too are Draft until an Admin reviews them.

### Phase 2+ ports (designed, not built)

```csharp
interface IRetailerCatalogue    { SearchAsync(query, storeId?, ct); GetAsync(retailerProductId, storeId?, ct); }
interface IRetailerStores       { NearbyAsync(postcode, ct); }
interface IRetailerAccountLink  { BeginAsync(userId, ct); CompleteAsync(code, state, ct); RevokeAsync(userId, ct); }
interface IRetailerListWriter   { CreateListAsync(userId, lines, idempotencyKey, ct); }  // a new list, never edits an existing one
interface IRetailerBasketWriter { AddLinesAsync(userId, lines, idempotencyKey, ct); }    // only adds; deliberately no Clear/Replace
```

- Implementations are named `HttpClient`s with resilience handling, following `AiServiceCollectionExtensions`:
  - About 10 s in total.
  - Retries only for reads, or for writes the retailer de-duplicates by key.
  - No blind retry on a 429.
- A `FakeRetailerConnector` is the default, so CI makes zero real calls.
- Capabilities are the retailer row's flags **AND** "a connector registered the port".
- **Phase 3 transfer service:**
  1. Claims `(UserId, IdempotencyKey)` using the `BillingStore` claim pattern.
  2. Records lines as Pending → Added / Failed / Unknown / Unsupported.
  3. On a retry, resends only lines that are not Added.
  4. An Unknown line is never resent automatically.

---

## 7. Frontend plan (frontend)

### User flow

- **Entry point:** a "Shop missing products" button on `ShoppingListPageView`, on the desktop toolbar and in the phone `ActionMenu`.
  - **Pro+** users with unchecked items see the button.
  - **Below Pro** users see a `LockedFeature` with `UpsellCta plan="pro"`, following the `SnapFridgeCard` pattern.
  - Nothing is shown while capabilities are still loading.
- **Route:** `/:lang/shopping-list/shop` (NOINDEX). Feature folder `web/src/features/shoppingBasket/`. A new `UpsellFeature` member is `smartBasket`.
- **Step 1, choose shop:**
  - A country `Select`, pre-selected as described in §6, listing only countries that have retailers for this user.
  - A `RadioCardGroup` of retailers, shown as text names with a Consumer/Wholesale `Tag`. Restricted ones look the same as any other.
  - "Remember my choice" saves the preference for that country.
  - If the country has no retailers: "No shops are available for <country> yet."
- **Step 2, review:** one row per unchecked item.
  - Each row shows the name, the amount to buy, the search term, and a pack estimate `Tag` ("≈ 2 × 400 g, typical pack").
  - The user can untick an item to leave it out, or edit its search term for this session only. An edited term is used in the shop link too (decided 9 Dec 2026): the basket response carries the validated `searchUrlTemplate`, and the client puts the encoded edited term in place of `{q}`.
  - Pantry staples are unticked by default, with a "check your pantry" note.
  - Rows are grouped: Ready / Check pack size / No amount.
- **Step 3, hand off:**
  - Per item: "Open in <shop>" via `SourceLink kind="retailer"` (`rel="noopener noreferrer"`, https enforced), with an "opened" mark kept in `sessionStorage`.
  - "Copy list" (extends `formatShoppingListText`).
  - "Share" (`navigator.share`, falling back to copy).
  - "Go to <shop>".
  - A wholesale retailer shows "You'll need to sign in to your <shop> business account".
- **Copy rules:**
  - A persistent notice: "Nothing is ordered or paid yet. You finish at <shop>."
  - No prices in Phase 1.
  - Nothing is ticked automatically.

### Admin UI (`features/admin/retailers/`)

- **Retailers list:** filter by country; columns name, kind, visibility, enabled, sort order.
- **Retailer form:** inline validation that mirrors the server rules, and a "Test link" button that opens a sample search link in a new tab, so the admin checks it by hand.
- **Grants tab:**
  - Add a user by e-mail, or pick an organization; optional note.
  - List of grants with revoke.
- **Shop hints review queue:**
  - Draft term and pack next to the product's names.
  - Approve / edit / skip, ordered by how many lists the product is on.
  - Keyboard-friendly, like the existing review queue.

### Common rules

- Use the peach tokens, which the design system reserves for the shopping list.
- Copy the look of `ShoppingDesktop/Mobile.dc.html`; there is no basket mockup.
- Put `data-cy="shopping-basket-*"` / `admin-retailers-*` on every interactive element.
- Add every new string in bg, en and fi.

### React Native (later)

- RN uses the same endpoints and DTOs.
- It opens links with `Linking.openURL` and shares through the native share sheet.
- Pure helpers stay DOM-free, so they can move into a shared package.

### Phase 2/3 additions

- Product cards: image, brand, pack size, and an estimated unit price ("estimated · store · time").
- Availability, alternatives, a pack-count stepper and manual search.
- A transfer result screen: Added / Failed / Needs action / Unknown, plus "Continue at <shop>".

---

## 8. Product matching strategy

| Phase | Runtime (per request) | Offline (batch, reviewed by an Admin) |
|---|---|---|
| 1 | Deterministic. Catalogue product → reviewed search term → the **retailer's own search** ranks the results. Pack estimate only within the same unit family. | AI drafts `ShopSearchTerm` and `TypicalPack`; an Admin approves. |
| 2 | Deterministic ranking over partner catalogue results. **Hard filters:** diet conflicts (`DietTraits`), and allergens only from retailer data, never inferred. **Score:** reviewed mapping or GTIN > category > trigram similarity (reuse `ProductNameResolver`) > size fit (fewest packs that cover the need, then least overbuy) > unit price. A low score means the user must choose. | AI drafts `RetailerProductMappings` for products with no match; an Admin approves. |
| 3 | Same as Phase 2. Only lines the user confirmed are sent. | — |

**Example (Phase 2):** a 500 g need with 400 g packs → 2 packs: "you'll buy 800 g, 300 g extra". If a 500 g pack is stocked, it ranks first.

**Why AI only offline:**
- The catalogue is small and curated, and retailers' search already does the ranking.
- AI at request time would add cost and latency, and risk silent substitutions.

---

## 9. Security assessment

- **Phase 1 surface:**
  - No credentials and no outbound calls from the server.
  - Links are built only from templates an Admin validated, using an escaped term, so there is no open redirect.
  - The client also re-checks links with `safeHttpsUrl`.
- **Authorization:**
  - `/me/*` requires Pro or above.
  - Retailer visibility is checked on the server on **every** request, through the visibility rule. A revoked grant, or an organization that is deactivated, takes effect at once.
  - Restricted retailers answer 404.
  - Admin endpoints use `Roles.AtLeast(Admin)`, and **every** change writes an AuditLog row.
  - CompanyAdmin cannot grant retailers; open decision D2.
- **Privacy:**
  - List contents never leave FridgeFork from the server.
  - Only the user's own browser sends a search term to the retailer, when the user clicks.
  - Grants are personal data: they are included in the export and erased with the account.
  - Analytics (with consent) record counts and the retailer code only.
- **Phase 3:**
  - OAuth only, never passwords.
  - Refresh tokens are encrypted with Data Protection, once its keys are persisted (Azure Blob plus a Key Vault key, a few cents a month), under a dedicated purpose.
  - Tokens are never sent to React or RN.
  - Tokens are revoked on disconnect and on account erasure.
- **Legal:**
  - Before marketing the feature, get written OK from SOK and Kesko (and the wholesalers) for deep links and use of their names.
  - No logos.
  - If any Open Food Facts data is stored, its ODbL obligations apply.

---

## 10. Testing strategy (qa-test)

### Unit tests

- **Link builder:**
  - Escaping, including ä/ö, & and #.
  - Host lock and https only.
  - A bad template is dropped.
- **Template validator:**
  - Same host as `HomeUrl`, exactly one `{q}`, no credentials or fragment.
  - Host allowlist.
- **Search terms:**
  - Only Reviewed terms are used; a Draft is ignored.
  - The language comes from the retailer, not from the UI.
- **Pack estimator:**
  - Same unit family; kg vs g; ranges; units that can't be compared; no pack set.
- **Visibility rule (table-driven):**
  - Public; restricted with a user grant; restricted with an organization grant.
  - Organization inactive; grant revoked; retailer disabled; wrong country.
- **Default-country order.**
- **Capability:** Pro+ only.

### Integration tests

- **Access:**
  - A guest gets 401; User level gets 403; Pro gets 200.
  - A restricted retailer gives 404 without a grant and 200 with one; access works through organization membership and stops when the organization is deactivated.
- **Countries:** the list contains only countries visible to the caller.
- **Admin:**
  - CRUD and grants write AuditLog rows; below Admin gets 403.
  - A duplicate grant gets 409.
  - A grant with both, or neither, of user and organization is rejected.
- **Preferences:** the preference round trip; the export includes preferences and direct grants; erasure removes them.
- **Shop hints:** approving moves a draft to Reviewed; users never see a Draft.
- **Importer:** `draft-shop-hints` with the fake drafter writes Drafts and never overwrites a Reviewed value.

### Cypress component tests

- The country and retailer step (including no retailers).
- The review step states.
- The hand-off notice and the wholesale sign-in hint.
- `SourceLink kind="retailer"`.
- Share falling back to copy.
- The admin retailer form validation, the grants tab and the review queue.

### Cypress E2E (seed `--profile e2e` adds a public FI test retailer and a restricted one)

1. **Pro user flow:**
   1. Plan a meal.
   2. Add the missing products.
   3. Shop → FI is pre-selected → open the public retailer.
   4. Check the hrefs and `rel`.
   5. Check that nothing was ticked and the fridge is unchanged.
2. **Restricted retailer:**
   1. An admin grants the restricted retailer to the Pro user's organization.
   2. It appears for that user.
   3. The admin revokes the grant.
   4. It disappears.
3. **Free user:** sees the locked card.

Retailer hosts are blocked with `cy.intercept`.

### Phase 2/3

- A fake connector with fault injection: timeout, 429, 5xx, partial batch, duplicate retry.
- Idempotency.
- Unknown lines are never resent.
- No code path clears the basket.
- Encrypting and decrypting a token gives back the same token.

---

## 11. Deployment

- **Phase 1** needs no new Azure resources and no paid services.
  - **The feature ships switched off** (your decision, 9 Dec 2026). An Admin or SuperAdmin switches it on in the admin panel, globally and per company:
    - **Global switch:** on or off for everyone. Until an Admin first saves it, the value comes from `ShoppingBasket:Enabled`. That is `false` in `appsettings.json` (production) and `true` in the Testing profile.
    - **Per company:** each company is *Follow global* (the default), *Always on* or *Always off*. So the feature can be piloted with a few companies while it's off for everyone, or kept from one company while it's on for everyone. People without a company follow the global switch.
    - Either way, only Pro and above get it. Every change writes an `AuditLog` row.
    - When it's off for someone, the app hides the "Shop missing products" button, the Pro upsell card and the page, and the `/me/shopping-basket` endpoints answer 403 `feature-disabled`. Admin → Shops and the shop-hints review keep working, so shops can be set up before switching on.
  - Configuration: `ShoppingBasket:Enabled` (the fallback above) and `ShoppingBasket:AllowedHostSuffixes` (e.g. `s-kaupat.fi;k-ruoka.fi;meiranova.fi;valioaimo.fi;ebag.bg`).
  - Retailers are data, stored per database. The dev entries don't travel with a deploy. In every other environment (pre-launch, production), an Admin enters them again through **Admin → Shops** after deploy:

    | Code | Name | Country | Search language | Kind, visibility | Home page | Search link template |
    |---|---|---|---|---|---|---|
    | `s-kaupat` | S-kaupat | FI | Suomi | Consumer, Public, enabled | `https://www.s-kaupat.fi/` | `https://www.s-kaupat.fi/hakutulokset?queryString={q}` |
    | `ebag` | eBag | BG | Български | Consumer, Public, enabled | `https://ebag.bg/` | `https://ebag.bg/search/?products%5Bquery%5D={q}` |

    Leave the product link template empty and set sort order 10. K-Ruoka, Meira Nova and Valio Aimo are added later, after a person checks their links (see the status at the top).
  - To change the list in an environment, set one variable per entry with its index (`ShoppingBasket__AllowedHostSuffixes__5`, and so on). Entries merge with `appsettings.json` by index; the name without an index is ignored (corrected 2026-12-24).
- The migration must also be applied to `FridgeFork_E2E`.
- **Reviewed shop hints and corrected names** live in `db/catalogue/shop-hints.json`. It is exported from the dev database with `export-shop-hints` and committed after each admin review session.
  - Run `import-shop-hints --dry-run` and then `import-shop-hints` on every other database: a fresh import, pre-launch or production. Run it after `load`, `import-ids` or `import-csv`.
  - Only Reviewed values are carried. Drafts in the target stay Drafts. Products are matched by `ExternalId` and never created.
  - Then call `POST /api/v1/admin/catalogue/reload` on a running API so it picks up the names.
- **Monitoring:**
  - A structured log per basket build: retailer, item count, number of terms that fell back.
  - A client event `basket_handoff`, sent only with consent.
  - Together they give **evidence of demand** for partnership talks.
- **When a retailer changes a URL:** an Admin edits the row. No deploy is needed, and no automated probing is done.
- **Phase 3 adds:** Data Protection keys in Blob storage with a Key Vault key, connector secrets as Container Apps secrets, and App Insights tracking of connector calls.

---

## 12. Phases, owners and gates

| Phase | Work | Owner agents | Exit gate |
|---|---|---|---|
| **1a Retailers + handoff** | **Migration** (Retailers, Grants, Preferences, hint columns with status) → **API**: visibility rule, handlers, admin CRUD and grants, capability, OpenAPI → **Web**: shop flow, admin retailers UI, i18n → **Tests** | domain-data → application-api → frontend → qa-test (alone, at the end) | Touched specs pass. An Admin can create S-kaupat (FI), and a Pro FI user hands off to it. A restricted retailer is visible only through a grant. |
| **1b Offline drafting + review** | **Port + batch:** `IShopHintDrafter`, its fake and its OpenRouter batch implementation → **Importer:** `draft-shop-hints` → **Admin:** review queue API and UI → review the top 200 Fi terms and packs | ai-integration, domain-data, application-api, frontend, qa-test | Users never see a Draft. Reviewed terms cover ≥ 90 % of listed items, weighted by how often they appear. |
| **1c More retailers (data, not code)** | **Done 9 Dec 2026 with S-kaupat (FI) and eBag (BG).** K-Ruoka, Meira Nova and Valio Aimo (formerly Heinon Tukku) come later: a person checks their URLs by hand → Admin enters them. **R-BG:** research Bulgarian retailers → Admin enters them. | orchestrator (research), Admin (data) | Each retailer's sample link checked by hand and recorded |
| **2 First partner** | Later, and not a blocker for production. Starts only once there is a signed agreement and documentation. Read-only catalogue, stores and prices; `RetailerProductMappings` with AI drafts reviewed by an Admin; matching UI. | all | Contract tests against the partner sandbox; CI passes using the fake |
| **3 Write** | Account link, write to a saved list or the basket, transfers, idempotency | all | Retry and partial-failure suite passes; legal sign-off |
| **4 Smart shopping** | Cost comparison, preferences, affiliate | — | Future work |

**Your business actions, in parallel:**
- Sign up at developer.kesko.fi and read its grocery API catalogue.
- E-mail SOK and Kesko (and Meira Nova and Valio Aimo) for written permission to deep-link and use their names, and ask about partner APIs.
- Ask GS1 Finland which fields its data has and how they may be shown.

---

## 13. Original proposal vs recommendation

| Topic | Original | Recommendation | Trade-off |
|---|---|---|---|
| First deliverable | Connector + matching + transfer | Handoff MVP with no connector | Value now, no dependence on partners |
| Retailers | Table | An Admin-managed table with **country, Public/Restricted visibility, user/organization grants** and URL templates | An Admin UI to build, but adding a retailer (Finland, Bulgaria, the EU later) is data, not code |
| Connector | One `IRetailerConnector` | Role ports + capability by registration | More types, no NotSupported branches |
| Matching | Deterministic + AI for unclear cases | Deterministic at runtime; **AI offline only, reviewed by an Admin** | Cheaper, predictable, no silent substitutions |
| Retailer products and stores | Tables now | Phase 2, with a partner, cached as the contract allows | No stale or unlicensed data |
| Tokens and transfers | Now | Phase 3 | No secrets held before they are useful |
| Pack counts | Retailer packs | Reviewed typical pack now, labelled as an estimate; real packs in Phase 2 | Useful now; may differ from the shelf |

**Challenge questions, answered:**
- **Is a connector abstraction best?** Yes, once there is something to connect, and as role ports.
- **Is AI needed?** Only offline, for drafts an Admin reviews.
- **Can it work without APIs?** Yes: Phase 1.
- **Is there a simpler transfer?** Search links plus copy and share. If a retailer documents an import format for shared lists, it becomes a `SharedListImport` capability. That is the best first ask in partnership talks.
- **Are there standards that cut effort?** GS1 (paid, no prices) and Open Food Facts (ODbL, incomplete). No aggregator covers Finland [U].
- **Other Finnish options?** In practice the market is S Group and Kesko, plus the wholesalers (restricted) and Wolt later.
- **Lowest cost?** Phase 1: no infrastructure and no third-party cost. One-off batch AI spend for the drafts.
- **What could fail?**
  - Search URLs are not a documented integration (mitigation: an Admin edits the row).
  - Retailers may object to name use (mitigation: ask first, text only).
  - Users may see little value over copy-paste (mitigation: reviewed terms and pack estimates).
  - Retailers' own recipe-to-basket features compete with it.
  - Partnerships may never come.
  - Pro-only gating limits demand data.

---

## 14. Acceptance criteria

### Phase 1

1. Pro+ users with at least one unchecked item see "Shop missing products". Users below Pro see the locked card. Guests have no list.
2. The country is pre-selected from the user's `CountryCode`, following the fallback order. Only countries with retailers visible to that user are offered.
3. **Restricted retailers:**
   - Shown only with a grant to the user, or to the user's active organization.
   - Otherwise they answer 404 and are missing from every list.
   - Revoking a grant hides the retailer on the next request.
4. **Basket contents:**
   - Exactly the unchecked items.
   - `toBuy` matches the list page.
   - Each search term is Reviewed, or else the name fallback, which is flagged.
5. **Links:**
   - https, on the retailer's host.
   - `rel="noopener noreferrer"` and open in a new tab.
   - Use the retailer's search language.
6. Pack estimates show only for units that can be compared, and only from Reviewed packs, labelled "typical pack".
7. No basket action ticks or removes a list item or changes the fridge. The "nothing ordered or paid" notice is visible.
8. **Admin actions:**
   - Every retailer, grant and hint change is Admin+ and writes an AuditLog row.
   - Templates that are not https, point to another host, or lack `{q}` are rejected.
9. The GDPR export includes preferences and direct grants. Erasure removes them.
10. **Offline drafts:**
    - `draft-shop-hints` writes Drafts only.
    - No AI call happens at request time; checked by test and by the absence of the AI port in the `/me/shopping-basket` handlers.
11. OpenAPI and Orval are regenerated. Lint, including the i18n check, passes. The server makes zero outbound requests.

### Phase 2

- Suggestions come only from partner data and mappings an Admin reviewed.
- A low score requires the user to choose.
- Prices show as "estimated · store · time".
- Caching follows the contract.

### Phase 3

- N lines get N results.
- A retry never duplicates an Added line.
- An Unknown line is never resent.
- No code path clears or replaces a basket.
- Tokens never appear in responses or logs.

---

## 15. Complexity and risk

| Component | Complexity | Risk |
|---|---|---|
| Visibility rule + grants (user/organization) | Medium | Medium: leaking a restricted retailer is the main security case; it gets table-driven tests |
| Admin retailers UI + template validation | Medium | Low |
| Handoff flow (web) | Medium | Low |
| Offline drafter + review queue | Medium | Low tech; review effort is ongoing |
| Partner catalogue + matching (P2) | High | **High: needs a commercial agreement** |
| Account link + basket write (P3) | High | **High: legal, security, unknown API behaviour** |

---

## 16. Open decisions

| # | Decision | Recommendation |
|---|---|---|
| D1 | Organization members granted a wholesale retailer but on Free | Still Pro+ required (T1). Revisit if companies get their own plan. |
| D2 | May a CompanyAdmin grant restricted retailers to their own members? | No. Admin+ only for now. |
| D3 | Branch base | `feature/smart-shopping-basket` from `main` after PR #13 (billing) merges |
| D4 | Owner of `Infrastructure/Retailers/**` (Phase 2+) | application-api (like Payments), recorded in AGENTS.md |
| D5 | Who may edit URL templates | Admin+ (audited, with the host allowlist as a safeguard) |

---

## 17. Verification (after implementation)

- **Build and checks:** `dotnet build FridgeFork.sln`, then `npm --prefix web run generate:api`, `lint` and `typecheck`.
- **Touched tests only:**
  - `dotnet test tests\FridgeFork.Application.Tests\... --filter "FullyQualifiedName~ShoppingBasket|FullyQualifiedName~Retailer"`
  - The integration group, with `FRIDGEFORK_TESTS_SQLSERVER`.
  - `component.ps1 -Spec 'ShoppingBasket*,AdminRetailer*'`
  - `e2e-local.ps1 -Spec cypress/e2e/smart-basket.cy.ts -Configuration QA -ApiPort 5190`
- **Migration:** apply it to `FridgeFork_E2E`.
- **Manual checks:**
  - Admin creates S-kaupat (FI) and uses "Test link".
  - A Pro FI user opens 10 common products and gets sensible results.
  - A restricted test retailer appears only after a grant to the user's organization.

---

## 18. Sources (accessed 3 Dec 2026)

- s-kaupat.fi: `/hakutulokset?queryString=maito`, `/reseptit`, `/sivu/tilaus-ja-toimitusehdot`, `/robots.txt`, `/sitemap_index.xml`
- reaktor.com/work/yhteishyvä-ruoka
- S Group's terms of use for digital services: s-etukortti.fi/en/terms-of-use-for-digital-services
- developer.kesko.fi
- k-ruoka.fi: `/artikkelit/palvelun-kayttoehdot`, `/robots.txt`, `/reseptit/jauhelihakastike`
- K-Ruoka on the App Store (id1012903895)
- developer.wolt.com/docs (getting-started/retail, wolt-drive)
- explore.wolt.com/en/fin/terms §13.6
- lidl.fi: Lidl Plus terms
- kauppahalli24.fi
- gs1.fi/fi/synkka and gs1.fi/fi/gs1-data
- world.openfoodfacts.org/terms-of-use
- docs.instacart.com/developer_platform_api
- chicory.co creators FAQ
- Meira Nova and Heino Tukku (Phase 1c, web search results, accessed 5 Dec 2026):
  - meiranova.fi: `/tee-tilaus`, `/meira-nova/nettikauppa`, `/palvelut/tilauspalvelut`
  - heinontukku.fi: `/pikatukkujen-verkkopalvelu/` (superseded)
  - Valio press release on buying Heinon Tukku; fi.wikipedia.org/wiki/TukkuHeino
- Valio Aimo (accessed 9 Dec 2026): `pikatukku.valioaimo.fi/en/` (given by you); valioaimo.fi `/en/cash-and-carry`, `/en/become-a-customer/cash-and-carry`; kkv.fi press release approving the Valio and Heinon Tukku merger

Bulgaria (accessed 4 Dec 2026):
- ebag.bg: `/`, `/search/` (tested `?q=` and `?query=` in a browser), `/robots.txt`, `/en/terms`, `/en/llm-info` (updated Nov 2026)
- ebag.bg, 9 Dec 2026: `/search/?products%5Bquery%5D=` with мляко, хляб and кисело мляко, checked in a browser; only necessary cookies allowed
- s-kaupat.fi, 9 Dec 2026: `/hakutulokset?queryString=` with maito (1306 results) and rasvaton maito (112), checked in a browser
- kaufland.bg: `/`, `/moyat-kaufland/uslugi/dostavka.html`, `/robots.txt`
- billa.bg: `/`, `/billa-e-online-v-glovo`, `/robots.txt`
- lidl.bg: `/`, `/robots.txt`
- fantastico.bg: `/robots.txt` (the homepage refused automated reading); store listings on glovoapp.com (Plovdiv) and wolt.com (Sofia)
- metro.bg: `/dostavka`, help.metro.bg (search snippets only; the site refused automated reading)
- glovoapp.com/en/bg/varna/stores/kaufland-var
- tmarket.bg, supermag.bg, randi.bg, pingo.bg (homepages); bgm.bg refused reading
