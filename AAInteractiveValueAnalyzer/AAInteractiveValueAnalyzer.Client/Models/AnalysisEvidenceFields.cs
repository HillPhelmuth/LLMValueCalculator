using System.Globalization;

namespace AAInteractiveValueAnalyzer.Client.Models;

/// <summary>Shared evidence fields for model details and CSV; amounts use explicit batch units.</summary>
public static class AnalysisEvidenceFields
{
    private static string Number(double? value) => value is { } number && double.IsFinite(number)
        ? number.ToString("0.######", CultureInfo.InvariantCulture) : "n/a";

    public static IEnumerable<KeyValuePair<string, string>> ForDisplay(AnalysisSummary summary, RecommendationResult result) =>
        For(summary, result).Select(field =>
        {
            var numeric = field.Key.Contains("USD/") || field.Key.Contains("%") || field.Key.Contains("points")
                || field.Key.Contains("index (") || field.Key == "Equivalent published index at curve midpoint";
            return numeric && double.TryParse(field.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? new KeyValuePair<string, string>(field.Key, number.ToString("N2", CultureInfo.CurrentCulture)) : field;
        });

    public static IReadOnlyList<KeyValuePair<string, string>> For(AnalysisSummary summary, RecommendationResult? result)
    {
        var outcomes = result?.Outcomes;
        var economics = result?.Economics;
        var comparison = result is null ? null : summary.CompareWithCheapest(result);
        return
        [
            new("General intelligence index (published)", Number(result?.Model.IntelligenceIndex)),
            new("Coding index (evidence only)", Number(result?.Model.CodingIndex)),
            new("Agentic index (evidence only)", Number(result?.Model.AgenticIndex)),
            new("Full success (% of all tasks)", Number(outcomes?.FullSuccess * 100)),
            new("Acceptable success (% of all tasks)", Number(outcomes?.AcceptableSuccess * 100)),
            new("Benign failure (% of all tasks)", Number(outcomes?.BenignFailure * 100)),
            new("Critical failure (% of all tasks)", Number(outcomes?.CriticalFailure * 100)),
            new("Full success benefit (USD/1,000 tasks)", Number(economics?.FullSuccessBenefit)),
            new("Acceptable success benefit (USD/1,000 tasks)", Number(economics?.AcceptableSuccessBenefit)),
            new("Gross expected benefit (USD/1,000 tasks)", Number(economics?.GrossBenefit)),
            new("Total economic cost (USD/1,000 tasks)", Number(economics?.TotalCost)),
            new("Reconciled net value (USD/1,000 tasks)", Number(economics?.NetValue)),
            new("Cheapest eligible comparison model", comparison?.BaselineModel ?? "No eligible model"),
            new("Additional direct spend (USD/1,000 tasks)", Number(comparison?.AdditionalDirectSpend)),
            new("Additional expected benefit (USD/1,000 tasks)", Number(comparison?.AdditionalBenefit)),
            new("Change in failure loss (USD/1,000 tasks)", Number(comparison?.ChangeInFailureLoss)),
            new("Additional latency cost (USD/1,000 tasks)", Number(comparison?.AdditionalLatencyCost)),
            new("Net value difference (USD/1,000 tasks)", Number(comparison?.NetValueDifference)),
            new("Required success (%)", Number(summary.RequiredSuccessRate * 100)),
            new("Base difficulty (modeled points)", Number(summary.BaseDifficulty)),
            new("Pre-clamp difficulty (modeled points)", Number(summary.PreClampDifficulty)),
            new("Final difficulty (modeled points)", Number(summary.EffectiveDifficulty)),
            new("Equivalent published index at curve midpoint", Number(summary.EquivalentRawIntelligence)),
            new("Catalog source", summary.Catalog.Source),
            new("Catalog retrieved at UTC", summary.Catalog.RetrievedAtUtc?.ToString("O") ?? "Unknown"),
            new("Catalog snapshot SHA-256", summary.Catalog.SnapshotIdentity),
            new("Catalog benchmark version", summary.Catalog.BenchmarkVersionDisplay),
            new("Catalog fallback", summary.Catalog.IsFallback ? "Yes" : "No"),
            new("Cost-fit compatibility", summary.CostFitCompatibilityWarning),
            new("Calibration profile", summary.CalibrationProfileVersion),
            new("Calibration hash", summary.CalibrationProfileHash),
            new("Calibration overrides", summary.UsesCalibrationOverrides ? "Yes" : "No")
        ];
    }
}
