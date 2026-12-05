using AAInteractiveValueAnalyzer.Client.Models;

namespace AAInteractiveValueAnalyzer.Client.Services;

/// <summary>
/// Calculates task difficulty, guardrails, and model recommendations for a supplied use case.
/// </summary>
/// <remarks>
/// CALIBRATION NOTE. Two scales meet inside the success model: the category-relevant Artificial
/// Analysis general index after transformation and modeled task difficulty. Their shared
/// modeled point scale is assumed; published index values are a different axis. That is a prior, not a measurement. Until it is fitted against an eval set,
/// every ranking this engine produces is a
/// planning estimate. The constants most responsible for the shape of the output, and therefore
/// the ones to fit first, are <see cref="TauBySensitivity"/>, the difficulty modifiers, and the
/// category baselines.
/// </remarks>
public class RecommendationEngine
{
    private readonly ModelCatalog modelCatalog;
    private readonly CalibrationSettingsService? calibrationSettings;
    private readonly CalibrationProfile? fixedProfile;

    public RecommendationEngine(ModelCatalog modelCatalog, CalibrationSettingsService calibrationSettings)
    {
        this.modelCatalog = modelCatalog;
        this.calibrationSettings = calibrationSettings;
    }

    public RecommendationEngine(ModelCatalog modelCatalog, CalibrationProfile profile)
    {
        this.modelCatalog = modelCatalog;
        fixedProfile = profile;
        fixedProfile.Validate();
    }

    public CalibrationProfile ActiveProfile => fixedProfile ?? calibrationSettings!.EffectiveProfile;
    /// <summary>
    /// The analysis is normalized around task batches of this size when estimating cost, value, and throughput.
    /// </summary>
    public const int TaskBatchSize = 1000;

    /// <summary>
    /// Prior applied to the critical share of failures for output delivered directly to customers.
    /// Customer exposure changes consequence and detection risk, not model capability.
    /// </summary>
    public const double CustomerFacingCriticalShareMultiplier = 1.25;

    /// <summary>
    /// Multiplier applied to the critical-failure share of failures when silent failures are likely.
    /// This is the sole channel for silent-failure risk.
    /// </summary>
    public const double SilentFailureCriticalShareMultiplier = 1.5;

    /// <summary>
    /// Multiplier applied to the critical-failure rate when deterministic validation is present.
    /// Validators catch deterministic (schema/syntax) failures but miss semantic ones, so this is a
    /// partial cut, not a halving.
    /// </summary>
    public const double DeterministicValidationCriticalMultiplier = 0.65;

    /// <summary>
    /// Multiplier applied to the critical-failure rate when high-risk actions require human approval.
    /// </summary>
    public const double HumanApprovalCriticalMultiplier = 0.5;

    /// <summary>
    /// Additional critical-failure multiplier for extraction workloads that require strict
    /// structured output and use deterministic validation.
    /// </summary>
    public const double ExtractionStrictValidationCriticalMultiplier = 0.85;

    /// <summary>
    /// How strongly a model's headroom above the task tilts the realized good-output share around the
    /// user's base assumption (<see cref="UseCaseInputs.GoodOutcomeShareOfSuccesses"/>).
    /// </summary>
    /// <remarks>
    /// Partial credit splits a *passing* task into a fully-correct ("good") outcome worth the full
    /// business value and a degraded-but-acceptable outcome worth less. The share that lands in the
    /// good tier is not constant across models: a model that clears the difficulty bar with room to
    /// spare produces cleaner output than one that barely clears it, so two models with the *same*
    /// pass rate can still differ in realized value. We model that by tilting the base good-share by
    /// the model's single-attempt headroom -- how far its pre-retry success sits above the 0.5
    /// midpoint, in [-0.5, +0.5] -- scaled by this constant. At 0.30 a maximally-comfortable model
    /// (headroom +0.5) gets +0.15 added to its good-share and a maximally-marginal one (-0.5) loses
    /// 0.15, with the result clamped to [0,1]. Set to 0 to make the good-share a flat constant and
    /// decouple realized quality from model strength. This is what makes partial credit move the
    /// ranking rather than apply a constant haircut that cancels out of every comparison.
    /// </remarks>
    public const double QualityShareDifficultyTilt = 0.30;

    /// <summary>
    /// How strongly a model's headroom tilts the critical share of its *failures*, mirroring
    /// <see cref="QualityShareDifficultyTilt"/> on the downside.
    /// </summary>
    /// <remarks>
    /// NEW. The upside tilt says a comfortable model realizes more good outcomes among its passes.
    /// The mirror claim holds for failures: a marginal model's failures skew toward catastrophic
    /// misreadings of the task, while a comfortable model's rare failures skew toward benign slips
    /// (formatting, minor omissions). Negative headroom therefore raises the critical share of
    /// failures and positive headroom lowers it, scaled by this constant and clamped to [0,1],
    /// before the detection multipliers (silent failure, validation, approval) apply. Set to 0 to
    /// make the critical share a flat user assumption independent of model strength. Kept equal to
    /// the upside tilt by default so the two halves of the asymmetry are symmetric priors; both are
    /// candidates for fitting.
    /// </remarks>
    public const double CriticalShareDifficultyTilt = 0.30;

    /// <summary>
    /// Systematic single-attempt failure floor applied to every model regardless of task
    /// difficulty: refusals, formatting flukes, infrastructure errors, truncation.
    /// </summary>
    /// <remarks>
    /// NEW. Without a floor the sigmoid promises arbitrarily high success (a frontier model on an
    /// easy task approaches 99.9999% and sails through a 99.5% required-success gate), which is
    /// exactly where the tool's answer matters most. Success is now the product of two hurdles:
    /// the capability hurdle (the sigmoid) and this systematic hurdle. The floor is modeled as
    /// retry-resistant -- a refusal or infra failure recurs on retry at roughly the same rate --
    /// so retries recover only capability failures and no amount of retrying approaches 100%.
    /// The 1% default is a deliberate prior, not a measurement; it is a natural per-model figure
    /// once calibration data exists.
    /// </remarks>
    public const double BaseErrorFloorRate = 0.01;

    /// <summary>
    /// Independence weight of each additional retry attempt. The 2nd attempt counts as this
    /// fraction of a fresh independent try, the 3rd as the square, and so on. Shared by the
    /// success side (<see cref="EffectiveIndependentAttempts"/>) and the cost side
    /// (<see cref="ExpectedAttempts"/>) so both halves of the ledger use one retry model.
    /// </summary>
    public const double RetryCorrelationDecay = 0.6;

    
    /// <summary>
    /// Configurable convex transform applied to the raw intelligence index before it is compared to
    /// task difficulty. The transform is deliberately convex: a gap near the top of the index
    /// (e.g. 53 -> 56) reflects a larger real capability difference than the same nominal gap near
    /// the bottom (e.g. 23 -> 26), so per-point value rises with the index.
    /// </summary>
    /// <remarks>
    /// CHANGED. The breakpoints (20, 40) and slopes (1, 2, 3) were hard-coded inside
    /// ModelProfile.AdjustedIntelligence. They are now data here so they can be tuned -- ideally
    /// fitted -- without touching the model type. The piecewise shape is retained per design choice.
    /// Caveat preserved from review: piecewise-linear introduces slope *kinks* at each breakpoint,
    /// so two models straddling a breakpoint separate slightly faster than their index gap warrants.
    /// If that artifact ever matters, swap <see cref="AdjustedIntelligence(double)"/> for a smooth
    /// power curve with the same endpoints; the call sites do not change.
    /// </remarks>
    public static IntelligenceCurveConfig IntelligenceCurve { get; } = IntelligenceCurveConfig.Default;

    /// <summary>
    /// Configuration for the piecewise-linear intelligence transform.
    /// Segments must be supplied in ascending order of <see cref="Segment.UpperBoundInclusive"/>.
    /// </summary>
    public sealed record IntelligenceCurveConfig(IReadOnlyList<IntelligenceCurveConfig.Segment> Segments)
    {
        /// <param name="UpperBoundInclusive">Highest raw index this segment covers, inclusive. Use <see cref="double.PositiveInfinity"/> for the final segment.</param>
        /// <param name="Slope">Adjusted points produced per raw index point within this segment.</param>
        public readonly record struct Segment(double UpperBoundInclusive, double Slope);

        /// <summary>
        /// Retained six-segment baseline with slopes 1, 1.4, 1.8, 2.2, 2.6, and 3.
        /// This convex transform is a prior, not an empirically validated capability scale.
        /// </summary>
        public static IntelligenceCurveConfig Default { get; } = new(
        [
            new Segment(10, 1),
            new Segment(20, 1.4),
            new Segment(30, 1.8),
            new Segment(40, 2.2),
            new Segment(50,2.6),
            new Segment(double.PositiveInfinity, 3)
        ]);
    }

    /// <summary>
    /// Applies the configured convex transform to a raw intelligence index. This is the engine-side
    /// source of truth for the curve; <c>ModelProfile.AdjustedIntelligence</c> may delegate here or
    /// be removed.
    /// </summary>
    /// <param name="rawIndex">The raw Artificial Analysis Intelligence Index value.</param>
    /// <returns>The convex-adjusted intelligence used in the success model.</returns>
    public static double AdjustedIntelligence(double rawIndex)
    {
        var adjusted = 0d;
        var lowerBound = 0d;

        foreach (var segment in IntelligenceCurve.Segments)
        {
            if (rawIndex <= lowerBound)
            {
                break;
            }

            var segmentTop = Math.Min(rawIndex, segment.UpperBoundInclusive);
            adjusted += (segmentTop - lowerBound) * segment.Slope;
            lowerBound = segment.UpperBoundInclusive;
        }

        return adjusted;
    }
    /// <summary>
    /// Adjustments are expressed as percent of the base difficulty, so they scale with the inherent
    /// difficulty of the task. A 10% context adjustment adds 1 point at base difficulty 10, but 5
    /// points at base difficulty 50.
    /// </summary>
    public static IReadOnlyDictionary<ContextRequirementOption, double> ContextAdjustments { get; } = new Dictionary<ContextRequirementOption, double>
    {
        [ContextRequirementOption.None] = 0,
        [ContextRequirementOption.ShortClean] = 0,
        [ContextRequirementOption.MediumMostlyRelevant] = 5,
        [ContextRequirementOption.LargeClean] = 10,
        [ContextRequirementOption.LargeNoisy] = 15,
        [ContextRequirementOption.VeryLargeNoisyCrossDocument] = 20
    };

    /// <summary>
    /// Percent adjustments applied for the selected reasoning depth.
    /// </summary>
    public static IReadOnlyDictionary<ReasoningDepthOption, double> ReasoningAdjustments { get; } = new Dictionary<ReasoningDepthOption, double>
    {
        [ReasoningDepthOption.SingleStepTransformation] = 0,
        [ReasoningDepthOption.Light] = 5,
        [ReasoningDepthOption.ModerateMultiStep] = 10,
        [ReasoningDepthOption.DeepConditional] = 18,
        [ReasoningDepthOption.ResearchGradeSynthesisPlanning] = 25
    };

    /// <summary>
    /// Percent adjustments applied for the selected domain specificity.
    /// </summary>
    public static IReadOnlyDictionary<DomainSpecificityOption, double> DomainAdjustments { get; } = new Dictionary<DomainSpecificityOption, double>
    {
        [DomainSpecificityOption.GeneralKnowledge] = 0,
        [DomainSpecificityOption.SomeDomainSpecificTerminology] = 5,
        [DomainSpecificityOption.SpecializedProfessionalDomain] = 13,
        [DomainSpecificityOption.ExpertOrRegulatedDomain] = 20
    };

    /// <summary>
    /// Percent adjustments applied for the selected level of tool use.
    /// </summary>
    public static IReadOnlyDictionary<ToolUseOption, double> ToolAdjustments { get; } = new Dictionary<ToolUseOption, double>
    {
        [ToolUseOption.None] = 0,
        [ToolUseOption.OneOrTwoDeterministicTools] = 5,
        [ToolUseOption.MultipleToolsWithValidation] = 13,
        [ToolUseOption.AutonomousToolSequence] = 20,
        [ToolUseOption.AgenticWorkflowWithIrreversibleActions] = 28
    };

    /// <summary>
    /// Percent adjustments applied for the selected verifiability level.
    /// </summary>
    public static IReadOnlyDictionary<VerifiabilityOption, double> VerifiabilityAdjustments { get; } = new Dictionary<VerifiabilityOption, double>
    {
        [VerifiabilityOption.DeterministicallyTestable] = 0,
        [VerifiabilityOption.MostlyVerifiableByReviewer] = 5,
        [VerifiabilityOption.PartlySubjective] = 13,
        [VerifiabilityOption.HardToDetectWrongAnswers] = 20
    };

    /// <summary>
    /// Percent adjustments applied for the selected output constraint.
    /// </summary>
    public static IReadOnlyDictionary<OutputConstraintOption, double> OutputAdjustments { get; } = new Dictionary<OutputConstraintOption, double>
    {
        [OutputConstraintOption.FreeText] = 0,
        [OutputConstraintOption.StructuredJsonOrSchema] = 5,
        [OutputConstraintOption.CodeSqlOrExecutableArtifact] = 13,
        [OutputConstraintOption.ExternalFacingOrRegulatedArtifact] = 18
    };

    /// <summary>
    /// All supported task categories in display order.
    /// </summary>
    public static IReadOnlyList<TaskCategoryOption> TaskCategories { get; } = AnalyzerOptionDisplay.Values<TaskCategoryOption>();

    /// <summary>
    /// The sigmoid slope used for each difficulty sensitivity setting.
    /// </summary>
    /// <remarks>Tau is expressed in published 0-100 capability-index points.</remarks>
    public static IReadOnlyDictionary<DifficultySensitivityOption, double> TauBySensitivity { get; } = new Dictionary<DifficultySensitivityOption, double>
    {
        [DifficultySensitivityOption.Soft] = 8,
        [DifficultySensitivityOption.Normal] = 5,
        [DifficultySensitivityOption.Sharp] = 3
    };

    /// <summary>
    /// Default profiles used to initialize task-category-specific recommendations.
    /// </summary>
    public static IReadOnlyDictionary<TaskCategoryOption, TaskCategoryProfile> TaskCategoryProfiles { get; } =
        new Dictionary<TaskCategoryOption, TaskCategoryProfile>
        {
            [TaskCategoryOption.Extraction] = new(
                Category: TaskCategoryOption.Extraction,
                BaseDifficultyPercentResidual: 0,
                DefaultBaseDifficulty: 6,
                DefaultContextRequirement: ContextRequirementOption.MediumMostlyRelevant,
                DefaultReasoningDepth: ReasoningDepthOption.SingleStepTransformation,
                DefaultToolUse: ToolUseOption.None,
                DefaultVerifiability: VerifiabilityOption.DeterministicallyTestable,
                DefaultOutputConstraint: OutputConstraintOption.StructuredJsonOrSchema,
                DefaultHasDeterministicValidation: true,
                DefaultRequiresStrictStructuredOutput: true,
                DefaultHasSilentFailureRisk: false,
                DefaultRetriesAllowed: true),
            [TaskCategoryOption.SimpleRag] = new(
                Category: TaskCategoryOption.SimpleRag,
                BaseDifficultyPercentResidual: 0,
                DefaultBaseDifficulty: 10,
                DefaultContextRequirement: ContextRequirementOption.MediumMostlyRelevant,
                DefaultReasoningDepth: ReasoningDepthOption.Light,
                DefaultToolUse: ToolUseOption.OneOrTwoDeterministicTools,
                DefaultVerifiability: VerifiabilityOption.MostlyVerifiableByReviewer,
                DefaultOutputConstraint: OutputConstraintOption.FreeText,
                DefaultHasDeterministicValidation: false,
                DefaultRequiresStrictStructuredOutput: false,
                DefaultHasSilentFailureRisk: false),
            [TaskCategoryOption.ClassificationRouting] = new(TaskCategoryOption.ClassificationRouting,
                BaseDifficultyPercentResidual: 0, 
                DefaultBaseDifficulty: 10,
                DefaultContextRequirement: ContextRequirementOption.LargeClean,
                DefaultReasoningDepth: ReasoningDepthOption.SingleStepTransformation,
                DefaultToolUse: ToolUseOption.None,
                DefaultVerifiability: VerifiabilityOption.MostlyVerifiableByReviewer,
                DefaultOutputConstraint: OutputConstraintOption.FreeText,
                DefaultHasSilentFailureRisk: true),
            [TaskCategoryOption.Summarization] = new(
                Category: TaskCategoryOption.Summarization,
                BaseDifficultyPercentResidual: 0,
                DefaultBaseDifficulty: 10,
                DefaultContextRequirement: ContextRequirementOption.LargeNoisy,
                DefaultReasoningDepth: ReasoningDepthOption.Light,
                DefaultToolUse: ToolUseOption.None,
                DefaultVerifiability: VerifiabilityOption.PartlySubjective,
                DefaultOutputConstraint: OutputConstraintOption.FreeText,
                DefaultHasSilentFailureRisk: true),
            [TaskCategoryOption.CodeGeneration] = new(
                Category: TaskCategoryOption.CodeGeneration,
                BaseDifficultyPercentResidual: 4,
                DefaultBaseDifficulty: 22,
                DefaultContextRequirement: ContextRequirementOption.MediumMostlyRelevant,
                DefaultReasoningDepth: ReasoningDepthOption.ModerateMultiStep,
                DefaultToolUse: ToolUseOption.OneOrTwoDeterministicTools,
                DefaultVerifiability: VerifiabilityOption.DeterministicallyTestable,
                DefaultOutputConstraint: OutputConstraintOption.CodeSqlOrExecutableArtifact,
                DefaultHasDeterministicValidation: true,
                DefaultHasSilentFailureRisk: false,
                DefaultRetriesAllowed: true,
                DefaultMaxAttempts: 2),
            [TaskCategoryOption.AgenticWorkflow] = new(
                Category: TaskCategoryOption.AgenticWorkflow,
                BaseDifficultyPercentResidual: 12,
                DefaultBaseDifficulty: 35,
                DefaultContextRequirement: ContextRequirementOption.LargeClean,
                DefaultReasoningDepth: ReasoningDepthOption.DeepConditional,
                DefaultToolUse: ToolUseOption.AgenticWorkflowWithIrreversibleActions,
                DefaultVerifiability: VerifiabilityOption.MostlyVerifiableByReviewer,
                DefaultOutputConstraint: OutputConstraintOption.StructuredJsonOrSchema,
                DefaultHasSilentFailureRisk: true),
            [TaskCategoryOption.DraftingWriting] = new(
                Category: TaskCategoryOption.DraftingWriting,
                BaseDifficultyPercentResidual: 4,
                DefaultBaseDifficulty: 17,
                DefaultContextRequirement: ContextRequirementOption.MediumMostlyRelevant,
                DefaultReasoningDepth: ReasoningDepthOption.ModerateMultiStep,
                DefaultToolUse: ToolUseOption.None,
                DefaultVerifiability: VerifiabilityOption.PartlySubjective,
                DefaultOutputConstraint: OutputConstraintOption.FreeText,
                DefaultHasSilentFailureRisk: true),
            [TaskCategoryOption.ResearchAnalysis] = new(
                Category: TaskCategoryOption.ResearchAnalysis,
                BaseDifficultyPercentResidual: 8,
                DefaultBaseDifficulty: 30,
                DefaultContextRequirement: ContextRequirementOption.LargeNoisy,
                DefaultReasoningDepth: ReasoningDepthOption.ResearchGradeSynthesisPlanning,
                DefaultToolUse: ToolUseOption.MultipleToolsWithValidation,
                DefaultVerifiability: VerifiabilityOption.HardToDetectWrongAnswers,
                DefaultOutputConstraint: OutputConstraintOption.FreeText,
                DefaultHasSilentFailureRisk: true),
            [TaskCategoryOption.Other] = new(
                Category: TaskCategoryOption.Other,
                BaseDifficultyPercentResidual: 0)
        };

    /// <summary>
    /// Analyzes the supplied inputs and returns the full recommendation summary.
    /// </summary>
    /// <param name="inputs">The use case configuration to score.</param>
    /// <returns>A summary containing difficulty factors, guardrails, and ranked model recommendations.</returns>
    public async Task<AnalysisSummary> Analyze(UseCaseInputs inputs)
    {
        if (calibrationSettings is not null)
            await calibrationSettings.InitializeAsync();
        var calibrationProfile = fixedProfile ?? calibrationSettings!.EffectiveProfile;
        var difficultyFactors = new List<string>();
        var contributions = new List<DifficultyContribution>();
        var guardrailFactors = new List<string>();
        var categoryProfile = ResolveTaskCategoryProfile(inputs.TaskCategory);
        var criticalFailureExposureMultiplier = 1d;

        var difficulty = NormalizeBaseDifficulty(inputs.BaseDifficulty, categoryProfile, out var baseDifficultyFactor);
        var normalizedBaseDifficulty = difficulty;
        difficultyFactors.Add(baseDifficultyFactor);

        AddPercentAdjustment(difficultyFactors, "Context", inputs.ContextRequirement, ContextAdjustments, normalizedBaseDifficulty, ref difficulty, contributions);
        AddPercentAdjustment(difficultyFactors, "Reasoning", inputs.ReasoningDepth, ReasoningAdjustments, normalizedBaseDifficulty, ref difficulty, contributions);
        AddPercentAdjustment(difficultyFactors, "Domain", inputs.DomainSpecificity, DomainAdjustments, normalizedBaseDifficulty, ref difficulty, contributions);
        AddPercentAdjustment(difficultyFactors, "Tool use", inputs.ToolUse, ToolAdjustments, normalizedBaseDifficulty, ref difficulty, contributions);
        AddPercentAdjustment(difficultyFactors, "Verifiability", inputs.Verifiability, VerifiabilityAdjustments, normalizedBaseDifficulty, ref difficulty, contributions);
        AddPercentAdjustment(difficultyFactors, "Output", inputs.OutputConstraint, OutputAdjustments, normalizedBaseDifficulty, ref difficulty, contributions);

        var categoryResidualPercent = GetCategoryResidualPercent(categoryProfile);
        ApplyPercentDelta(difficultyFactors, $"Task category: {categoryProfile.Name}", categoryResidualPercent, normalizedBaseDifficulty, ref difficulty, "category prior");
        contributions.Add(new($"Category: {categoryProfile.Name}", categoryResidualPercent, normalizedBaseDifficulty * (categoryResidualPercent / 100d)));

        if (inputs.HasSilentFailureRisk)
        {
            guardrailFactors.Add($"Silent-failure risk multiplies the critical share of failures by {calibrationProfile.SilentFailureCriticalShareMultiplier:0.##}.");
        }

        if (inputs.HasDeterministicValidation)
        {
            guardrailFactors.Add($"Deterministic validation multiplies the modeled critical-failure rate by {calibrationProfile.DeterministicValidationCriticalMultiplier:0.##}.");
        }

        if (inputs.CustomerFacing)
        {
            guardrailFactors.Add($"Customer-facing exposure multiplies the critical share of failures by {calibrationProfile.CustomerFacingCriticalShareMultiplier:0.##}.");
        }

        if (inputs.HumanApprovalForHighRiskActions)
        {
            guardrailFactors.Add($"Human approval multiplies the modeled critical-failure rate by {calibrationProfile.HumanApprovalCriticalMultiplier:0.##}.");
        }

        ApplyCategoryAdjustments(inputs, categoryProfile, guardrailFactors, ref criticalFailureExposureMultiplier, calibrationProfile);

        var preClampDifficulty = difficulty;
        difficulty = Math.Clamp(difficulty, 0, 100);
        var tauKey = inputs.DifficultySensitivity.ToString().ToLowerInvariant();
        var tau = calibrationProfile.Tau.GetValueOrDefault(tauKey, TauBySensitivity.GetValueOrDefault(inputs.DifficultySensitivity, 5));
        var effectiveTau = EffectiveTau(tau, difficulty, calibrationProfile);
        var attempts = inputs.RetriesAllowed ? Math.Clamp(inputs.MaxAttempts, 1, 5) : 1;
        var targetSuccess = Math.Clamp(inputs.RequiredSuccessRate / 100d, 0, 1);
        var allowedCriticalFailure = Math.Clamp(inputs.AllowedCriticalFailureRate / 100d, 0, 1);
        var workloadCostMultiplier = WorkloadCostEstimator.Estimate(inputs);
        var manualCostMultiplier = Math.Max(0, inputs.CostMultiplier);
        var effectiveCostMultiplier = workloadCostMultiplier * manualCostMultiplier;

        var usesCalibrationOverrides = calibrationSettings?.HasOverrides ?? false;
        var results = (await modelCatalog.GetLatestModelData())
            .Select(model => AnalyzeModel(
                model, inputs, difficulty, effectiveTau, attempts, targetSuccess, allowedCriticalFailure,
                criticalFailureExposureMultiplier, manualCostMultiplier, workloadCostMultiplier,
                effectiveCostMultiplier, calibrationProfile, usesCalibrationOverrides))
            .OrderByDescending(x => x.IsEligible)
            .ThenByDescending(x => x.ExpectedValuePerThousandTasksUsd)
            .ThenByDescending(x => x.EffectiveSuccessRate)
            .ThenBy(x => x.DirectCostPerThousandTasksUsd)
            .ToList();

        var eligible = results.Where(x => x.IsEligible).ToList();

        return new AnalysisSummary
        {
            Catalog = modelCatalog.Provenance,
            CostFitCompatibilityWarning = WorkloadCostEstimator.CompatibilityWarning(modelCatalog.Provenance),
            RequiredSuccessRate = targetSuccess,
            AllowedCriticalFailureRate = allowedCriticalFailure,
            BaseDifficulty = normalizedBaseDifficulty,
            PreClampDifficulty = preClampDifficulty,
            EquivalentRawIntelligence = InvertIntelligenceCurve(difficulty, calibrationProfile),
            DifficultyContributions = contributions,
            CalibrationProfileVersion = calibrationProfile.ProfileVersion,
            CalibrationProfileHash = calibrationProfile.ProfileHash,
            UsesCalibrationOverrides = usesCalibrationOverrides,
            UsedCalibrationFallback = calibrationSettings?.UsedFallback ?? false,
            CalibrationWarning = calibrationSettings?.Warning,
            EffectiveDifficulty = difficulty,
            Tau = effectiveTau,
            ManualCostMultiplier = manualCostMultiplier,
            WorkloadCostMultiplier = workloadCostMultiplier,
            EffectiveCostMultiplier = effectiveCostMultiplier,
            DifficultyFactors = difficultyFactors,
            GuardrailFactors = guardrailFactors,
            Results = results,
            EligibleResults = eligible,
            BestExpectedValue = eligible.OrderByDescending(x => x.ExpectedValuePerThousandTasksUsd).FirstOrDefault(),
            CheapestEligible = eligible.OrderBy(x => x.DirectCostPerThousandTasksUsd).FirstOrDefault(),
            HighestQualityEligible = eligible.OrderByDescending(x => x.EffectiveSuccessRate).FirstOrDefault(),
            BestSuccessPerDollar = eligible.OrderByDescending(x => x.SuccessPerDollar).FirstOrDefault()
        };
    }

    private static RecommendationResult AnalyzeModel(
        ModelProfile model,
        UseCaseInputs inputs,
        double difficulty,
        double tau,
        int attempts,
        double targetSuccess,
        double allowedCriticalFailure,
        double criticalFailureExposureMultiplier,
        double manualCostMultiplier,
        double workloadCostMultiplier,
        double effectiveCostMultiplier,
        CalibrationProfile profile,
        bool usesCalibrationOverrides)
    {
        var reasons = new List<string>();
        const double batchSize = TaskBatchSize;

        // Specialized indices are evidence only; their scales have not been calibrated to this curve.
        var rawCapabilityScore = model.CapabilityIndexFor(inputs.TaskCategory);
        var capabilityIndexName = model.CapabilityIndexNameFor(inputs.TaskCategory);
        var adjustedIntelligence = profile.AdjustedIntelligence(rawCapabilityScore);

        // CHANGED: success is now the product of two independent hurdles. The sigmoid models the
        // capability hurdle (can the model do the task at all); BaseErrorFloorRate models the
        // systematic hurdle (refusals, formatting flukes, infrastructure errors) that is
        // independent of difficulty and does not shrink with retries. Previously the sigmoid alone
        // could promise 99.9999% success on easy tasks and sail through a 99.5% required-success
        // gate that no real deployment clears.
        var capabilitySuccess = Math.Clamp(Sigmoid((adjustedIntelligence - difficulty) / tau), 0.000001, 0.999999);
        var singleAttemptSuccess = (1 - profile.ErrorFloor) * capabilitySuccess;

        // Retries recover only correlated capability failures; the systematic floor survives them.
        var effectiveSuccess = (1 - profile.ErrorFloor) * (1 - Math.Pow(1 - capabilitySuccess, EffectiveIndependentAttempts(attempts, profile)));
        effectiveSuccess = Math.Clamp(effectiveSuccess, 0.000001, 0.999999);

        // Headroom above the difficulty bar, in [-0.5, +0.5). Drives the quality tilt on the
        // upside (realized good-share) and, mirrored, the critical-share tilt on the downside.
        var qualityHeadroom = singleAttemptSuccess - 0.5;

        // CHANGED: expected attempts now come from the same correlated-retry model as
        // effectiveSuccess. Previously this used the independent geometric formula, which
        // understates attempts for weak models (a model that failed a hard task tends to fail the
        // retry on the same task), so the ledger charged optimistic cost against
        // correlation-discounted success -- two different retry models on the two sides.
        var expectedAttempts = ExpectedAttempts(capabilitySuccess, attempts, profile);
        var baseModelCost = model.CostPerAaTaskUsd.GetValueOrDefault() * effectiveCostMultiplier;
        var expectedModelCost = model.HasCostData ? baseModelCost * expectedAttempts * batchSize : double.NaN;
        var expectedReviewCost = Math.Max(0, inputs.HumanReviewCostUsd) * batchSize;
        var expectedRetryOverhead = Math.Max(0, expectedAttempts - 1) * Math.Max(0, inputs.OperationalRetryCostUsd) * batchSize;
        var expectedTotalDirectCost = model.HasCostData
            ? expectedModelCost + expectedReviewCost + expectedRetryOverhead
            : double.NaN;

        var criticalFailureShare = Math.Clamp(inputs.CriticalFailureShareOfFailures / 100d, 0, 1);

        // NEW: downside mirror of the quality tilt. Negative headroom (marginal model) raises the
        // critical share of failures, positive headroom lowers it; see CriticalShareDifficultyTilt.
        // Applied to the user's base assumption before the detection multipliers.
        criticalFailureShare = Math.Clamp(criticalFailureShare - qualityHeadroom * profile.CriticalShareDifficultyTilt, 0, 1);

        if (inputs.HasSilentFailureRisk)
        {
            criticalFailureShare = Math.Min(1, criticalFailureShare * profile.SilentFailureCriticalShareMultiplier);
        }

        if (inputs.CustomerFacing)
        {
            criticalFailureShare = Math.Min(1, criticalFailureShare * profile.CustomerFacingCriticalShareMultiplier);
        }

        var criticalFailureRate = (1 - effectiveSuccess) * criticalFailureShare * criticalFailureExposureMultiplier;

        if (inputs.HasDeterministicValidation)
        {
            criticalFailureRate *= profile.DeterministicValidationCriticalMultiplier;
        }

        if (inputs.HumanApprovalForHighRiskActions)
        {
            criticalFailureRate *= profile.HumanApprovalCriticalMultiplier;
        }

        // CHANGED: cap the critical rate at the total failure mass. With the share saturated at 1
        // (silent-failure multiplier) and an exposure multiplier above 1 (e.g. the 1.35 agentic
        // term), the product could previously exceed (1 - effectiveSuccess), charging a model 135%
        // of its failures as critical -- inflating EV penalties, expected critical-failure loss, and the
        // eligibility check beyond probability semantics. A model cannot fail critically more
        // often than it fails. Applied after every multiplier.
        criticalFailureRate = Math.Min(criticalFailureRate, 1 - effectiveSuccess);

        var costPerSuccessfulTask = model.HasCostData ? expectedTotalDirectCost / effectiveSuccess : double.NaN;
        var successPerDollar = model.HasCostData ? effectiveSuccess / Math.Max(expectedTotalDirectCost, 0.000001) * batchSize : 0;

        // Benchmark first-answer time is a proxy, not a workload measurement. Only expected
        // attempts scale it; the cost fit has no evidence for latency scaling. Missing priced
        // latency makes EV unknown and excludes the model. Unpriced latency charges zero.
        var expectedLatencySeconds = model.HasLatencyData
            ? model.MeanTimeToFirstAnswerTokenSeconds!.Value * expectedAttempts
            : double.NaN;
        var expectedLatencyCost = model.HasLatencyData
            ? expectedLatencySeconds * Math.Max(0, inputs.LatencyCostPerSecondUsd) * batchSize
            : double.NaN;
        var latencyCostCharged = inputs.LatencyCostPerSecondUsd > 0 ? expectedLatencyCost : 0d;

        // Partial credit on the upside, mirroring the failure split below. A pass is subdivided into
        // a fully-correct "good" outcome (full value) and a degraded-but-acceptable one (reduced
        // value). The good-share is the user's base assumption tilted by this model's headroom above
        // the bar: singleAttemptSuccess - 0.5 lands in [-0.5, +0.5], so a comfortable model realizes
        // more good outcomes than a marginal one with the same pass rate. This is what makes the
        // feature move rankings rather than scale every model identically. The two configured values
        // are dollars per 1,000 outcomes of their respective success tier. Acceptable value is floored
        // at 0 and not allowed to exceed the good value (acceptable is by definition no better than
        // good); the resulting blend is dollars per 1,000 successful outcomes.
        var baseGoodShare = Math.Clamp(inputs.GoodOutcomeShareOfSuccesses / 100d, 0, 1);
        var realizedGoodShare = Math.Clamp(baseGoodShare + qualityHeadroom * profile.QualityShareDifficultyTilt, 0, 1);
        var goodValuePerThousandSuccesses = Math.Max(0, inputs.BusinessValuePerThousandSuccessesUsd);
        var acceptableValuePerThousandSuccesses = Math.Clamp(
            inputs.AcceptableValuePerThousandSuccessesUsd,
            0,
            goodValuePerThousandSuccesses);
        var blendedValuePerThousandSuccesses =
            goodValuePerThousandSuccesses * realizedGoodShare
            + acceptableValuePerThousandSuccesses * (1 - realizedGoodShare);

        // Expected value retains the asymmetric framing: business value of a success minus direct
        // cost minus latency cost minus the cost of failure. Failure cost is now split: the critical
        // share is charged per incident at FailureCostUsd (the expensive tail), while the remaining
        // benign share is charged from a dollars-per-1,000-failures input. criticalFailureRate already
        // carries every guardrail multiplier (silent-failure, deterministic validation, human approval,
        // the category exposure terms), so those controls now move EV directly, not just the advisory
        // downside metric. The benign rate is whatever failure mass is left after the critical part;
        // the cap on criticalFailureRate above guarantees this is non-negative, so the Max(0, ...) is
        // belt-and-suspenders. Since the analysis batch is 1,000 tasks, a per-1,000 outcome amount is
        // prorated directly by its outcome rate rather than multiplied by batchSize again.
        var benignFailureRate = Math.Max(0, (1 - effectiveSuccess) - criticalFailureRate);
        var expectedCriticalFailureCost = model.HasCostData
            ? Math.Max(0, inputs.FailureCostUsd) * criticalFailureRate * batchSize
            : double.NaN;
        var expectedBenignFailureCost = model.HasCostData
            ? Math.Max(0, inputs.BenignFailureCostPerThousandFailuresUsd) * benignFailureRate
            : double.NaN;

        var economics = new EconomicBreakdown(
            goodValuePerThousandSuccesses * effectiveSuccess * realizedGoodShare,
            acceptableValuePerThousandSuccesses * effectiveSuccess * (1 - realizedGoodShare),
            expectedModelCost, expectedReviewCost, expectedRetryOverhead, latencyCostCharged,
            expectedCriticalFailureCost, expectedBenignFailureCost);
        var expectedValue = economics.NetValue;

        if (!model.HasCostData)
        {
            reasons.Add("No benchmark cost-per-task value is available for this model.");
        }

        if (effectiveSuccess < targetSuccess)
        {
            reasons.Add($"Estimated success {effectiveSuccess:P1} is below required success {targetSuccess:P1}.");
        }

        if (criticalFailureRate > allowedCriticalFailure)
        {
            reasons.Add($"Estimated critical-failure rate {criticalFailureRate:P2} is above allowed rate {allowedCriticalFailure:P2}.");
        }

        // NEW: latency handling. Latency only matters to eligibility when the user has actually
        // priced it (cost per second) or capped it (finite ceiling). When neither is set, latency is
        // ignored entirely and missing data is harmless.
        var latencyIsActive = inputs.LatencyCostPerSecondUsd > 0
            || !double.IsPositiveInfinity(inputs.MaxAcceptableLatencySeconds);

        if (latencyIsActive && !model.HasLatencyData)
        {
            // A data gap must not become a competitive advantage. If latency is priced or gated and
            // we cannot measure this model's latency, exclude it the same way a model with no cost
            // data is excluded -- rather than scoring it as instantaneous and free.
            reasons.Add("No first-answer timing is available for this model, so it cannot be evaluated against the latency cost or limit.");
        }
        else if (model.HasLatencyData
            && !double.IsPositiveInfinity(inputs.MaxAcceptableLatencySeconds)
            && expectedLatencySeconds > inputs.MaxAcceptableLatencySeconds)
        {
            reasons.Add($"Estimated first-answer wait {expectedLatencySeconds:n1}s exceeds the maximum acceptable {inputs.MaxAcceptableLatencySeconds:n1}s.");
        }

        var isEligible = reasons.Count == 0;
        var recommendationReason = BuildRecommendationReason(expectedValue, effectiveSuccess, expectedTotalDirectCost, costPerSuccessfulTask, criticalFailureRate, isEligible, reasons);

        return new RecommendationResult
        {
            FullSuccessBenefitPerThousandTasksUsd = economics.FullSuccessBenefit,
            AcceptableSuccessBenefitPerThousandTasksUsd = economics.AcceptableSuccessBenefit,
            LatencyIsPriced = inputs.LatencyCostPerSecondUsd > 0,
            CalibrationProfileVersion = profile.ProfileVersion,
            CalibrationProfileHash = profile.ProfileHash,
            UsesCalibrationOverrides = usesCalibrationOverrides,
            Model = model,
            CapabilityIndexName = capabilityIndexName,
            RawCapabilityScore = rawCapabilityScore,
            EffectiveDifficulty = difficulty,
            Tau = tau,
            AdjustedIntelligence = adjustedIntelligence,
            SingleAttemptSuccessRate = singleAttemptSuccess,
            EffectiveSuccessRate = effectiveSuccess,
            CriticalFailureRate = criticalFailureRate,
            Attempts = attempts,
            ExpectedAttempts = expectedAttempts,
            ManualCostMultiplier = manualCostMultiplier,
            WorkloadCostMultiplier = workloadCostMultiplier,
            EffectiveCostMultiplier = effectiveCostMultiplier,
            ModelCostPerThousandTasksUsd = expectedModelCost,
            ReviewCostPerThousandTasksUsd = expectedReviewCost,
            RetryCostPerThousandTasksUsd = expectedRetryOverhead,
            DirectCostPerThousandTasksUsd = expectedTotalDirectCost,
            CostPerThousandSuccessfulTasksUsd = costPerSuccessfulTask,
            RealizedGoodOutcomeShare = realizedGoodShare,
            BlendedValuePerThousandSuccessesUsd = blendedValuePerThousandSuccesses,
            ExpectedValuePerThousandTasksUsd = expectedValue,
            CriticalFailureLossPerThousandTasksUsd = expectedCriticalFailureCost,
            BenignFailureLossPerThousandTasksUsd = expectedBenignFailureCost,
            ExpectedLatencySeconds = expectedLatencySeconds,
            LatencyCostPerThousandTasksUsd = expectedLatencyCost,
            SuccessPerDollar = successPerDollar,
            IsEligible = isEligible,
            ExclusionReasons = reasons,
            RecommendationReason = recommendationReason
        };
    }

    /// <summary>Converts modeled capability points back to the published index axis.</summary>
    public static double InvertIntelligenceCurve(double adjusted, CalibrationProfile profile)
    {
        if (!double.IsFinite(adjusted) || adjusted < 0) throw new ArgumentOutOfRangeException(nameof(adjusted));
        double rawLower = 0, adjustedLower = 0;
        foreach (var segment in profile.CurveSegments)
        {
            var upper = segment.Upper ?? double.PositiveInfinity;
            var adjustedUpper = adjustedLower + (upper - rawLower) * segment.Slope;
            if (adjusted <= adjustedUpper) return rawLower + (adjusted - adjustedLower) / segment.Slope;
            rawLower = upper;
            adjustedLower = adjustedUpper;
        }
        throw new InvalidOperationException("Capability curve has no terminal segment.");
    }

    /// <summary>
    /// Scales the configured tau by the local slope of the intelligence curve at the task
    /// difficulty, so a sensitivity setting means the same thing in raw-index terms across the whole
    /// range. Without this, the 3x top-end slope makes every curve three times sharper for frontier
    /// models than for weak ones, and the Soft/Normal/Sharp settings stop being comparable.
    /// </summary>
    private static double EffectiveTau(double configuredTau, double difficulty, CalibrationProfile profile)
    {
        var slope = LocalCurveSlope(difficulty, profile);
        return configuredTau * Math.Max(slope, 0.0001);
    }

    /// <summary>
    /// Returns the slope of the configured intelligence curve at a given point on the (already
    /// adjusted) difficulty axis. Difficulty lives on the adjusted scale, so we find the segment
    /// whose modeled span contains it and return that segment's slope.
    /// </summary>
    private static double LocalCurveSlope(double adjustedPoint, CalibrationProfile profile)
    {
        var adjustedLower = 0d;
        var rawLower = 0d;

        foreach (var segment in profile.CurveSegments)
        {
            var upper = segment.Upper ?? double.PositiveInfinity;
            var rawSpan = upper - rawLower;
            var adjustedUpper = double.IsPositiveInfinity(rawSpan) ? double.PositiveInfinity : adjustedLower + rawSpan * segment.Slope;

            if (adjustedPoint <= adjustedUpper || double.IsPositiveInfinity(adjustedUpper))
            {
                return segment.Slope;
            }

            adjustedLower = adjustedUpper;
            rawLower = upper;
        }

        return profile.CurveSegments[^1].Slope;
    }

    /// <summary>
    /// Discounts retry attempts beyond the first to reflect failure correlation: a model that fails
    /// a given hard task tends to fail the retry on the *same* task. The naive
    /// 1 - failure^attempts formula treats attempts as independent, which is optimistic exactly where
    /// retries help least. We convert N nominal attempts into a smaller number of effective
    /// independent attempts.
    /// </summary>
    private static double EffectiveIndependentAttempts(int attempts, CalibrationProfile profile)
    {
        if (attempts <= 1)
        {
            return 1;
        }

        // Each additional attempt contributes with diminishing independence. RetryCorrelationDecay
        // = 0.6 means the 2nd attempt is worth 0.6 of an independent try, the 3rd 0.36, etc. The
        // same constant drives ExpectedAttempts so success and cost share one retry model.
        var effective = 1d;
        var weight = 1d;
        for (var i = 1; i < attempts; i++)
        {
            weight *= profile.RetryCorrelationDecay;
            effective += weight;
        }

        return effective;
    }

    private static void AddPercentAdjustment<TEnum>(
        List<string> notes,
        string label,
        TEnum selected,
        IReadOnlyDictionary<TEnum, double> adjustments,
        double baseDifficulty,
        ref double difficulty,
        List<DifficultyContribution> contributions)
        where TEnum : struct, Enum
    {
        if (!adjustments.TryGetValue(selected, out var adjustment))
        {
            return;
        }

        var delta = baseDifficulty * (adjustment / 100d);
        difficulty += delta;
        contributions.Add(new(label, adjustment, delta));
        notes.Add($"{label}: {selected.DisplayName()} ({adjustment:+0.##;-0.##;0}% of base = {delta:+0.0;-0.0;0.0})");
    }

    private static double ApplyPercentDelta(List<string> notes, string label, double percent, double baseDifficulty, ref double difficulty, string? suffix = null)
    {
        var delta = baseDifficulty * (percent / 100d);
        difficulty += delta;
        var details = $"{percent:+0.##;-0.##;0}% of base = {delta:+0.0;-0.0;0.0}";
        notes.Add(string.IsNullOrWhiteSpace(suffix)
            ? $"{label}: {details}"
            : $"{label}: {details} {suffix}");
        return delta;
    }

    /// <summary>
    /// Attempts to resolve a category profile for the specified task category.
    /// </summary>
    public static bool TryGetTaskCategoryProfile(TaskCategoryOption category, out TaskCategoryProfile profile)
    {
        if (TaskCategoryProfiles.TryGetValue(category, out profile!))
        {
            return true;
        }

        profile = TaskCategoryProfiles[TaskCategoryOption.SimpleRag];
        return false;
    }

    /// <summary>
    /// Resolves a task category profile, falling back to the <see cref="TaskCategoryOption.SimpleRag"/> profile when needed.
    /// </summary>
    public static TaskCategoryProfile ResolveTaskCategoryProfile(TaskCategoryOption category)
    {
        TryGetTaskCategoryProfile(category, out var profile);
        return profile;
    }

    private static double GetCategoryResidualPercent(TaskCategoryProfile profile)
    {
        // CHANGED: the code-gen residual no longer special-cases deterministic validation. That
        // credit now lives solely on the critical-failure channel (see DeterministicValidation
        // constants), so it is not double-counted here. The category's intrinsic residual stands.
        return profile.BaseDifficultyPercentResidual;
    }

    private static double NormalizeBaseDifficulty(double selectedBaseDifficulty, TaskCategoryProfile profile, out string factor)
    {
        var normalized = Math.Clamp(selectedBaseDifficulty, 0, 100);
        factor = profile.DefaultBaseDifficulty is { } categoryBaseline
            ? $"Base difficulty: {normalized:0.0} (category preset baseline {categoryBaseline:0.0}; explicit user value is fully honored)"
            : $"Base difficulty: {normalized:0.0}";
        return normalized;
    }

    private static void ApplyCategoryAdjustments(
        UseCaseInputs inputs,
        TaskCategoryProfile profile,
        List<string> guardrailFactors,
        ref double criticalFailureExposureMultiplier,
        CalibrationProfile calibrationProfile)
    {
        switch (profile.Category)
        {
            case TaskCategoryOption.Extraction:
                if (inputs.RequiresStrictStructuredOutput && inputs.HasDeterministicValidation)
                {
                    // Retained: conditioned on strict schema *and* validation together, this is a
                    // distinct signal from the standalone validation flag, not a duplicate of it.
                    criticalFailureExposureMultiplier *= calibrationProfile.ExtractionStrictValidationCriticalMultiplier;
                    guardrailFactors.Add($"Strict extraction output with deterministic validation multiplies critical-failure exposure by {calibrationProfile.ExtractionStrictValidationCriticalMultiplier:0.##}.");
                }

                if (inputs.OutputConstraint == OutputConstraintOption.FreeText)
                {
                    guardrailFactors.Add("Extraction usually works best with structured output. Free text output weakens validation and makes this category selection less representative.");
                }

                break;

            case TaskCategoryOption.Summarization:
                if (!inputs.HasSilentFailureRisk)
                {
                    guardrailFactors.Add("Summaries often fail by omission or subtle distortion. Consider enabling silent-failure risk if factual drift would matter.");
                }

                break;

            case TaskCategoryOption.CodeGeneration:
                if (inputs.OutputConstraint == OutputConstraintOption.FreeText)
                {
                    guardrailFactors.Add("Code generation is usually better modeled as code or executable output than free text.");
                }

                break;

            case TaskCategoryOption.AgenticWorkflow:
                if (ToolAdjustments.TryGetValue(inputs.ToolUse, out var toolAdjustment) && toolAdjustment < ToolAdjustments[ToolUseOption.MultipleToolsWithValidation])
                {
                    guardrailFactors.Add("Agentic workflow is mismatched with the selected tool-use level. Recheck whether this task really involves multi-step tool orchestration.");
                }

                if (inputs is { ToolUse: ToolUseOption.AgenticWorkflowWithIrreversibleActions, HumanApprovalForHighRiskActions: false })
                {
                    criticalFailureExposureMultiplier *= 1.35;
                    guardrailFactors.Add("Irreversible agentic actions without human approval materially increase modeled critical-failure exposure.");
                }

                break;
        }
    }

    private static double Sigmoid(double x) => 1d / (1d + Math.Exp(-x));

    /// <summary>
    /// Expected number of attempts per task under the correlated-retry model, including the
    /// systematic error floor.
    /// </summary>
    /// <remarks>
    /// CHANGED. Previously the independent geometric formula (1 - failure^N) / p, which treated
    /// every retry as a fresh coin flip while <see cref="EffectiveIndependentAttempts"/> was
    /// already discounting the *success* of those same retries for correlation -- optimistic cost
    /// charged against pessimistic success, from two different retry models. Both sides of the
    /// ledger now share one model: the probability a task is still unresolved after k attempts is
    /// floor + (1 - floor) * capabilityFailure^E_k, where E_k is the effective number of
    /// independent attempts among the first k nominal ones (E_1 = 1, E_2 = 1 + decay, ...).
    /// Expected attempts is the sum of those survival probabilities over the allowed attempts,
    /// and 1 minus the final survival term is exactly the effectiveSuccess computed in
    /// AnalyzeModel. Correlated retries burn more attempts than independent ones, so this raises
    /// expected cost and latency for marginal models, consistent with their discounted success.
    /// </remarks>
    private static double ExpectedAttempts(double capabilitySuccess, int maxAttempts, CalibrationProfile profile)
    {
        capabilitySuccess = Math.Clamp(capabilitySuccess, 0.000001, 0.999999);
        var capabilityFailure = 1 - capabilitySuccess;

        var expected = 0d;
        var effectiveAttemptsSoFar = 0d;
        var nextAttemptWeight = 1d;

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            // Survival probability entering this attempt; the first term is always 1.
            expected += profile.ErrorFloor + (1 - profile.ErrorFloor) * Math.Pow(capabilityFailure, effectiveAttemptsSoFar);
            effectiveAttemptsSoFar += nextAttemptWeight;
            nextAttemptWeight *= profile.RetryCorrelationDecay;
        }

        return expected;
    }

    private static string BuildRecommendationReason(
        double expectedValue,
        double effectiveSuccess,
        double expectedTotalDirectCost,
        double costPerSuccessfulTask,
        double criticalFailureRate,
        bool isEligible,
        IReadOnlyList<string> reasons)
    {
        if (!isEligible)
        {
            return string.Join(" ", reasons);
        }

        return (expectedValue < 0 ? "Negative expected value under these assumptions. " : "") + $"Meets the hard constraints with {effectiveSuccess:P1} estimated success, {criticalFailureRate:P2} estimated critical-failure rate, {FormatCurrency(expectedTotalDirectCost)} expected direct cost per {TaskBatchSize:n0} tasks, {FormatCurrency(costPerSuccessfulTask)} cost per {TaskBatchSize:n0} successful tasks, and {FormatCurrency(expectedValue)} expected value per {TaskBatchSize:n0} tasks.";
    }

    /// <summary>
    /// Formats a currency value using the current culture and a magnitude-aware precision.
    /// </summary>
    public static string FormatCurrency(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return "n/a";
        }

        return value switch
        {
            >= 1000 or <= -1000 => value.ToString("$#,0", System.Globalization.CultureInfo.CurrentCulture),
            >= 100 or <= -100 => value.ToString("$#,0.0", System.Globalization.CultureInfo.CurrentCulture),
            _ => value.ToString("$0.00", System.Globalization.CultureInfo.CurrentCulture)
        };
    }
}
