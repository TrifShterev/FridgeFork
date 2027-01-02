# SnapMyFridge — GDPR check of the privacy wording

Date: 13 Nov 2026. Reviewer: Claude (AI), for the product owner. **This is a structured compliance check, not legal advice.** The Privacy Notice still carries the "Draft – needs legal review before launch" banner, and a lawyer should sign off before public launch.

**Update 2026-11-19:** the Privacy Notice now names the controller: Shterev TD (Business ID 2757634-1), registered in Finland. It still has no postal address. The Terms say Finnish law. A "company accounts" section was added to both documents: a CompanyAdmin can see and edit a member's fridges, see the member's menus and meal plan, and add to the member's shopping list. Each such action is logged, and the data export includes the organization. The legal version is now `2026-11-19`.

## Sources

- Regulation (EU) 2016/679 (GDPR): https://eur-lex.europa.eu/eli/reg/2016/679/oj/eng
- Thales white paper *Addressing key provisions of the GDPR* (Jan 2022), `addressing-key-provisions-of-gdpr-wp.pdf`. It covers security of processing (Art. 32), breach notification (Art. 33–34) and erasure (Art. 17). It does not cover what users must be told (Art. 12–14), so those findings rest on the Regulation itself.
- Status of the amendments ("Digital Omnibus"): as of November 2026 the GDPR changes are not law. The Council agreed its mandate on 21 Oct 2026, the Parliament has no position yet, and entry into force is not expected before 2027. The current GDPR applies unchanged.

## What was checked

- The first-use notice `snap.privacy.*` (`SnapPrivacyNotice`), in en/bg/fi.
- The Privacy Notice `legal.privacy.*`.
- The behaviour behind both:
  - `OpenRouterRequestBuilder`: `data_collection: "deny"` is set for the vision task.
  - The image re-encode in `SkiaImageProcessor` strips EXIF and GPS data.
  - The scan-history retention worker deletes scans after 90 days.
  - `FridgeScans` cascade on user delete.
  - The account endpoints: there is no account-delete or export endpoint.

## Verdict

The design is sound on the points the GDPR cares most about:
- Data minimisation (Art. 5(1)(c), 25): the photo is never stored, EXIF/GPS data is removed, and only product labels are kept.
- Storage limitation (Art. 5(1)(e)): history is kept 90 days.
- No consent trap: the basis is the contract, and the notice is an acknowledgement, not a consent.

The **wording** has gaps:
- The Privacy Notice does not mention SnapMyFridge at all. Art. 13 requires the purpose, legal basis, recipients, transfers and retention to be stated before collection.
- The first-use notice omits the third-country transfer and the retention period.

App-wide, the notice promises account deletion that does not exist yet.

## Findings

| # | Severity | GDPR | Finding | Fix | Owner |
|---|---|---|---|---|---|
| 1 | High | Art. 13(1)(c), (e); 13(2)(a) | The Privacy Notice has no SnapMyFridge processing: photo, purpose, basis, recipients, retention | Add SnapMyFridge to *Data*, *Purposes*, *Processors*, *Transfers*, *Retention* (wording below) | frontend |
| 2 | High | Art. 13(1)(f), 44–46 | The first-use notice does not say the photo leaves the EEA. OpenRouter is a US company, and the model hosts vary | Name the US transfer in `snap.privacy.sent` and in *Transfers* | frontend |
| 3 | High | Art. 17, 20; 12(2) | No account deletion or data export exists, but the notice says data "is deleted when you delete your account". Scan history is covered by the cascade only once deletion exists | Build "delete my account" and "export my data" (planned Phase 3 GDPR work). Until then, handle requests by email within one month (Art. 12(3)) | application-api, domain-data |
| 4 | Medium | Art. 13(2)(a), 5(1)(e) | The first-use notice says history is saved but not for how long, or that it can be deleted | Add "deleted after 90 days; you can delete a scan sooner" | frontend |
| 5 | Medium | Art. 28, 44–46 | There is no record of a processor agreement (DPA) with OpenRouter, or of the transfer tool (DPF certification or SCCs). With `data_collection: "deny"` alone, the model host for the fallback can be any host that meets the filter | Accept OpenRouter's DPA. Record the transfer mechanism. Consider pinning the vision task to named hosts (`provider.only`) and `zdr: true` | product owner; ai-integration (pinning) |
| 6 | Medium | Art. 9, 5(1)(c) | Photos can capture special-category data incidentally (medicine → health) and other people | Already mitigated: the "avoid" line, model rule 6, nothing stored. Strengthen to "only photograph food" | frontend |
| 7 | Low | Art. 13(2)(b) | The notice acknowledgement is kept in local storage (`ff.snap.privacy.v1.<userId>`), but *Cookies and local storage* doesn't list it | Add it to the storage section. Bump the key to `v2` so every user sees the corrected notice | frontend |
| 8 | Low | Art. 35 | No DPIA screening is recorded. A full DPIA is likely not required (no profiling, no large-scale special categories, photo not stored), but the reasoning should be written down | Add a one-page screening to the records of processing (Art. 30) | product owner |
| 9 | Low | Art. 32–34 (Thales paper) | TLS in transit; Azure SQL encrypts at rest (TDE) by default; scan history holds labels only. There is no written breach procedure (72-hour notification to the authority, Art. 33) | Write a short breach runbook before launch | product owner |
| 10 | Info | Art. 5(1)(f), 32 | The real benchmark photos in `.local/vision-dataset/real pics/` are personal data | Keep them local and git-ignored. Delete them when the beta ends, or keep only with the people's consent | product owner |

Not applicable:
- Art. 22: the scan makes no decision with legal or similarly significant effect, and the user confirms every item.
- Art. 8: the service is 16+.

## Decision 2027-01-02: public texts do not name the AI service

The product owner wants to be able to change the AI service, so the Privacy Notice, the photo notice (`snap.privacy.sent`) and the blog article say "an AI service" instead of "OpenRouter".

- Art. 13(1)(e) allows categories of recipients. The **transfer to the United States stays in the Privacy Notice** (Art. 13(1)(f)): do not remove it while the service or a model host is there.
- The name stays in this internal review. A person who asks who received their data (Art. 15) must get the actual name (CJEU C-154/21).
- The processing did not change, so `LegalDocuments.CurrentVersion` stays. Raise it once, together with the sign-in provider wording (`docs/deployment-plan.md`, T4.7), before production opens.
- Changing to another service: check its processor agreement, its country and "does not keep or train on photos" first, because these texts promise that.

## Proposed wording (EN; bg and fi to match)

### First-use notice (`snap.privacy`)

- **sent:** "Your photo is sent to OpenRouter, an AI service in the United States, which passes it to an AI model provider so it can name the food it sees. We only use providers that do not keep the photo or train on it."
- **notKept:** "FridgeFork does not keep the photo, and location and camera details are removed before it is sent. Only the list of products found is saved in your scan history. It is deleted after 90 days, and you can delete a scan sooner."
- **avoid:** "Only photograph food. Keep people, documents, medicine and anything else personal out of the shot."
- `link` and `accept` stay. The acknowledgement key moves to `ff.snap.privacy.v2.`.

### Privacy Notice (`legal.privacy.sections`)

- **data**, new bullet: "SnapMyFridge (Pro and Premium): the photo you choose is analysed and not stored. We keep the result: the products found, what you confirmed or changed, and technical details (time, AI model used, cost)."
- **purposes**, new bullet: "To run SnapMyFridge when you use it: performance of a contract (Art. 6(1)(b))."
- **processors**, the OpenRouter bullet becomes: "OpenRouter and the AI model providers it routes requests to. Recipe and comment text, and the photos you send with SnapMyFridge, may be sent for translation, classification, web recipe search and food recognition. We never send your email, phone number or password. For photos we only use providers that do not keep them or train on them."
- **transfers**, append: "OpenRouter and some AI model providers are in the United States."
- **retention**, new bullet: "SnapMyFridge: photos are not stored. Scan history is kept for 90 days, or until you delete the scan or your account."
- **storage**, append: "We also remember on your device that you have read the SnapMyFridge notice."
- Update the notice version and date.
