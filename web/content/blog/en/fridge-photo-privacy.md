---
# ── PLACEMENT ─────────────────────────────────────────────────────────────
# URL:          /en/blog/fridge-photo-privacy
# Wave:         Wave 1 (can go live before launch; builds trust ahead of the beta)
# Role:         Trust article. Supports /snap-my-fridge and the privacy policy.
# Linked from:  SnapMyFridge first-use notice "Before your first photo" (next to "Read our
#               privacy policy") · SnapMyFridge history "Photos are never kept" box ·
#               /snap-my-fridge landing FAQ · Privacy page (SnapMyFridge section, "In plain
#               words") · B1 · B2 · footer (optional)
# Hub link:     /en/recipes/course/side (in the body)
# Checked:      2026-11-22, line by line, against the privacy notice in en.json
#               (legal.privacy.sections.data / purposes / processors / transfers / retention /
#               rights) and snap.privacy.*, snap.history.*. Blocker B3 cleared by the owner.
#               If the notice changes (version bump in LegalDocuments.History), re-check this
#               article. The notice page still shows legal.draftBanner: see REVIEW.md.
# ──────────────────────────────────────────────────────────────────────────
draft: false
id: fridge-photo-privacy
title: "Your fridge photo and your privacy: what happens to the image"
seoTitle: "SnapMyFridge Photo Privacy Explained | FridgeFork"
description: "Where your SnapMyFridge photo goes, what is kept and for how long, and what is never stored. A plain-language guide to your privacy when you scan your food."
date: 2026-11-26
updated: 2026-11-26
author: fridgefork-team
image: /images/blog/fridge-photo-privacy.webp
ogImage: /images/blog/fridge-photo-privacy-og.jpg
imageAlt: "A wooden kitchen table seen from above with plates of pastries, pineapple, grapes and spinach, and apples at the edge"
tags: [snapmyfridge]
features: [snapmyfridge]
pillar: false
takeaways:
  - "FridgeFork doesn't keep your photo. It is analysed and not stored."
  - "Location and camera details are removed before the photo is sent."
  - "Only the scan result is saved in your history, and it's deleted after 90 days."
  - "Nothing is added to your fridge until you confirm it."
faq:
  - q: "Does FridgeFork store my fridge photos?"
    a: "No. The photo is sent for analysis and not stored by FridgeFork. Only the result is kept in your SnapMyFridge history: the products found, what you confirmed or changed, and technical details such as the time and the AI model used."
  - q: "Is my photo used to train AI?"
    a: "For photos, FridgeFork only uses AI providers that do not keep them or train on them."
  - q: "Can I delete my scan history?"
    a: "Yes. Scans are deleted automatically after 90 days, and you can delete any scan sooner. Deleting a scan doesn't change your fridge. Deleting your account deletes your scan history too."
  - q: "Where is my photo processed?"
    a: "By OpenRouter, an AI service in the United States, and the AI model provider it passes the photo to. For transfers outside the EEA, FridgeFork relies on an adequacy decision or Standard Contractual Clauses."
recipes:
  - herbed-chickpeas
  - buttered-cabbage
cta:
  feature: snapmyfridge
  label: "Read about SnapMyFridge"
  href: /en/snap-my-fridge
---

A photo of your food feels harmless, but it's still a photo from inside your home. Here's exactly what happens to it when you use SnapMyFridge, in plain words. The full legal text is in our [privacy notice](/en/privacy); this article follows it point by point.

## Before you take the first photo

The first time you open SnapMyFridge, you'll see a short notice called *Before your first photo*. It explains what's sent and where, links to the privacy notice, and asks you to press *I understand, continue* before you go on.

It also asks you to photograph **only food**: keep people, documents, medicine and anything else personal out of the shot.

## What happens to the photo

1. **On the way out**, location and camera details (the hidden information phones add to photos) are removed, and large photos are made smaller.
2. **The photo is sent** to OpenRouter, an AI service in the United States, which passes it to an AI model provider so it can name the food it sees. For photos, FridgeFork only uses providers that do not keep them or train on them.
3. **The AI returns a list** of the food it sees, with how confident it is about each item.
4. **The photo is not stored.** FridgeFork doesn't keep it after the analysis.

FridgeFork never sends your email address, phone number or password to an AI provider.

## What is kept, and for how long

The result of each scan is saved in your *SnapMyFridge history*:

- the products found,
- what you confirmed, changed or skipped,
- technical details, such as the time of the scan and the AI model used.

That's all. The history is there so you can see your recent scans, and it follows three rules:

- It's **deleted after 90 days**.
- You can **delete any scan** sooner with *Delete scan*. Deleting a scan doesn't change your fridge.
- If you **delete your account**, your scan history is deleted with it.

## Why FridgeFork may process the photo, and where

- **Legal basis.** SnapMyFridge runs because you ask it to, as part of the service you signed up for: performance of a contract under the GDPR (Art. 6(1)(b)).
- **Outside the EEA.** OpenRouter and some AI model providers are in the United States. For transfers like this, FridgeFork relies on an adequacy decision or on Standard Contractual Clauses, together with other safeguards.
- **No selling.** FridgeFork does not sell your personal data.

## What the AI can and can't do

- It can **suggest** products. It can't add anything to your fridge: nothing is added until you press the button that reads, for example, *Add 5 products to my fridge*.
- It never supplies amounts, weights, brands or expiry dates. Those are yours to fill in, if you want to.
- It can't remove anything from your fridge. A scan only adds the products you confirm.
- It has no access to the rest of your account. Any text that appears in a photo is treated as part of the picture, not as an instruction.

## Your choices and your rights

- You never have to use SnapMyFridge. Typing your products works just as well.
- You decide what's in the shot.
- You can review your history at any time and delete scans.
- Under the GDPR you can ask to access, correct or erase your data, receive it in a portable format, object to some processing, and complain to the supervisory authority, the Office of the Data Protection Ombudsman in Finland. The [privacy notice](/en/privacy) explains how.

[Read about SnapMyFridge](/en/snap-my-fridge)

Once your products are in, the fun part starts: even a fridge of basics turns into a meal, like the herbed chickpeas or buttered cabbage below, or anything from our [side dishes](/en/recipes/course/side).

Want better results from each photo? See [how to take a fridge photo the AI reads correctly](/en/blog/fridge-photo-tips), or read how we tested the AI in [we tested AI models on 240 food photos](/en/blog/ai-food-photo-test).
