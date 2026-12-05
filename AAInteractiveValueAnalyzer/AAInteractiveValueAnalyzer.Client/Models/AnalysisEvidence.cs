namespace AAInteractiveValueAnalyzer.Client.Models;

public sealed record DifficultyContribution(string Label, double PercentOfBase, double Points);

public sealed record CatalogProvenance(
    string Source,
    DateTimeOffset? RetrievedAtUtc,
    string SnapshotIdentity,
    string? BenchmarkVersion,
    bool IsFallback)
{
    public static CatalogProvenance Unknown { get; } = new("Not loaded", null, "Unknown", null, false);
    public string BenchmarkVersionDisplay => BenchmarkVersion ?? "Unknown (not supplied by source)";
}

/// <summary>Mutually exclusive terminal outcomes, expressed as fractions of all tasks.</summary>
public sealed record OutcomeBreakdown(double FullSuccess, double AcceptableSuccess, double BenignFailure, double CriticalFailure);

/// <summary>All amounts are USD per 1,000 input tasks. Missing charged costs remain unknown.</summary>
public sealed record EconomicBreakdown(
    double FullSuccessBenefit, double AcceptableSuccessBenefit,
    double ModelCost, double ReviewCost, double RetryCost, double LatencyCost,
    double CriticalFailureLoss, double BenignFailureLoss)
{
    public double GrossBenefit => FullSuccessBenefit + AcceptableSuccessBenefit;
    public double DirectCost => ModelCost + ReviewCost + RetryCost;
    public double FailureLoss => CriticalFailureLoss + BenignFailureLoss;
    public double TotalCost => DirectCost + LatencyCost + FailureLoss;
    public double NetValue => GrossBenefit - TotalCost;
}

/// <summary>Selected model minus cheapest eligible model; positive costs mean additional expense.</summary>
public sealed record ModelEconomicComparison(
    string BaselineModel, double AdditionalDirectSpend, double AdditionalBenefit,
    double ChangeInFailureLoss, double AdditionalLatencyCost, double NetValueDifference)
{
    public static ModelEconomicComparison Between(RecommendationResult selected, RecommendationResult baseline) => new(
        baseline.Model.DisplayName,
        selected.Economics.DirectCost - baseline.Economics.DirectCost,
        selected.Economics.GrossBenefit - baseline.Economics.GrossBenefit,
        selected.Economics.FailureLoss - baseline.Economics.FailureLoss,
        selected.Economics.LatencyCost - baseline.Economics.LatencyCost,
        selected.Economics.NetValue - baseline.Economics.NetValue);
}
