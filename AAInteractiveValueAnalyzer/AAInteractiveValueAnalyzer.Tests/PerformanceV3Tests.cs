using System.Net;
using System.Text.Json;
using AAInteractiveValueAnalyzer.Client.Models;
using AAInteractiveValueAnalyzer.Client.Services;
using AAInteractiveValueAnalyzer.Models;
using Xunit;

namespace AAInteractiveValueAnalyzer.Tests;

public class PerformanceV3Tests
{
    [Fact]
    public async Task ServerContractAndAnalyzerUseOnlyFirstAnswerTimeForTheLatencyCap()
    {
        const string upstream = """
            {
              "data": [
                {
                  "name": "First answer before cap",
                  "evaluations": { "artificial_analysis_intelligence_index": 30 },
                  "artificial_analysis_intelligence_index_cost": { "cost_per_task": { "total_cost": 1 } },
                  "performance": null,
                  "performance_v3": {
                    "mean_output_tokens_per_second": 62.36,
                    "mean_time_to_first_token_seconds": 1.5,
                    "mean_time_to_first_answer_token_seconds": 8
                  }
                },
                {
                  "name": "First answer after cap",
                  "evaluations": { "artificial_analysis_intelligence_index": 30 },
                  "artificial_analysis_intelligence_index_cost": { "cost_per_task": { "total_cost": 1 } },
                  "performance": { "median_end_to_end_response_time_seconds": 4 },
                  "performance_v3": {
                    "mean_time_to_first_token_seconds": 2,
                    "mean_time_to_first_answer_token_seconds": 15
                  }
                },
                {
                  "name": "Legacy time only",
                  "evaluations": { "artificial_analysis_intelligence_index": 30 },
                  "artificial_analysis_intelligence_index_cost": { "cost_per_task": { "total_cost": 1 } },
                  "performance": { "median_end_to_end_response_time_seconds": 2 },
                  "performance_v3": null
                }
              ]
            }
            """;

        var provider = JsonSerializer.Deserialize<ArtificialAnalysisResponse>(upstream)!;
        // Use the same server response contract as GET /api/models.
        var payload = JsonSerializer.Serialize(new AllModelsResponse { Models = provider.Data! }, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var client = new HttpClient(new CatalogHandler(HttpStatusCode.OK, payload)) { BaseAddress = new Uri("https://example.test/") };
        var catalog = new ModelCatalog(client);
        var engine = new RecommendationEngine(catalog, CalibrationProfile.Baseline);
        var inputs = new UseCaseInputs
        {
            RequiredSuccessRate = 0,
            AllowedCriticalFailureRate = 100,
            RetriesAllowed = false,
            MaxAcceptableLatencySeconds = 10
        };

        var capped = await engine.Analyze(inputs);
        var eligible = Assert.Single(capped.EligibleResults);
        Assert.Equal("First answer before cap", eligible.Model.Name);
        Assert.Equal(8d, eligible.ExpectedLatencySeconds);
        Assert.Equal(62.36, eligible.Model.MeanOutputTokensPerSecond);
        var overCap = capped.Results.Single(row => row.Model.Name == "First answer after cap");
        Assert.Equal(15d, overCap.ExpectedLatencySeconds);
        Assert.False(overCap.IsEligible);
        var unknown = capped.Results.Single(row => row.Model.Name == "Legacy time only");
        Assert.False(unknown.Model.HasLatencyData);
        Assert.True(double.IsNaN(unknown.ExpectedLatencySeconds));
        Assert.False(unknown.IsEligible);
        Assert.False(catalog.Provenance.IsFallback);

        inputs.MaxAcceptableLatencySeconds = double.PositiveInfinity;
        var uncapped = await engine.Analyze(inputs);
        Assert.True(uncapped.Results.Single(row => row.Model.Name == "Legacy time only").IsEligible);
    }

    [Fact]
    public async Task BundledFallbackNeverTreatsLegacyMeasurementsAsFirstAnswerTime()
    {
        using var client = new HttpClient(new CatalogHandler(HttpStatusCode.ServiceUnavailable, "")) { BaseAddress = new Uri("https://example.test/") };
        var catalog = new ModelCatalog(client);
        var models = await catalog.GetLatestModelData(TestContext.Current.CancellationToken);

        Assert.True(catalog.Provenance.IsFallback);
        Assert.NotEmpty(models);
        Assert.All(models, model => Assert.False(model.HasLatencyData));
    }

    private sealed class CatalogHandler(HttpStatusCode status, string payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/models", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(payload) });
        }
    }
}

