---
# ── PLACEMENT ─────────────────────────────────────────────────────────────
# URL:          /en/blog/fridge-photo-privacy
# Wave:         Wave 1 (can go live before launch; builds trust ahead of the beta)
# Role:         Trust article. Supports /snap-my-fridge and the privacy policy.
# Linked from:  SnapMyFridge first-use notice "Before your first photo" (next to "Read our
#               privacy policy") · /snap-my-fridge landing FAQ · Privacy page (SnapMyFridge
#               section, "In plain words") · B1 · B2 · footer (optional)
# EDITOR NOTES: 1. LEGAL REVIEW REQUIRED before publishing. Must match the final privacy policy
#                  (legal.privacy.* is still a draft) and docs/snapmyfridge-gdpr-review.md.
#               2. Open decision 4 in snapmyfridge-plan.md (EU in-region routing): update the
#                  "Where it goes" section if that changes.
# ──────────────────────────────────────────────────────────────────────────
draft: true
id: fridge-photo-privacy
title: "Your fridge photo and your privacy: what happens to the image"
seoTitle: "SnapMyFridge Photo Privacy Explained | FridgeFork"
description: "Where your SnapMyFridge photo goes, what is kept and for how long, and what never leaves your phone. A plain-language guide to privacy when you scan your food."
date: 2026-12-01 # TODO: set on publish
updated: 2026-12-01
author: fridgefork-team
image: /images/blog/fridge-photo-privacy.webp
imageAlt: "A phone on a kitchen table showing a list of groceries, with the groceries beside it"
tags: [snapmyfridge]
features: [snapmyfridge]
pillar: false
takeaways:
  - "FridgeFork doesn't keep your photo. It is analysed and then discarded."
  - "Location and camera details are removed before the photo is sent."
  - "Only the list of products found is saved, and it's deleted after 90 days."
  - "Nothing is added to your fridge until you confirm it."
faq:
  - q: "Does FridgeFork store my fridge photos?"
    a: "No. The photo is sent for analysis and not kept by FridgeFork. Only the list of products found is saved in your scan history."
  - q: "Is my photo used to train AI?"
    a: "FridgeFork only uses AI providers that do not keep the photo or train on it."
  - q: "Can I delete my scan history?"
    a: "Yes. Scans are deleted automatically after 90 days, and you can delete any scan sooner. Deleting a scan doesn't change your fridge."
recipes: []
cta:
  feature: snapmyfridge
  label: "Read about SnapMyFridge"
  href: /en/snap-my-fridge
---

A photo of your food feels harmless, but it's still a photo from inside your home. Here's exactly what happens to it when you use SnapMyFridge, in plain words.

## Before you take the first photo

The first time you use SnapMyFridge, you'll see a short notice explaining what's sent and where, and you'll be asked to accept it before continuing. It also asks you to photograph **only food**: no people, documents, medicine or anything else personal.

## What happens to the photo

1. **Before the photo goes anywhere for analysis**, location and camera details (the hidden information phones add to photos) are removed, and large photos are made smaller.
2. **The photo is sent** over an encrypted connection to OpenRouter, an AI service in the United States, which passes it to an AI model provider so it can name the food it sees. FridgeFork only uses providers that do not keep the photo or train on it.
3. **The AI returns a list** of the food it sees, with how confident it is about each item.
4. **The photo is discarded.** FridgeFork does not store, log or cache it.

## What is kept, and for how long

Only the **list of products found** is saved in your *SnapMyFridge history*, along with what you kept and what you skipped. It's there so you can see your recent scans.

- History is **deleted after 90 days**.
- You can **delete any scan** sooner. Deleting a scan doesn't change your fridge.
- If you delete your account, your scan history is deleted with it.

## What the AI can and can't do

- It can **suggest** products. It can't add anything to your fridge: nothing is added until you press the button.
- It never supplies amounts, weights, brands or expiry dates. Those are yours to fill in, if you want to.
- It can't remove anything from your fridge. A scan can only add products you confirm.
- It has no access to the rest of your account, and text that happens to appear in a photo can't make it do anything.

## Your choices

- You never have to use SnapMyFridge. Typing your products works just as well.
- You decide what's in the shot.
- You can review your history and delete it at any time.

For the full legal detail, including your rights under the GDPR, read our [privacy policy](/en/privacy).

[Read about SnapMyFridge](/en/snap-my-fridge)

Want better results from each photo? See [how to take a fridge photo the AI reads correctly](/en/blog/fridge-photo-tips).
