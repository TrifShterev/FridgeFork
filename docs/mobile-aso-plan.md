# FridgeFork — Being found in the app stores (ASO)

Written 2026-12-30. Part of `docs/mobile-app-plan.md` (milestone M9). Nothing is built or published yet.

**ASO** (App Store Optimization) is what SEO is for a website: people should find the app in Google Play and the App Store, and install it after they see its page. The website's SEO stays in `docs/seo-plan.md`.

## 1. How it differs from SEO

| | Website (SEO) | App (ASO) |
|---|---|---|
| Where people search | Google | Google Play, App Store |
| What is read | Every page | Only the store page: name, short texts, category. **Recipes inside the app are not read** |
| What else counts | Links, speed, content | Ratings, installs, how people use the app, crashes |
| Changing a text | At once | Google: after a review. Apple: most texts only with a new app version |

Two consequences:
- The website still does the work for "recipe for …" searches. The app gets people from it (§6).
- A bad app cannot be fixed with good keywords. Google shows an app less when 1.09 % or more of its daily users see a crash.

## 2. Rules that shape our texts

| Rule | Effect on FridgeFork |
|---|---|
| **The App Store has no Bulgarian.** Its product pages exist in 50 languages, Finnish among them. In Bulgaria people see the English (U.K.) page | Google Play: bg, en, fi. App Store: en and fi; §5 shows how Bulgarian users still get Bulgarian pictures |
| Google: no price words such as "free" or "discount", no "best" or "#1", no emojis | The web's search texts say "Free to start" and "Безплатно". **They cannot be copied** |
| Apple: no prices in name, subtitle or pictures; paid features must be marked | SnapMyFridge, the planner and cookbooks need Pro. Pictures that show them say "Pro" |
| No lists of keywords, no names of other apps or brands | No supermarket logos, no "like …" |
| Honest claims only | No weight-loss or health promises, and never "safe for allergies" |

## 3. Search words

First look at the competition on 2026-12-30, with Apple's public search and general words only:

| Search | Result | Meaning |
|---|---|---|
| bg "рецепти" | Small apps; the most rated one has 107 ratings | Good chance |
| bg "рецепти хладилник" | **One app**, without ratings | Best chance |
| bg "меню за седмицата" | No app | Free, but maybe few people search it |
| bg "готвене" | Only cooking **games** | Not worth a place in the title |
| fi "reseptit" | K-Ruoka (17,878 ratings), Valio, Yhteishyvä | Hard |
| fi "jääkaappi reseptit" | Nine small apps, none with ratings | Good chance |
| en "fridge recipes", "what can I cook" | Many new apps; SuperCook leads with 2,703 ratings | Hard; the word "Fridge" in our name helps |

This shows who competes, **not how many people search**. Before the texts are final:
1. Take the real search words from Search Console, once the website is public.
2. Compare them in Google's Keyword Planner (needs a free Google Ads account).
3. Repeat the competitor check in Google Play itself.
4. Check that the name "FridgeFork" is free in both stores and as a trademark. This was not checked, because it would have sent the name to outside services.

## 4. Draft texts

Lengths are counted. A native speaker checks the Finnish; the user approves all three.

| Field | Limit | bg | en | fi |
|---|---|---|---|---|
| Name (both stores) | 30 | FridgeFork: рецепти и меню (26), Google only | FridgeFork: Recipes & Menus (27) | FridgeFork: Reseptit ja menut (29) |
| Short description (Google) | 80 | Готви с това, което вече имаш в хладилника: рецепти и менюта за минути. (71) | Turn what is already in your fridge into recipes and three-course menus. (72) | Tee jääkaapin aineksista reseptejä ja kolmen ruokalajin menuja. (63) |
| Subtitle (Apple) | 30 | – | Cook what you already have (26) | Kokkaa siitä, mitä jo on (24) |
| Keywords (Apple, not visible) | 100 | – | meal,ingredients,dinner,pantry,shopping,list,planner,weekly,leftovers,рецепти,хладилник,готвене (95) | jääkaappi,ruokalista,ostoslista,kauppalista,ruoka,viikko,ateria,ainekset,tähteet,kokkaus,ruokaohje (98) |

- **Why recipes and menus lead:** every account gets them. The planner and SnapMyFridge need Pro.
- **Bulgarian words in Apple's English keywords:** the English page is the one Bulgarian users get. It is a test, not a promise: Apple does not say how it treats this. Remove them if they bring nothing after two months.
- **Full description (Google, up to 4,000 characters):** the first two sentences say what the app does. Then short sections: fridge, recipes, menus, shopping list, "With Pro", diets with the allergy note, languages. Each important word once or twice, in normal sentences.
- **Category:** Food & Drink in both stores. Not Health & Fitness: that is the wrong neighbourhood and invites health-app questions (deployment plan §9.1).

## 5. Pictures

| Asset | Google Play | App Store |
|---|---|---|
| Icon | 512 × 512 | From the app |
| Screenshots | 2–8 per language. **At least 4 at 1080 × 1920 or larger**, otherwise Google does not recommend the app in some places | 1–10 per language for the iPhone size Apple asks for. None for iPad: the app is made for phones |
| Banner | 1024 × 500 | – |
| Languages | bg, en, fi | en, fi |

**Story of the pictures.** The first three matter most, because they also show in search results:
1. Your fridge → "Add what you have"
2. Recipes on tickets → "Get three recipes"
3. A three-course menu
4. The recipe with "in your fridge" and "missing"
5. The shopping list. "Also without a connection" only with the mark "Pro"
6. SnapMyFridge, marked "Pro"
7. The week planner, marked "Pro"
8. Three languages, seven diets

- Real app screens in the Kitchen style, with one short line each. Text alternatives for every picture on Google Play.
- **Recipes in the pictures: only ones whose text and photo we may use in advertising.** No gotvach.bg recipes, which the website also keeps out of search. Recipes from the Kaggle set need their credit, so our own recipes are simpler.
- **Bulgarian on the App Store:** a custom product page (up to 70 are possible, each with its own link) with Bulgarian pictures and promotional text. The Bulgarian website links to it. The description stays English.
- Google Play allows up to 50 extra listings, by country or search word. Not needed at the start.

## 6. From the website to the app

The largest source at the start, because the website already has recipe pages in three languages.

| # | Work | Detail |
|---|---|---|
| W1 | Recipe links open in the app | App Links and Universal Links for `/{lang}/recipes/{slug}`. Without the app the same link opens the website. Also from Google results |
| W2 | Install banner on phones | iPhone: Apple's own banner, one line in the page head. Android: our own small bar. Never a full-screen pop-up: Google advises against it for search. Can be closed and stays closed |
| W3 | Page `/{lang}/app`: **one page on the existing website, not a second web app** | What the app does, both store buttons, one QR code for desktop that opens the right store. In the sitemap, with the search words of §3 |
| W4 | Store buttons | Footer, confirmation e-mail, recipe page after "Save". A page that already shows the badges gets a text link in the footer (Apple: one badge per layout) |
| W5 | Data for search engines and AI assistants | `MobileApplication` markup on W3 and a line in `llms.txt`. **No star rating:** Google does not allow ratings copied from other sites |
| W6 | Sharing from the app | Shares the website link, so the receiver sees the recipe with or without the app |
| W7 | Banner on every desktop landing page | The phone screen stays on, and the app works even without internet (with Pro and Premium). Both store buttons and the QR code. Task T5.8 in the app plan |
| W8 | Badges in the side menu | For logged-in people on a computer, under the quote card. Task T5.9 in the app plan |

Nothing of this is shown before the app is in the store. One setting per store switches it on; both are switched on together, because the app comes out in both stores on the same day.

## 7. Ratings and reviews

- Use the store's own rating window (`expo-store-review`). Apple shows it at most three times a year; Google limits it too.
- **When:** from the third day of use, after a success such as a third saved recipe or a finished shopping list. Never after an error, at a limit or at a purchase.
- **Never ask "Do you like the app?" first.** Google forbids it.
- "Help, privacy and terms" (`AppHelp`) has "Rate the app" as a normal link to the store. "Contact us" next to it is the way to report a problem.
- Answer reviews in the user's language, within a few days in the first months. No rewards for ratings.

## 8. Measuring without tracking

No extra SDK and no new processor (matches D4 in the app plan).

| Question | Source |
|---|---|
| Which searches show the app? | Play Console, search terms. What Apple shows is checked in M11 |
| Do people install after seeing the page? | Play Console and App Store Connect |
| Which website link works? | Links with `utm_source` and `utm_campaign` (Google), campaign links (Apple) |
| Is the app healthy? | Crash and "not responding" rates in Play Console |

**After the release:**
- Weekly in the first month, then monthly: search words, installs per view, ratings, crashes.
- Change one thing at a time and wait at least two weeks.
- Google's own A/B test for pictures and texts makes sense only with enough visitors, not in the first weeks.

## 9. Tasks

| Task | Work | Who | Milestone | Done when |
|---|---|---|---|---|
| ASO-1 | Search words (§3), check of the name | orchestrator + user | M2 | List per language, approved |
| ASO-2 | Icon that is also clear at a small size | design | M2 | Approved together with the mockups |
| ASO-3 | Recipe links open in the app (W1) | frontend, mobile | M4 | A recipe link opens the app; without the app the website |
| ASO-4 | Store texts bg, en, fi (§4) | orchestrator, user approves | M9 | Within the limits, all rules of §2 checked |
| ASO-5 | Screenshots and banner (§5), taken from the real app by a Maestro flow | mobile, design | M9 | Eight per language, repeatable with one command |
| ASO-6 | Rating window (§7) | mobile | M9 | Appears only at the right moments |
| ASO-7 | App page, install banner, store buttons, data (W2–W5) | frontend, qa-test | M9 | Built for both stores and switched off; switched on at the joint release (M12) |
| ASO-8 | App Store texts, pictures, Bulgarian custom page | orchestrator, design, user | M11 | As ASO-4 and ASO-5 |
| ASO-9 | Reviews of the numbers (§8) | user + orchestrator | After release | First report four weeks after release |

ASO-4 and ASO-5 replace the listing part of T5.6, T8.1 and T8.2 in the deployment plan.

**Not in this plan:** paid ads in the stores, and paid ASO tools. Both make sense only when the free sources show what works.

## 10. Sources

Read on 2026-12-30.
- Google Play: [metadata policy](https://support.google.com/googleplay/android-developer/answer/9898842), [listing best practices](https://support.google.com/googleplay/android-developer/answer/13393723), [how apps are ranked](https://support.google.com/googleplay/android-developer/answer/9958766), [picture sizes](https://support.google.com/googleplay/android-developer/answer/9866151), [custom listings](https://support.google.com/googleplay/android-developer/answer/9867158), [A/B tests](https://support.google.com/googleplay/android-developer/answer/12053285), [languages](https://support.google.com/googleplay/android-developer/answer/9844778), [search terms and campaigns](https://support.google.com/googleplay/android-developer/answer/9859173), [crash limits](https://support.google.com/googleplay/android-developer/answer/9844486), [rating window](https://developer.android.com/guide/playcore/in-app-review)
- Apple: [search](https://developer.apple.com/app-store/search/), [product page](https://developer.apple.com/app-store/product-page/), [languages per country](https://developer.apple.com/help/app-store-connect/reference/app-information/app-store-localizations/), [screenshots](https://developer.apple.com/help/app-store-connect/reference/app-information/screenshot-specifications/), [custom pages](https://developer.apple.com/app-store/custom-product-pages/), [ratings](https://developer.apple.com/app-store/ratings-and-reviews/), [review guidelines 2.3](https://developer.apple.com/app-store/review/guidelines/), [banner](https://developer.apple.com/documentation/webkit/promoting-apps-with-smart-app-banners)
- Google Search: [banners and pop-ups](https://developers.google.com/search/docs/appearance/avoid-intrusive-interstitials), [app markup](https://developers.google.com/search/docs/appearance/structured-data/software-app), [ratings from other sites](https://developers.google.com/search/docs/appearance/structured-data/review-snippet), [App Links](https://developer.android.com/training/app-links/about)
