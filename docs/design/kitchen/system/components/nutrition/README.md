# Nutrition (NutritionBadge and NutritionPanel)

Energy and nutrient values for a recipe. Plain text only, kcal and g in every language.

**NutritionBadge** is a small pill in the meta line of a recipe card ("420 kcal", after the time), under the title on a Spin ticket and as a "≈ 1,250 kcal per person" line on a menu ticket.
- `peach` ground, `peach-ink` text, `radius-pill`, `text-small` bold.
- Medium (estimated) values get a "≈" prefix (read as "approximately"), a dashed edge and an "Estimated" title. The status is never told by colour alone.
- Hidden for Low, Unavailable and when the API sends no value (the `nutrition` switch off). It takes no space then.

**NutritionPanel** is a `<section>` with an `h2`, next to the ingredients on the recipe page. Card style as the ingredients card: `surface-card`, `line` border, `radius-xl`, `shadow-card`, 20px padding.
- Headline: kcal in `display-m`, "≈" for Medium and Low, with its scope ("per serving").
- Scope switch: a radio group of pills, selected = `selected-bg` with a `selected-border`. "Per 100 g" is disabled, with a hint, when the recipe has no final weight.
- Status notes: "Estimated", "Partial calculation", "Doesn't include: ...", "Optional ingredients are not included." in `ink-muted`, `text-small`.
- Breakdown: a six-row table (real `th`) and a macro-share bar (protein berry, carbohydrate gold, fat mint-ink; 4/4/9 kcal per g). Open on desktop, collapsed on mobile.
- "How we calculate": a disclosure with the method, the disclaimer and the credits of the sources used only.
- Numbers use the locale (decimal comma in bg and fi). "< 0.5 g" under half a gram, "—" for no value.
