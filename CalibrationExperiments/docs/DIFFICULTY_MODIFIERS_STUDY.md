# Difficulty modifiers: preregistration specification

Status: research design only. No new experiment implementation, dataset acquisition, paid calls, or calibration promotion is authorized by this document.

## Question and estimands

Determine whether the calculator's percent-of-base reasoning and context adjustments predict changes in task success, and whether category presets transfer to unfamiliar tasks and model configurations. Compare each candidate against the unchanged active profile. Do not treat a benchmark's published score as a task success probability.

Freeze the general-index capability curve, sensitivity tau, retry decay, systematic error floor, risk multipliers, and all economic inputs. Use a single task attempt for modifier fitting; transport retries are recorded separately. Specialized coding and agentic scores are descriptive covariates only. Study difficulty effects first; do not jointly refit the intelligence curve to absorb poor modifier fit.

## Design and dataset candidates

Use the existing registry and experiment 2, 3, and 4 plans as integration points. Preparation for a future run must lock exact dataset revisions, licenses/access requirements, case IDs, transforms, scorer versions, prompts, and raw source hashes before sampling.

| Question | Existing candidates | Contrast and scoring |
|---|---|---|
| Reasoning depth | ProofWriter; MuSiQue; APPS strata | Pair variants within a base item with explicit proof-depth/hop annotations and unchanged required answer. Score proof answers or executable tests. APPS difficulty strata are observational validation, not a paired causal contrast. |
| Context noise | LongBench; HotpotQA; MuSiQue | Same question and complete answer-supporting evidence; clean versus irrelevant distractors at matched token length. Separately test increasing context length at fixed distractor fraction. Preserve support and detect truncation. |
| Category presets | FinQA; PubMedQA; LegalBench; BigCodeBench, plus general controls | Estimate category residuals conditional on observed reasoning, context, domain, output, and verification features. Use deterministic/executable scores where the task supports them; do not pool incomparable metrics into an unqualified success label. |

Annotators assign app-compatible workload features without seeing source model outputs or success labels. Category baselines and residuals are confounded: hold existing baselines fixed while fitting residuals. Assess alternative preset bundles as a separate predictive comparison; do not claim to identify both from the same residual fit.

Primary task success is a frozen binary rubric. For tasks without a credible deterministic/executable scorer, require two independent human assessments and adjudication of disagreements before use in the primary analysis. Ambiguous or unscorable examples remain in an audit ledger; report exclusion rates and best/worst outcome sensitivity. Automated judge scores may be exploratory only and cannot independently justify promotion. Never inherit Experiment 1's unvalidated-judge exception.

## Sampling, controls, and leakage

Plan for 12 exact model configurations: three in each of four capability strata from one frozen Artificial Analysis snapshot, with at least two providers per stratum where available. Lock provider ID, model revision, reasoning effort, routing/fallback behavior, generation limits, and mapping confidence. Unresolved mappings are excluded before sampling; a smaller panel requires a revised preregistration, not silent substitution.

Start sample-size planning at 400 independent base-item groups per paired task family, with every condition represented for each selected model. Before approving a run, simulate grouped outcomes across plausible baseline success and correlation values. Increase the design until it has at least 80% power for a five-percentage-point paired success change and report expected interval width. This is a planning calculation, not a claim that 400 pairs suffice. If budget cannot support the design, label the run exploratory and ineligible for promotion.

Reserve three complete configurations as model holdouts, spread across providers and capability strata. Reserve 20% of base-item groups within each family as task holdouts. Keep every variant, repeated response, and semantic duplicate in the same split. Use leave-one-dataset-out checks for category transfer; report categories without multiple independent datasets as non-transfer-validated. No held-out result may select transforms, coefficients, cutoffs, or the success rubric.

Record overlap with the frozen intelligence index's component benchmarks. Separate directly overlapping, adjacent, and independent task families; report results without overlapping families. Benchmark contamination cannot be ruled out from public datasets alone.

## Analysis and keep/change decision

Fit paired reasoning/noise contrasts with base-item and model grouping. Evaluate the existing percent-of-base functional form before considering an alternative; flag base-zero behavior and saturation at the 0–100 clamp. Use fixed-effect dataset controls and grouped uncertainty for category effects. Publish coefficient intervals, calibration/reliability plots, held-out log loss, Brier scores, and residuals by capability band and task family. Report non-identifiable effects explicitly.

Require both complete-model and grouped-task holdout improvements. Retain the repository's promotion gates: at least 2% relative log-loss improvement, 1% relative Brier improvement, 80% grouped-bootstrap sign agreement, no duplicate effect pathways, and the existing maximum material recommendation-change fraction of 25%. Generate scenario diffs with the ScenarioRunner under fixed economic inputs. Bind all evidence to baseline/candidate hashes, source manifests, fitting data, limitations, and explicit reviewer approval. A failed gate means keep the current profile; large scenario changes require a separately reviewed study, not an automatic threshold relaxation.

The current app's difficulty tables are static, while profile `adjustments` are reserved metadata. A future implementation must explicitly wire validated adjustment keys to those tables and establish C#/Python scenario parity before any modifier profile can be promoted. This specification does not change the profile schema or active index.

## Future execution package and cost ceiling

Produce a frozen manifest, split lock, model mapping lock, scorer audit, power analysis, cost estimate, and preregistered keep/change report template before seeking run authorization. Estimate input, cached input (only when supported), output including reasoning, tool/sandbox, transport-retry, and human-scoring costs separately. Use configuration-specific provider prices and worst-case token ceilings. Record unpriced items as unknown; do not treat them as free. The old Experiment 1 dollar ceiling is not authorization for this study.

Future execution must set an explicit approved USD ceiling, stop before projected remaining work exceeds it, preserve partial evidence, and resume by manifest/case identity without rescoring completed cells silently. Deliver raw responses, costs, feature annotations, scoring decisions, provenance, uncertainty, scenario diffs, and a calibration card. Until then, all app difficulty readings remain planning estimates.
