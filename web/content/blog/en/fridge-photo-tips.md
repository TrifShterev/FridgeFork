---
# ── PLACEMENT ─────────────────────────────────────────────────────────────
# URL:          /en/blog/fridge-photo-tips
# Wave:         Wave 2 (needs screenshots of the live app)
# Role:         How-to / help article. Supports /snap-my-fridge.
# Linked from:  SnapMyFridge "Photo tips" panel ("Read the full guide") · SnapMyFridge messages
#               "We couldn't find any food in that photo", "The last photo was blurry / too
#               dark", "Some products in the last photo were partly hidden" · /snap-my-fridge
#               landing · B1 · B3
# Hub link:     /en/recipes/cuisine/french (in the body)
# Checked:      2026-11-22 against en.json (snap.drop.*, snap.tips.*, snap.quality.*, snap.review.*,
#               snap.repeated, snap.errors.unavailable, snap.history.*), paths.ts (/fridge/snap,
#               /fridge/scans) and Capabilities.cs (Pro: a daily number, Premium: no limit).
# B2 SCREENSHOTS (qa-test takes them with Cypress at QA-1, frontend places them; staged food only,
#               no people, no personal items). Put each one where its marker says; the body
#               itself must stay plain Markdown, so frontend adds them as Markdown images.
#   <!-- SCREENSHOT 1: /en/fridge/snap, desktop 1280: the drop zone ("Drag a photo here",
#        "Take a photo", "Choose a photo") with the "Photo tips" panel open. Goes after the
#        intro, before "1. Take the food out". -->
#   <!-- SCREENSHOT 2: review step "Check what we found": one "Check these" item expanded with
#        "Why check this: confidence medium. The item was partly hidden." and "It could also be".
#        Goes in "Checking the list", after the bullet list. -->
#   <!-- SCREENSHOT 3: one "Ready to add" item showing the "3 pieces?" count suggestion and the
#        "Best before (optional)" field. Goes after the paragraph about amounts and dates. -->
#   <!-- SCREENSHOT 4 (optional): /en/fridge/scans "SnapMyFridge history" with one scan
#        expanded. Goes in "Good to know". -->
# ──────────────────────────────────────────────────────────────────────────
draft: false
id: fridge-photo-tips
title: "How to take a fridge photo the AI reads correctly"
seoTitle: "How to Take a Food Photo AI Can Read: 7 Tips | FridgeFork"
description: "Seven tips for a SnapMyFridge photo that gets your food right the first time: light, layout and labels, plus what to do when the app can't read a photo."
date: 2026-11-26
updated: 2026-11-26
author: fridgefork-team
image: /images/blog/fridge-photo-tips.webp
ogImage: /images/blog/fridge-photo-tips-og.jpg
imageAlt: "Lemons, white beans, garlic, a garlic press, olive oil and pepper laid out on a striped wooden board in daylight, seen from above"
tags: [snapmyfridge]
features: [snapmyfridge]
pillar: false
takeaways:
  - "Take the food out and lay it on a table: it beats a photo of the open fridge."
  - "Good light, no stacking, labels facing the camera."
  - "Look through 'Check these' before you confirm."
  - "Sending the same photo again doesn't use up another photo from your limit."
faq:
  - q: "Can I photograph the inside of my fridge?"
    a: "You can, but food at the back and behind other food gets missed. For the best result, take products out and lay them on a table or another wide, flat surface."
  - q: "Why are some items unticked?"
    a: "SnapMyFridge only ticks items it is confident about and that clearly match a product. The others are listed under 'Check these' for you to confirm or change."
  - q: "Which photo formats work?"
    a: "JPEG, PNG and WebP. Large photos are made smaller before they are sent."
  - q: "Does a failed scan count towards my photos?"
    a: "No. If the photo can't be analysed, it doesn't count towards your limit, and sending the same photo again shows the earlier result without using another photo."
recipes:
  - ratatouille
  - new-and-improved-greek-salad
cta:
  feature: snapmyfridge
  label: "Try SnapMyFridge"
  href: /en/fridge/snap
---

SnapMyFridge turns one photo into a list of the food you have. How good that list is depends mostly on the photo. These seven tips get it right the first time.

To start, open *My fridge* and press *Snap my fridge*. Then drag a photo onto the page, or use *Take a photo* or *Choose a photo*.

![The SnapMyFridge page with the "Tips for a good photo" panel open above the drop zone and the "Take a photo" and "Choose a photo" buttons](/images/blog/fridge-photo-tips/en/drop-zone-with-tips.webp)

## 1. Take the food out

A photo of the open fridge hides a lot: the yoghurt behind the milk, the cheese in the drawer. For the best result, take the products out and lay them on a table or another wide, flat surface. It takes a minute and catches far more.

(Curious why? We tested AI models on 240 food photos, and the scene where they did best was food laid out on a table. [Read the results](/en/blog/ai-food-photo-test).)

## 2. Use good light

Daylight or a bright kitchen light. If the app says *The last photo was too dark*, turn on another light or move closer to a window.

## 3. Don't stack or overlap

Every product should be fully visible. If the app says *Some products in the last photo were partly hidden*, spread them out and try again.

## 4. Labels up

Turn packs so the label faces the camera. A readable label is one of the things that makes the app confident about an item.

## 5. Hold still

A blurry photo is the most common reason for missed items. Rest your elbows on the table, or take the photo from directly above.

## 6. Only food in the shot

Keep people, documents, medicine and anything personal out of the picture. SnapMyFridge only needs your food, and so does the photo.

## 7. One group at a time

If you have a lot of food, take two or three photos rather than one crowded one.

## Checking the list

After a few seconds you'll see *Check what we found*, in groups:

- **Ready to add**: items the app is confident about. They're ticked.
- **Check these**: items it's less sure about. They're unticked, and *Why check this* tells you the reason, such as "The item was partly hidden" or "Only the packaging was visible". You can also pick from *It could also be…*.
- **Not in the catalogue**: search for the right product, or skip it.
- **Did we miss something?** Add any product the photo didn't catch.

![The review step "Check what we found" with two items under "Check this", each showing "Why check this: confidence medium"](/images/blog/fridge-photo-tips/en/check-these-row.webp)

Products you already have are marked *Already in your fridge*. *Amount (optional)* and *Best before (optional)* are yours to fill in: the app never guesses them. For countable items it may suggest a number, like "6 pieces?", which you can tap to accept.

![A "Ready to add" item, Egg, ticked, with the empty "Amount (optional)" and "Best before (optional)" fields and a "6 pieces?" suggestion](/images/blog/fridge-photo-tips/en/ready-to-add-row.webp)

Nothing is added until you press the button at the bottom, for example *Add 5 products to my fridge*. If you keep more than one fridge, the review shows which one you're adding to.

## Good to know

- **Formats**: JPEG, PNG or WebP. Large photos are made smaller before they're sent.
- **Same photo twice?** You'll get the earlier result, and it doesn't use another photo from your limit.
- **A scan that fails** doesn't count towards your limit either.
- **Photo limits**: SnapMyFridge is part of Pro, with a set number of photos every 24 hours, and Premium, with no limit. See [the plans](/en/pro) for the current numbers. While SnapMyFridge is in beta, it may not be open on every account yet.
- **History**: your recent scans are listed under *SnapMyFridge history* for 90 days. The photos themselves are never stored. ([What happens to your photo](/en/blog/fridge-photo-privacy).)

![The "SnapMyFridge history" page with one scan opened, listing five products found and which of them were added](/images/blog/fridge-photo-tips/en/scan-history.webp)

[Try SnapMyFridge](/en/fridge/snap)

Got a table full of vegetables after the scan? A ratatouille or a big Greek salad (recipes below) uses most of them, and our [French recipes](/en/recipes/cuisine/french) have plenty more.
