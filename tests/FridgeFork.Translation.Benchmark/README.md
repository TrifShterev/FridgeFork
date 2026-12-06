# FridgeFork.Translation.Benchmark

A manual tool that measures how well a model translates recipes from Bulgarian to English and Finnish.
It belongs to AI Management (`docs/ai-model-management-plan.md`): run it before you assign a new model to the translation features.

**Warning: this tool makes real, paid OpenRouter calls.** One run sends `N` recipes to the model once per language
(`2 x N` translations) and, with `--judge`, `N` more calls to the judge model. Start with a small `--count`. It is never
built or run by `dotnet test`, the solution (`FridgeFork.sln`) or CI.

## What it does

1. Reads up to `--count` recipes from a database you name. Only recipes whose EN and FI translations are `Reviewed`
   are used, so the human-reviewed text is the reference. Nothing is committed: the recipes are read at run time.
2. Translates their Bulgarian text with the model you give, through the real `ITranslationService` (`AddAi`,
   `Ai:Provider=OpenRouter`, the key from the user-secrets of `src/FridgeFork.Api`). The model is set as the instant
   translation model and the fallback is switched off, so a failure stays a failure.
3. Reports, per language: `AiIngredientAccuracy` (against the reviewed ingredient names), number preservation,
   length ratio (translated / source characters) and the usage and cost. With `--judge <slug>` a second model also rates the
   naturalness of each Finnish text from 1 to 5. The judge is off by default.

## Run

```powershell
$env:FRIDGEFORK_TRANSLATION_BENCHMARK = "1"
$env:FRIDGEFORK_TRANSLATION_BENCHMARK_DB = "Server=.;Database=FridgeFork;Integrated Security=true;TrustServerCertificate=true"
dotnet run --project tests/FridgeFork.Translation.Benchmark -c QA -- --model openai/gpt-6-luna-pro --count 10
dotnet run --project tests/FridgeFork.Translation.Benchmark -c QA -- --model google/gemma-4-31b-it --count 10 --judge openai/gpt-6-luna-pro
```

Without `FRIDGEFORK_TRANSLATION_BENCHMARK=1` it prints a message and exits with code 2. `summary.json` is written to
`.local/translation-benchmark/<timestamp>` (git-ignored). Read-only against the database.
