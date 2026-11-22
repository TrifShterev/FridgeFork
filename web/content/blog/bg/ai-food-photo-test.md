---
# ── PLACEMENT ─────────────────────────────────────────────────────────────
# URL:          /en/blog/ai-food-photo-test
# Wave:         Wave 2 (at launch / SnapMyFridge public)
# Role:         Original-data article. Supports the /snap-my-fridge landing page; must NOT target
#               "fridge scanner app" (the landing page owns that search).
# Linked from:  /snap-my-fridge landing ("How accurate is it?" section) · B2 · B3 · Pro page
#               row "SnapMyFridge photos" (info link) · llms.txt
# EDITOR NOTES: 1. All numbers come from the S0 benchmark in docs/snapmyfridge-plan.md
#                  (12 Nov 2026). Re-run on the 30–50 real open-fridge photos collected for the
#                  beta and update this article before publishing.
#               2. Approve naming the models publicly. Costs are deliberately left out.
#               3. Photos in the dataset are personal data: no dataset photos in this article.
# ──────────────────────────────────────────────────────────────────────────
draft: true
id: ai-food-photo-test
title: "We tested 4 AI models on 240 food photos. Here's what they get right and wrong"
seoTitle: "We Tested AI on 240 Food Photos | FridgeFork"
description: "How well can AI recognise food in a photo? We tested four models on 240 photos before building SnapMyFridge. What worked, what failed and what it changed."
date: 2026-12-15 # TODO: set on publish
updated: 2026-12-15
author: fridgefork-team
image: /images/blog/ai-food-photo-test.webp
imageAlt: "Groceries laid out on a kitchen table, photographed from above, with soft daylight"
tags: [snapmyfridge]
features: [snapmyfridge]
pillar: false
takeaways:
  - "On food laid out on a table, the best model was right 96% of the time when it was confident."
  - "Photos of shops and markets went badly for every model, so SnapMyFridge isn't built for them."
  - "We didn't have enough open-fridge photos to make a claim, so we're collecting more."
  - "That's why the app asks you to check every item, and never guesses amounts or dates."
faq:
  - q: "How accurate is AI at recognising food in photos?"
    a: "In our test, the best model was right 96% of the time on items it was confident about, for food laid out on a table. Accuracy dropped for crowded scenes like shop shelves."
  - q: "Does SnapMyFridge add food automatically?"
    a: "No. It suggests a list, ticks only the items it's confident about, and nothing reaches your fridge until you confirm."
recipes: []
cta:
  feature: snapmyfridge
  label: "See how SnapMyFridge works"
  href: /en/snap-my-fridge
---

Before we built SnapMyFridge, we wanted to know a simple thing: can an AI model look at a photo of your food and tell you what's there, reliably enough to be useful? So we tested four models on 240 food photos. Here's what we found, including the parts that didn't go well.

## How we tested

- **240 photos** of food in different settings: groceries laid out on a home table, packaged products, the inside of fridges, and shop and market shelves. The set also included some photos with no food at all.
- **382 food items** labelled as the expected answer.
- **Four models**, each asked to list the food it could see and how confident it was.

One honest caveat: the expected answers were themselves labelled by an AI model, not checked one by one by a person. Treat the numbers as a strong indication, not a lab result.

We measured two things. **Precision**: when the model names an item, how often is it right? **Recall**: of the items actually in the photo, how many did it find?

## The results

For the scene SnapMyFridge is designed for, food laid out on a home table:

| Model | Right when confident | Items found | Overall score (F1) | Slowest 5% of answers |
|---|---|---|---|---|
| Gemini 3.5 Flash-Lite | 96% | 94% | 0.82 | 7.1 s |
| Gemma 4 31B | 91% | 94% | 0.79 | 11.2 s |
| GPT-6 Luna Pro | 93% | 92% | 0.73 | 8.8 s |
| Gemma 4 26B | 90% | 91% | 0.73 | 8.2 s |

Two further models didn't make the table: they either answered "no food" or ran out of room before giving any answer.

For **packaged products**, the leading models found 97% of the items, and were right about 89–91% of the time.

## What went wrong

**Shops and markets.** On photos of shelves and market stalls, every model was right only about 46% of the time. Part of that is how we labelled them (only a sample of each shelf was listed), but it's also simply a hard scene. SnapMyFridge isn't built for shopping photos.

**Open fridges.** We only had five genuine photos of open home fridges. That's not enough to say anything reliable, so we're collecting real fridge photos before the beta opens. Until we have those numbers, we recommend taking the food out and laying it on a table.

**A bug that hid correct answers.** One model sometimes listed the right food and, in the same answer, said the photo had no food in it. Our checks believed the second part and threw away the list. We fixed it: a non-empty list of items now always wins.

**Brands.** Telling a brand name from a product word ("Arla" vs "milk") turned out to be unreliable, so we don't try. SnapMyFridge matches what it sees to products in our catalogue and shows you the catalogue name.

## What it changed in the app

The test shaped SnapMyFridge more than any design meeting:

- **Confidence decides what's ticked.** Only items the model is confident about *and* that clearly match a catalogue product are ticked for you. Everything else sits under "Check these", unticked, with the reason shown.
- **You confirm everything.** Nothing reaches your fridge until you press the button.
- **No guessing amounts or dates.** The AI never supplies weights, package sizes or expiry dates. At most it suggests a count, like "3 pieces?", and only you can accept it.
- **Clear photo tips.** Lay the food out, keep labels visible, use good light. Here's the full list: [how to take a fridge photo the AI reads correctly](/en/blog/fridge-photo-tips).

We chose Gemini 3.5 Flash-Lite as the main model, with Gemma 4 31B as a backup if it isn't available.

[See how SnapMyFridge works](/en/snap-my-fridge)

Wondering what happens to your photo? Read [your fridge photo and your privacy](/en/blog/fridge-photo-privacy).
