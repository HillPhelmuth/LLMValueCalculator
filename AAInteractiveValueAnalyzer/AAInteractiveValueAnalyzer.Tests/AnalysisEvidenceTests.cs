using System.Net;
using System.Text.Json;
using AAInteractiveValueAnalyzer.Client.Models;
using AAInteractiveValueAnalyzer.Client.Services;
using Microsoft.JSInterop;
using Xunit;

namespace AAInteractiveValueAnalyzer.Tests;

public class AnalysisEvidenceTests
{
    private const string CatalogJson = """
        {"intelligence_index_version":"4.2", "data":[
          {"name":"Cheap", "evaluations":{"artificial_analysis_intelligence_index":20,"artificial_analysis_coding_index":99},
           "artificial_analysis_intelligence_index_cost":{"cost_per_task":{"total_cost":0.1}},
           "performance_v3":{"mean_time_to_first_answer_token_seconds":10}},
          {"name":"Strong", "evaluations":{"artificial_analysis_intelligence_index":40,"artificial_analysis_coding_index":1,"artificial_analysis_agentic_index":0},
           "artificial_analysis_intelligence_index_cost":{"cost_per_task":{"total_cost":1}},
           "performance_v3":{"mean_time_to_first_answer_token_seconds":20}},
          {"name":"Missing cost", "evaluations":{"artificial_analysis_intelligence_index":25}},
          {"name":"Missing latency", "evaluations":{"artificial_analysis_intelligence_index":0},
           "artificial_analysis_intelligence_index_cost":{"cost_per_task":{"total_cost":0.05}}}
        ]}
        """;

    private static HttpClient Client(string json = CatalogJson, HttpStatusCode status = HttpStatusCode.OK) =>
        new(new Handler(json, status)) { BaseAddress = new Uri("https://example.test/") };

    private static UseCaseInputs Inputs() => new()
    {
        TaskCategory = TaskCategoryOption.Other, BaseDifficulty = 30,
        ContextRequirement = ContextRequirementOption.None,
        ReasoningDepth = ReasoningDepthOption.SingleStepTransformation,
        Verifiability = VerifiabilityOption.DeterministicallyTestable,
        RequiredSuccessRate = 0, AllowedCriticalFailureRate = 100,
        HasSilentFailureRisk = false, HumanReviewCostUsd = 0.1,
        OperationalRetryCostUsd = 0.02, LatencyCostPerSecondUsd = 0.001
    };

    [Fact]
    public async Task OutcomesAndEconomicsReconcileAcrossModelsAndRetryPolicies()
    {
        using var client = Client();
        var engine = new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline);
        foreach (var attempts in new[] { 1, 2, 5 })
        {
            var inputs = Inputs(); inputs.MaxAttempts = attempts;
            var summary = await engine.Analyze(inputs);
            foreach (var result in summary.Results)
            {
                var o = result.Outcomes;
                Assert.Equal(1, o.FullSuccess + o.AcceptableSuccess + o.BenignFailure + o.CriticalFailure, 12);
                Assert.All(new[] { o.FullSuccess, o.AcceptableSuccess, o.BenignFailure, o.CriticalFailure }, rate => Assert.InRange(rate, 0, 1));
                if (!result.IsEligible) continue;
                var e = result.Economics;
                Assert.Equal(inputs.BusinessValuePerThousandSuccessesUsd * o.FullSuccess, e.FullSuccessBenefit, 10);
                Assert.Equal(inputs.AcceptableValuePerThousandSuccessesUsd * o.AcceptableSuccess, e.AcceptableSuccessBenefit, 10);
                Assert.Equal(e.GrossBenefit - e.DirectCost - e.LatencyCost - e.FailureLoss, result.ExpectedValuePerThousandTasksUsd, 10);
                Assert.Equal(result.ExpectedValuePerTaskUsd, result.ExpectedValuePerThousandTasksUsd);
                Assert.Equal(result.CriticalFailureLossPerThousandTasksUsd, result.WorstCaseFailureCostUsd);
                Assert.Equal(e.TotalCost, VisualizationChartData.CreateCostBreakdown(result).TotalEconomicCostUsd, 10);
                var delta = summary.CompareWithCheapest(result)!;
                Assert.Equal(delta.AdditionalBenefit - delta.AdditionalDirectSpend - delta.ChangeInFailureLoss - delta.AdditionalLatencyCost, delta.NetValueDifference, 10);
            }
            Assert.Equal(0, summary.CompareWithCheapest(summary.CheapestEligible!)!.NetValueDifference);
        }
    }

    [Fact]
    public async Task CostMultiplierCannotMakeLatencyFreeOrChangeSuccess()
    {
        using var client = Client();
        var engine = new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline);
        var inputs = Inputs(); inputs.CostMultiplier = 0;
        var zero = await engine.Analyze(inputs);
        inputs.CostMultiplier = 3;
        var costly = await engine.Analyze(inputs);
        foreach (var a in zero.Results.Where(x => x.Model.HasLatencyData))
        {
            var b = costly.Results.Single(x => x.Model.Name == a.Model.Name);
            Assert.Equal(a.SingleAttemptSuccessRate, b.SingleAttemptSuccessRate);
            Assert.Equal(a.EffectiveSuccessRate, b.EffectiveSuccessRate);
            Assert.Equal(a.ExpectedLatencySeconds, b.ExpectedLatencySeconds);
            Assert.Equal(a.LatencyCostPerThousandTasksUsd, b.LatencyCostPerThousandTasksUsd);
            Assert.Equal(a.Model.MeanTimeToFirstAnswerTokenSeconds!.Value * a.ExpectedAttempts, a.ExpectedLatencySeconds, 10);
            Assert.True(b.ModelCostPerThousandTasksUsd > a.ModelCostPerThousandTasksUsd);
        }
    }

    [Fact]
    public async Task NegativeValueDoesNotRemoveHighestQualityEligible()
    {
        using var client = Client();
        var inputs = Inputs(); inputs.BusinessValuePerThousandSuccessesUsd = 0; inputs.AcceptableValuePerThousandSuccessesUsd = 0;
        var summary = await new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline).Analyze(inputs);
        Assert.True(summary.AllEligibleModelsHaveNegativeValue);
        Assert.Equal("Strong", summary.HighestQualityEligible!.Model.Name);
        Assert.Contains("Negative expected value", summary.HighestQualityEligible.RecommendationReason);
    }

    [Fact]
    public async Task MissingDataIsRetainedAndNeverWinsByBeingFree()
    {
        using var client = Client();
        var engine = new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline);
        var inputs = Inputs();
        var summary = await engine.Analyze(inputs);
        var noCost = summary.Results.Single(x => x.Model.Name == "Missing cost");
        var noLatency = summary.Results.Single(x => x.Model.Name == "Missing latency");
        Assert.False(noCost.IsEligible);
        Assert.True(double.IsNaN(noCost.Economics.TotalCost));
        Assert.False(noLatency.IsEligible);
        Assert.True(double.IsNaN(noLatency.ExpectedValuePerThousandTasksUsd));
        inputs.LatencyCostPerSecondUsd = 0;
        summary = await engine.Analyze(inputs);
        noLatency = summary.Results.Single(x => x.Model.Name == "Missing latency");
        Assert.True(noLatency.IsEligible);
        Assert.True(double.IsNaN(noLatency.ExpectedLatencySeconds));
        Assert.Equal(0, noLatency.Economics.LatencyCost);
        inputs.MaxAcceptableLatencySeconds = 60;
        summary = await engine.Analyze(inputs);
        Assert.False(summary.Results.Single(x => x.Model.Name == "Missing latency").IsEligible);
        inputs.RequiredSuccessRate = 100;
        summary = await engine.Analyze(inputs);
        Assert.Empty(summary.EligibleResults);
        Assert.False(summary.AllEligibleModelsHaveNegativeValue);
        Assert.Null(summary.CompareWithCheapest(summary.Results[0]));
    }

    [Theory]
    [InlineData(0, 0)] [InlineData(10, 10)] [InlineData(24, 20)]
    [InlineData(42, 30)] [InlineData(64, 40)] [InlineData(90, 50)] [InlineData(120, 60)]
    public void CurveInversionUsesCorrectSegments(double adjusted, double raw) =>
        Assert.Equal(raw, RecommendationEngine.InvertIntelligenceCurve(adjusted, CalibrationProfile.Baseline), 12);

    [Fact]
    public async Task DifficultyBreakdownClampsAndUsesActiveOverrideCurve()
    {
        using var client = Client();
        var settings = new CalibrationSettingsService(new CalibrationProfileProvider(client), new EmptyJs());
        var draft = await settings.GetDraftAsync(TestContext.Current.CancellationToken);
        await settings.ApplyAsync(draft with { CurveBreakpoints = [10], CurveSlopes = [1, 2] }, TestContext.Current.CancellationToken);
        var engine = new RecommendationEngine(new ModelCatalog(client), settings);
        var inputs = Inputs(); inputs.BaseDifficulty = 100; inputs.ReasoningDepth = ReasoningDepthOption.DeepConditional;
        var summary = await engine.Analyze(inputs);
        Assert.Equal(118, summary.PreClampDifficulty, 10);
        Assert.Equal(summary.PreClampDifficulty, summary.BaseDifficulty + summary.DifficultyContributions.Sum(x => x.Points), 10);
        Assert.Equal(100, summary.EffectiveDifficulty);
        Assert.Equal(55, summary.EquivalentRawIntelligence);
        Assert.Equal(2, engine.ActiveProfile.CurveSegments[1].Slope);
        Assert.True(summary.UsesCalibrationOverrides);
        inputs.BaseDifficulty = -10;
        summary = await engine.Analyze(inputs);
        Assert.Equal(0, summary.BaseDifficulty);
        Assert.Equal(0, summary.EffectiveDifficulty);
    }

    [Fact]
    public async Task PublishedSpecializedScoresAndInformationalFlagsDoNotAlterSuccess()
    {
        using var client = Client();
        var engine = new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline);
        var inputs = Inputs(); inputs.TaskCategory = TaskCategoryOption.CodeGeneration;
        var baseline = await engine.Analyze(inputs);
        inputs.HasRepresentativeEvalSet = true; inputs.EvalSetSize = 10000; inputs.HasRagOrDomainContext = true;
        var changed = await engine.Analyze(inputs);
        foreach (var a in baseline.Results)
        {
            var b = changed.Results.Single(x => x.Model.Name == a.Model.Name);
            Assert.Equal(a.Model.IntelligenceIndex, a.RawCapabilityScore);
            Assert.Equal(a.EffectiveSuccessRate, b.EffectiveSuccessRate);
        }
        var model = baseline.Results.Single(x => x.Model.Name == "Cheap").Model;
        Assert.Equal(99, model.CodingIndex);
        Assert.Equal(20, model.CapabilityIndexFor(TaskCategoryOption.CodeGeneration));
        Assert.Equal(20, model.CapabilityIndexFor(TaskCategoryOption.AgenticWorkflow));
    }

    [Fact]
    public async Task CatalogAndSharedExportFieldsCarryEvidenceAndConfiguredTarget()
    {
        using var client = Client();
        var catalog = new ModelCatalog(client);
        var inputs = Inputs(); inputs.RequiredSuccessRate = 73;
        var summary = await new RecommendationEngine(catalog, CalibrationProfile.Baseline).Analyze(inputs);
        Assert.Equal("4.2", summary.Catalog.BenchmarkVersion);
        Assert.False(summary.Catalog.IsFallback);
        Assert.NotNull(summary.Catalog.RetrievedAtUtc);
        Assert.Equal(64, summary.Catalog.SnapshotIdentity.Length);
        var provenance = catalog.Provenance;
        await catalog.GetLatestModelData(TestContext.Current.CancellationToken);
        Assert.Equal(provenance, catalog.Provenance);
        Assert.Contains("unverified", summary.CostFitCompatibilityWarning);
        var fields = AnalysisEvidenceFields.For(summary, summary.Results[0]).ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal("73", fields["Required success (%)"]);
        Assert.Equal("4.2", fields["Catalog benchmark version"]);
        Assert.Equal(AnalysisEvidenceFields.For(summary, null).Select(x => x.Key), fields.Keys);
        using var failedClient = Client(status: HttpStatusCode.ServiceUnavailable);
        var fallback = new ModelCatalog(failedClient);
        await fallback.GetLatestModelData(TestContext.Current.CancellationToken);
        Assert.True(fallback.Provenance.IsFallback);
        Assert.Null(fallback.Provenance.RetrievedAtUtc);
        Assert.Null(fallback.Provenance.BenchmarkVersion);
    }

    [Fact]
    public async Task BaselineSuccessMatchesFrozenPreChangeFormula()
    {
        using var client = Client();
        var inputs = Inputs(); inputs.BaseDifficulty = 24; inputs.RetriesAllowed = false;
        var summary = await new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline).Analyze(inputs);
        var atMidpoint = summary.Results.Single(x => x.Model.Name == "Cheap");
        Assert.Equal(24, summary.EffectiveDifficulty);
        Assert.Equal(7, summary.Tau); // Existing local slope at adjusted point 24 is 1.4.
        Assert.Equal(0.495, atMidpoint.SingleAttemptSuccessRate, 12);
        Assert.Equal(0.495, atMidpoint.EffectiveSuccessRate, 12);
        inputs.MaxAttempts = 2; inputs.RetriesAllowed = true;
        summary = await new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline).Analyze(inputs);
        var retry = summary.Results.Single(x => x.Model.Name == "Cheap");
        Assert.Equal(0.99 * (1 - Math.Pow(0.5, 1.6)), retry.EffectiveSuccessRate, 12);
        Assert.Equal(1.505, retry.ExpectedAttempts, 12);
    }

    [Fact]
    public void CsvKeepsEscapingColumnAlignmentAndEvidenceForEmptyAndFilteredExports()
    {
        var result = new RecommendationResult
        {
            Model = new ModelProfile("Test", "A, \"quoted\" model", 20, 1),
            CapabilityIndexName = "General index",
            FullSuccessBenefitPerThousandTasksUsd = 25
        };
        var summary = new AnalysisSummary { Results = [result], RequiredSuccessRate = 0.73 };
        var page = new AAInteractiveValueAnalyzer.Client.Pages.Analyzer();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(AAInteractiveValueAnalyzer.Client.Pages.Analyzer).GetProperty("Summary", flags)!.SetValue(page, summary);
        var method = typeof(AAInteractiveValueAnalyzer.Client.Pages.Analyzer).GetMethod("BuildComparisonCsv", flags)!;
        var csv = (string)method.Invoke(page, new object[] { new[] { result } })!;
        using var parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(new StringReader(csv));
        parser.SetDelimiters(","); parser.HasFieldsEnclosedInQuotes = true;
        var headers = parser.ReadFields()!;
        var values = parser.ReadFields()!;
        Assert.Equal(headers.Length, values.Length);
        Assert.Equal(result.Model.Name, values[0]);
        Assert.Equal("73", values[Array.IndexOf(headers, "Required success (%)")]);
        Assert.Equal("25", values[Array.IndexOf(headers, "Gross expected benefit (USD/1,000 tasks)")]);
        Assert.True(parser.EndOfData);
        var empty = (string)method.Invoke(page, new object[] { Array.Empty<RecommendationResult>() })!;
        Assert.Equal(csv.Split(Environment.NewLine)[0] + Environment.NewLine, empty);
    }

    [Fact]
    public async Task ChartTargetsUpdateFromScenarioInsteadOfFixedReference()
    {
        using var client = Client();
        var inputs = Inputs(); inputs.RequiredSuccessRate = 73;
        var summary = await new RecommendationEngine(new ModelCatalog(client), CalibrationProfile.Baseline).Analyze(inputs);
        var chart = new AAInteractiveValueAnalyzer.Client.Components.AnalysisVisualizationDashboard();
        var type = chart.GetType();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        type.GetProperty("Summary")!.SetValue(chart, summary);
        type.GetMethod("OnParametersSet", flags)!.Invoke(chart, null);
        var bullets = ((System.Collections.IEnumerable)type.GetField("_bulletData", flags)!.GetValue(chart)!).Cast<object>().ToArray();
        Assert.NotEmpty(bullets);
        Assert.All(bullets, bullet => Assert.Equal(73d, (double)bullet.GetType().GetProperty("Target")!.GetValue(bullet)!));
        type.GetProperty("Summary")!.SetValue(chart, new AnalysisSummary { Results = summary.Results, RequiredSuccessRate = 0.999 });
        type.GetMethod("OnParametersSet", flags)!.Invoke(chart, null);
        bullets = ((System.Collections.IEnumerable)type.GetField("_bulletData", flags)!.GetValue(chart)!).Cast<object>().ToArray();
        Assert.All(bullets, bullet => Assert.Equal(99.9, (double)bullet.GetType().GetProperty("Target")!.GetValue(bullet)!, 8));
    }

    private sealed class Handler(string json, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });
    }

    private sealed class EmptyJs : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
