---
# ── PLACEMENT ─────────────────────────────────────────────────────────────
# URL:          /en/blog/ai-food-photo-test
# Wave:         Wave 2 (at launch / SnapMyFridge public)
# Role:         Original-data article. Supports the /snap-my-fridge landing page; must NOT target
#               "fridge scanner app" (the landing page owns that search).
# Linked from:  /snap-my-fridge landing ("How accurate is it?" section) · B2 · B3 · Pro page
#               row "SnapMyFridge photos" (info link) · llms.txt
# Hub link:     /en/recipes/cuisine/greek (in the body)
# EDITOR NOTES: 1. Numbers: docs/snapmyfridge-plan.md, "S0 benchmark result (12 Nov 2026)" and
#                  "Real-photo benchmark (13 Nov 2026)". Owner decision 2026-11-21: the benchmark
#                  is done, publish the results, leave costs out (no cost figure anywhere here).
#               2. Model names are published (owner: "fill in its results"). Confirm in REVIEW.md.
#               3. Photos in the dataset are personal data: no dataset photos in this article.
#               4. Pinned models checked in AiOptions.cs: VisionModel google/gemini-3.5-flash-lite,
#                  VisionFallbackModel google/gemma-4-31b-it.
# ──────────────────────────────────────────────────────────────────────────
draft: false
id: ai-food-photo-test
title: "We tested 6 AI models on 240 food photos. Here's what they get right and wrong"
seoTitle: "We Tested 6 AI Models on 240 Food Photos | FridgeFork"
description: "How well can AI recognise food in a photo? We tested six models on 240 photos before building SnapMyFridge. What worked, what failed, and what it changed."
date: 2026-11-26
updated: 2026-11-26
author: fridgefork-team
image: /images/blog/ai-food-photo-test.webp
ogImage: /images/blog/ai-food-photo-test-og.jpg
imageAlt: "Sliced cucumber, radishes, kohlrabi, cheese, avocado and broccoli laid out on a tray on a dark wooden table, seen from above"
tags: [snapmyfridge]
features: [snapmyfridge]
pillar: false
takeaways:
  - "On food laid out on a table, the best model was right 96% of the time when it was confident."
  - "Shop and market shelves went badly for every model, so SnapMyFridge isn't built for them."
  - "Open-fridge photos are still too few in our tests to make a claim."
  - "That's why the app asks you to check every item, and never guesses amounts or dates."
faq:
  - q: "How accurate is AI at recognising food in photos?"
    a: "In our test, the best model was right 96% of the time on items it was confident about, for food laid out on a table, and found 94% of the items. Accuracy dropped for crowded scenes like shop shelves."
  - q: "Which AI model does SnapMyFridge use?"
    a: "Gemini 3.5 Flash-Lite, which scored best in our test. If it isn't available, SnapMyFridge falls back to Gemma 4 31B."
  - q: "Does SnapMyFridge add food automatically?"
    a: "No. It suggests a list, ticks only the items it's confident about, and nothing reaches your fridge until you confirm."
recipes:
  - new-and-improved-greek-salad
  - shakshuka-with-red-peppers-and-cumin
cta:
  feature: snapmyfridge
  label: "See how SnapMyFridge works"
  href: /en/snap-my-fridge
---

Before we built SnapMyFridge, we wanted to know a simple thing: can an AI model look at a photo of your food and tell you what's there, reliably enough to be useful? So we tested six models on 240 food photos, then ran the two best on a second set of real phone photos. Here's what we found, including the parts that didn't go well.

## How we tested

- **240 photos** of food in different settings: groceries laid out on a home table, packaged products, the inside of fridges, and shop and market shelves. The set also included photos with no food at all.
- **382 food items** labelled as the expected answer.
- **Six models**, each asked to list the food it could see and how confident it was, in the same strict answer format the app uses.

One honest caveat: the expected answers were themselves labelled by an AI model, not checked one by one by a person. Treat the numbers as a strong indication, not a lab result.

We measured two things. **Precision**: when the model names an item, how often is it right? **Recall**: of the items actually in the photo, how many did it find? The F1 score combines the two into one number between 0 and 1.

## The results

For the scene SnapMyFridge is designed for, food laid out on a home table:

| Model | Right when confident | Items found | Overall score (F1) | Slowest 5% of answers |
|---|---|---|---|---|
| Gemini 3.5 Flash-Lite | 96% | 94% | 0.82 | 7.1 s |
| Gemma 4 31B | 91% | 94% | 0.79 | 11.2 s |
| Gemma 4 26B | 90% | 91% | 0.73 | 8.2 s |
| GPT-6 Luna Pro | 93% | 92% | 0.73 | 8.8 s |

The overall score covers all 240 photos, so it is lower than the table-only columns: the shop and market photos pull it down (more on that below).

Two further models, from the Qwen family, didn't make the table. With their reasoning mode off they answered "no food" for almost every photo; with it on, they ran out of room before giving any answer.

For **packaged products**, the two leading models found 97% of the items, and were right about 89–91% of the time.

## A second test on real phone photos

A day later we ran the two best models on 44 real phone photos, the kind people actually take. Most of them turned out to be outside what SnapMyFridge is for: restaurant plates and buffets, shop chillers and shelves, and a dozen photos with no food at all. Only a handful showed a home fridge, a cold room or food on a table.

- Gemini 3.5 Flash-Lite kept its lead: an overall score of 0.79 against 0.66 for Gemma 4 31B, and every answer in the correct format.
- On the few fridge and cold-room photos, Gemini found all 15 labelled items. Four photos are far too few to call that a result, so we don't.
- On the photos with no food, it invented an item about once in every six photos.

## What went wrong

**Shops and markets.** On photos of shelves and market stalls, every model was right only about 46% of the time. Part of that is how we labelled them (only a sample of each shelf was listed), but it's also simply a hard scene. SnapMyFridge isn't built for shopping photos.

**Open fridges.** Across both tests we still have only a few genuine photos of open home fridges. That's not enough to say anything reliable, so we keep collecting them. Until we have those numbers, we recommend taking the food out and laying it on a table.

**Photos with no food.** In the first test, most "invented" items came from photos of a toy kitchen that we had labelled as having no food. Without those, the models almost never made something up.

**A bug that hid correct answers.** One model sometimes listed the right food and, in the same answer, said the photo had no food in it. Our checks believed the second part and threw away the list. We fixed it: a non-empty list of items now always wins.

**Brands.** Telling a brand name from a product word ("Arla" vs "milk") turned out to be unreliable, so we don't try. SnapMyFridge matches what it sees to products in our catalogue and shows you the catalogue name.

## What it changed in the app

The test shaped SnapMyFridge more than any design meeting:

- **The best model leads.** We chose Gemini 3.5 Flash-Lite as the main model, with Gemma 4 31B as the backup if it isn't available.
- **Confidence decides what's ticked.** Only items the model is confident about *and* that clearly match a catalogue product go under *Ready to add*, ticked. Everything else sits under *Check these*, unticked, with the reason shown.
- **You confirm everything.** Nothing reaches your fridge until you press the button.
- **No guessing amounts or dates.** The AI never supplies weights, package sizes or expiry dates. At most it suggests a count, like "3 pieces?", and only you can accept it.
- **Clear photo tips.** Lay the food out, keep labels visible, use good light. Here's the full list: [how to take a fridge photo the AI reads correctly](/en/blog/fridge-photo-tips).

[See how SnapMyFridge works](/en/snap-my-fridge)

The photo on this page is the kind of layout that scored best: everything flat, nothing stacked. A spread like that is halfway to a Greek salad or a shakshuka (recipes below), or anything from our [Greek recipes](/en/recipes/cuisine/greek).

Wondering what happens to your photo? Read [your fridge photo and your privacy](/en/blog/fridge-photo-privacy).
