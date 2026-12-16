# Model tests (eval): suites, results, extending

StykkerLLM measures local models with **suites**: JSON files with tasks and an automatic check per task. The built-in
suites live in `src/StykkerLlm.Core/Eval/suite-*.json`; your own suites are `*.json` files directly in the data folder
under `eval/` (the Catalog page edits them, or a script writes them).

## A suite

```json
{
  "name": "my-suite", "version": 1, "role": "coding", "weighting": "tasks",
  "seed": 2026, "temperature": 1.0, "description": "…",
  "tasks": [
    { "id": "a01", "category": "edge cases", "level": 2, "title": "…", "prompt": "…", "maxTokens": 16384,
      "images": ["my-suite.files/plate.png"],
      "check": { "type": "pytests", "input": "code", "tests": "…", "timeoutSec": 20 } }
  ]
}
```

| Field | Meaning |
|---|---|
| `role` | Tab of the ranking (`coding`, `engineering`, `vision`, or any word). Empty = "Other". |
| `weighting` | `categories` (default): every category counts the same. `tasks`: every task counts the same (by `points`). |
| `version` | Results of different versions are kept apart. Raise it whenever tasks change. |
| `images` | Files relative to the suite file (not outside its folder) or `data:` URLs. Models without image input skip these tasks. |
| `check.type` | `exact`, `number`, `regex`, `contains`, `json`, `python`, `pycheck`, `tool`, `notool`, `toolchain`, `agent`, `pytests`, `jstests` – see `EvalModel.cs`. `pytests`/`jstests` give partial points: passed cases / all cases. |

## Self-check (reference answers)

Before measuring models on a new or changed task, check the check: put reference answers in
`eval/pruefung/<suite>.pruefung.json` (a subfolder, so it is not loaded as a suite):

```json
{ "a01": { "referenz": "<answer that must get 100 %>", "fehl": ["<wrong answer that must get less>"] } }
```

`reference` / `wrong` work as keys too. The Catalog page shows a **Self-check** button for such a suite
(`Core/Eval/EvalSelfCheck.cs`).

## Results and statistics

- Every run is saved under `eval-results/` (subfolders are read too, e.g. imported runs). A run keeps its suite role,
  weighting, the **engine** that held the model and the **request options** (max tokens, thinking, reasoning effort, extra
  JSON fields). Different engines or options are different rows.
- With repeats the ranking shows the **95 % range** of each score (1.96 × standard error from the variance of every task
  over the repeats, `Core/Eval/EvalStats.cs`) and the smallest difference that is reliable. Models that are not reliably
  apart share a rank.
- Charts (`Core/Eval/EvalView.cs`, page `Results.razor`): score per model with its range, and score against minutes per
  task (top left is best). The task matrix shows partial points and `CUT` for answers that hit the token limit.

## Request options

Engines set their own thinking budgets (some lower the reasoning effort, some derive a budget from `max_tokens`). The
queue can set `max_tokens`, `chat_template_kwargs.enable_thinking`, `reasoning_effort` and any extra fields for every request
(`EvalRequestOptions`), so runs on different engines are comparable.
