<p style="margin-left:30%">
<img src="/LlmEvIconNew-small.png" alt="image"/>
</p>

# Model Value Analyzer
**An Interactive LLM EV Calculator and Model Selection Tool**

Model Value Analyzer is a workload-specific model selection tool. It helps compare LLMs by combining Artificial Analysis [intelligence](https://artificialanalysis.ai/#intelligence) and [cost](https://artificialanalysis.ai/#price-and-cost) data with your own estimate of task difficulty, quality requirements, failure tolerance, retry behavior, review cost, and business value.

The goal is to make the tradeoff explicit for a specific use case.

## What It Helps Answer

Use the analyzer when you want to estimate:

- Which models are likely to meet a required success rate for your task.
- Which models stay under an acceptable critical-failure rate.
- How retries, validation, and human review change the economics.
- Whether a cheaper model has enough quality for the workload.
- Whether a higher-quality model earns back its higher direct cost.
- How task category and guardrails affect the recommendation.

**The output should be treated as a planning estimate.** Production decisions should be validated with real evals and real usage data.

## Basic Workflow

1. Choose a task category.

   Categories act as presets and assumptions. For example, extraction and classification start with lower modeled difficulty than research or agentic workflows.

2. Tune the workload inputs.

   Adjust the base difficulty, context, reasoning, domain specificity, tool use, verifiability, and output constraints until they describe the actual work rather than the broad category label.

4. Configure guardrails.

   Mark whether the workload has representative evals, deterministic validation, RAG or supplied domain context, strict structured output, silent-failure risk, customer-facing exposure, or human approval for high-risk actions.

5. Set eligibility thresholds.

   Required success rate and allowed critical-failure rate are hard filters. A model can have attractive cost or expected value and still be excluded if it fails these thresholds.

6. Enter economics.

   Business value per 1,000 full successes, value per 1,000 partial successes, cost per 1,000 benign failures, critical-failure cost per incident, human review cost, operational retry cost, and the manual AA adjustment determine expected value. The manual adjustment multiplies the automatic workload-cost factor.

7. Compare recommendations.

   The analyzer highlights eligible models and shows expected success, critical-failure rate, expected attempts, direct cost per 1,000 tasks, cost per 1,000 successful tasks, success per dollar, and expected value per 1,000 tasks.

## Methodology

The analyzer builds a scenario-specific difficulty score, then compares each model against that score.

At a high level:

```text
effective difficulty =
  base task difficulty
  + workload adjustments
  + category prior

```

Workload adjustments include context size/noise, reasoning depth, domain specificity, tool use, verifiability, and output constraints.

Model cost is also workload-aware. Context, reasoning depth, and tool use feed a log-linear factor fitted to median benchmark-cost shares from the Artificial Analysis Intelligence Index. Each share is normalized by its benchmark's Index weight, then the fitted factor is clamped to the observed range. Domain specificity, verifiability, and output constraints remain success/difficulty inputs rather than unsupported direct-cost assumptions. The manual AA adjustment multiplies this fitted cost approximation. Latency estimates the wait for an answer to start: the [Artificial Analysis Performance v3](https://artificialanalysis.ai/methodology/performance-benchmarking) mean time to first answer token multiplied by expected attempts. It includes reasoning before the answer, not the time to finish the response. Cost multipliers do not change it. If the measurement is unavailable (including in the bundled snapshot), models remain eligible only when latency is neither priced nor capped, subject to the other filters.

Guardrails affect modeled critical-failure exposure, not the current difficulty score. Representative-eval flags, eval-set size, and the supplied-context/RAG flag are informational. Deterministic validation and human approval reduce modeled critical risk; strict schema output adds a reduction only for extraction with validation.

The model comparison starts with capability success (before the error floor and retries):

```text
capability success = sigmoid((adjusted model intelligence - effective difficulty) / tau)
```

`tau` is controlled by the sensitivity setting:

- Soft: quality changes more gradually across models.
- Normal: default slope.
- Sharp: small intelligence differences matter more.

If retries are allowed, the analyzer estimates effective success across multiple attempts. It also estimates expected attempts, retry overhead, model cost, review cost, direct cost, and cost per 1,000 successful tasks on a 1,000-task basis.

Expected value is modeled as:

```text
expected value per 1000 tasks =
   blended value per 1000 successes * effective success rate
   - critical failure cost per incident * critical failure rate * 1000
   - benign failure cost per 1000 failures * benign failure rate
   - direct and latency costs per 1000 tasks
```

## Task Categories

Task category is **mostly** just a combination of preset workload inputs and guardrail assumptions. Each set of assumptions can be tuned to match the actual workload.

For example, code generation can range from a simple DTO to a production deployment pipeline. Research can range from a short grounded comparison to a high-stakes synthesis over weak evidence. The detailed inputs should carry most of that distinction.

The app currently supports:

- Extraction
- Classification / routing
- Summarization
- Code generation
- Agentic workflow
- Drafting / writing
- Research / analysis
- Other

Each category can contribute:

- Recommended defaults for workload and guardrail inputs.
- A small residual difficulty adjustment.
- Warnings when inputs look mismatched for the selected category.
- Category-specific guardrail behavior.

Examples:

- Extraction with strict structured output and deterministic validation slightly reduces modeled critical-failure exposure.
- Representative-eval metadata records scenario context; it is not a measured pass rate or an automatic difficulty reduction.
- Summarization may warn about omission or factual drift when silent-failure risk is disabled.
- Deterministic validation reduces modeled critical-failure exposure; retries use the correlated retry prior. Neither reduces the code-generation category residual.
- Supplied grounding is important in real workloads, but the current RAG flag does not change estimates or add a research-category penalty.
- Agentic workflows with weak tool-use settings or irreversible actions without human approval are flagged.

## How To Interpret Results

### The Ranked Eligible Models Tab

Eligible models meet both hard thresholds:

- Estimated effective success is at or above the required success rate.
- Estimated critical-failure rate is at or below the allowed critical-failure rate.

Rankings are then based on economics and quality:

- Best expected value: highest estimated value per 1,000 tasks after costs and failures.
- Cheapest eligible: lowest expected direct cost per 1,000 tasks among models that meet thresholds.
- Highest quality eligible: strongest estimated success among all eligible models. Negative expected value is flagged separately.
- Best success per dollar: most modeled success per unit cost.

No single ranking is always correct. For low-risk internal automation, success per dollar may matter most. For customer-facing or regulated workflows, eligibility, critical-failure exposure, and human review assumptions may matter more than direct cost.

### The Full Universe Tab

All models with sufficient data on [Artificial Analysis](https://artificialanalysis.ai) are shown, including those that fail the hard thresholds. This tab is useful for exploring tradeoffs and understanding how close a model is to eligibility.


## Important Assumptions

The analyzer uses Artificial Analysis intelligence and cost values as assumptions. They are useful starting points, but they are not substitutes for workload-specific evaluation.

Critical failures are estimated from overall failure probability, a configured share of failures that are critical, and exposure multipliers from risk factors and guardrails.

Retries use diminishing independence (baseline decay 0.6) and a retry-resistant error floor (baseline 1%).

Guardrails are modeled as coarse effects. A strong validator, weak validator, human reviewer, or eval set can have very different real-world impact depending on implementation quality.


## Evidence, comparisons, and units

All economic result amounts are USD per 1,000 input tasks unless explicitly labeled per incident, per second, or per 1,000 successful tasks. Full and acceptable success, benign failure, and critical failure partition all terminal outcomes. Their benefits and losses reconcile with model, review, retry, and latency costs to net expected value. Expected critical-failure loss is not a worst-case loss bound.

Model details and CSV exports include the outcome breakdown and a comparison with the cheapest eligible model. Each delta is the selected model minus that baseline. Additional benefit minus additional direct spend, latency cost, and failure loss equals the net-value difference. With no eligible baseline, comparison fields are unavailable. Every eligible option can have negative value.

Catalog evidence records the source, retrieval time, source-supplied benchmark version, and a content hash. Bundled data has unknown acquisition date and benchmark version. The nine-benchmark cost fit has its own fixed composition and an unrecorded benchmark version; compatibility remains unverified even when a live catalog version is known. The fit is retained, never silently refitted. Accounting envelopes and distributions across catalog models are not statistical confidence intervals.

The difficulty-modifier research specification is in `CalibrationExperiments/docs/DIFFICULTY_MODIFIERS_STUDY.md`. This iteration does not change calibration coefficients or authorize experiments.
