namespace AAInteractiveValueAnalyzer.Client.Models;

public sealed class RecommendationResult
{
    // Explicit batch units; legacy property names remain compatible with saved consumers.
    public double ExpectedValuePerThousandTasksUsd { get => ExpectedValuePerTaskUsd; init => ExpectedValuePerTaskUsd = value; }
    public double ModelCostPerThousandTasksUsd { get => ExpectedModelCostUsd; init => ExpectedModelCostUsd = value; }
    public double ReviewCostPerThousandTasksUsd { get => ExpectedReviewCostUsd; init => ExpectedReviewCostUsd = value; }
    public double RetryCostPerThousandTasksUsd { get => ExpectedRetryOverheadUsd; init => ExpectedRetryOverheadUsd = value; }
    public double DirectCostPerThousandTasksUsd { get => ExpectedTotalDirectCostUsd; init => ExpectedTotalDirectCostUsd = value; }
    public double CostPerThousandSuccessfulTasksUsd { get => CostPerSuccessfulTaskUsd; init => CostPerSuccessfulTaskUsd = value; }
    public double LatencyCostPerThousandTasksUsd { get => ExpectedLatencyCostUsd; init => ExpectedLatencyCostUsd = value; }
    public double CriticalFailureLossPerThousandTasksUsd { get => ExpectedCriticalFailureCostUsd; init => ExpectedCriticalFailureCostUsd = value; }
    public double BenignFailureLossPerThousandTasksUsd { get => ExpectedBenignFailureCostUsd; init => ExpectedBenignFailureCostUsd = value; }
    public double FullSuccessBenefitPerThousandTasksUsd { get; init; }
    public double AcceptableSuccessBenefitPerThousandTasksUsd { get; init; }
    public bool LatencyIsPriced { get; init; }
    public OutcomeBreakdown Outcomes => new(EffectiveSuccessRate * RealizedGoodOutcomeShare,
        EffectiveSuccessRate * (1 - RealizedGoodOutcomeShare),
        Math.Max(0, 1 - EffectiveSuccessRate - CriticalFailureRate), CriticalFailureRate);
    public EconomicBreakdown Economics => new(FullSuccessBenefitPerThousandTasksUsd, AcceptableSuccessBenefitPerThousandTasksUsd,
        ModelCostPerThousandTasksUsd, ReviewCostPerThousandTasksUsd, RetryCostPerThousandTasksUsd,
        LatencyIsPriced ? LatencyCostPerThousandTasksUsd : 0,
        CriticalFailureLossPerThousandTasksUsd, BenignFailureLossPerThousandTasksUsd);
    public bool HasNegativeExpectedValue => ExpectedValuePerThousandTasksUsd < 0;
    public string CalibrationProfileVersion { get; init; } = string.Empty;
    public string CalibrationProfileHash { get; init; } = string.Empty;
    public bool UsesCalibrationOverrides { get; init; }
    public required ModelProfile Model { get; init; }
    public required string CapabilityIndexName { get; init; }
    public double RawCapabilityScore { get; init; }
    public double EffectiveDifficulty { get; init; }
    public double Tau { get; init; }
    public double AdjustedIntelligence { get; init; }
    public double SingleAttemptSuccessRate { get; init; }
    public double EffectiveSuccessRate { get; init; }
    public double CriticalFailureRate { get; init; }
    public int Attempts { get; init; }
    public double ExpectedAttempts { get; init; }
    public double ManualCostMultiplier { get; init; }
    public double WorkloadCostMultiplier { get; init; }
    public double EffectiveCostMultiplier { get; init; }
    public double ExpectedModelCostUsd { get; init; }
    public double ExpectedReviewCostUsd { get; init; }
    public double ExpectedRetryOverheadUsd { get; init; }
    public double ExpectedTotalDirectCostUsd { get; init; }
    public double CostPerSuccessfulTaskUsd { get; init; }
    public double RealizedGoodOutcomeShare { get; init; }
    /// <summary>Realized business value per 1,000 successes after blending good and acceptable outcomes.</summary>
    public double BlendedValuePerThousandSuccessesUsd { get; init; }

    /// <summary>Expected value for the engine's 1,000-task analysis batch.</summary>
    public double ExpectedValuePerTaskUsd { get; init; }

    public double ExpectedCriticalFailureCostUsd { get; init; }
    public double ExpectedBenignFailureCostUsd { get; init; }
    /// <summary>Compatibility alias: this is expected loss, not a worst-case bound.</summary>
    public double WorstCaseFailureCostUsd { get => ExpectedCriticalFailureCostUsd; init => ExpectedCriticalFailureCostUsd = value; }
    public double ExpectedLatencySeconds { get; init; }
    public double ExpectedLatencyCostUsd { get; init; }
    public double SuccessPerDollar { get; init; }
    public bool IsEligible { get; init; }
    public IReadOnlyList<string> ExclusionReasons { get; init; } = [];
    public string RecommendationReason { get; init; } = string.Empty;
}

public sealed class AnalysisSummary
{
    public CatalogProvenance Catalog { get; init; } = CatalogProvenance.Unknown;
    public string CostFitCompatibilityWarning { get; init; } = string.Empty;
    public double RequiredSuccessRate { get; init; }
    public double AllowedCriticalFailureRate { get; init; }
    public double BaseDifficulty { get; init; }
    public double PreClampDifficulty { get; init; }
    public double EquivalentRawIntelligence { get; init; }
    public IReadOnlyList<DifficultyContribution> DifficultyContributions { get; init; } = [];
    public bool AllEligibleModelsHaveNegativeValue => EligibleResults.Count > 0 && EligibleResults.All(x => x.HasNegativeExpectedValue);
    public ModelEconomicComparison? CompareWithCheapest(RecommendationResult selected) =>
        CheapestEligible is { } baseline ? ModelEconomicComparison.Between(selected, baseline) : null;

    public string CalibrationProfileVersion { get; init; } = string.Empty;
    public string CalibrationProfileHash { get; init; } = string.Empty;
    public bool UsesCalibrationOverrides { get; init; }
    public bool UsedCalibrationFallback { get; init; }
    public string? CalibrationWarning { get; init; }
    public double EffectiveDifficulty { get; init; }
    public double Tau { get; init; }
    public double ManualCostMultiplier { get; init; }
    public double WorkloadCostMultiplier { get; init; }
    public double EffectiveCostMultiplier { get; init; }
    public IReadOnlyList<string> DifficultyFactors { get; init; } = [];
    public IReadOnlyList<string> GuardrailFactors { get; init; } = [];
    public IReadOnlyList<RecommendationResult> Results { get; init; } = [];
    public IReadOnlyList<RecommendationResult> EligibleResults { get; init; } = [];
    public RecommendationResult? BestExpectedValue { get; init; }
    public RecommendationResult? CheapestEligible { get; init; }
    public RecommendationResult? HighestQualityEligible { get; init; }
    public RecommendationResult? BestSuccessPerDollar { get; init; }
}
