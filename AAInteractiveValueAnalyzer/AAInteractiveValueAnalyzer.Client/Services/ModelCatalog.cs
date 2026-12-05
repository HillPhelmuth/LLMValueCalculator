using System.Text.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using AAInteractiveValueAnalyzer.Client.Models;

namespace AAInteractiveValueAnalyzer.Client.Services;

public sealed class ModelCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _httpClient;
    private IReadOnlyList<ModelProfile>? _cachedProfiles;
    public CatalogProvenance Provenance { get; private set; } = CatalogProvenance.Unknown;

    public ModelCatalog(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<IReadOnlyList<ModelProfile>> GetLatestModelData(CancellationToken cancellationToken = default)
    {
        if (_cachedProfiles is { Count: > 0 })
        {
            return _cachedProfiles;
        }

        try
        {
            await using var stream = await _httpClient.GetStreamAsync("api/models", cancellationToken);
            var response = await JsonSerializer.DeserializeAsync<ArtificialAnalysisModels>(stream, JsonOptions, cancellationToken);
            var result = (response?.ResolvedModels ?? [])
                .Where(HasRequiredBenchmarkData)
                .Select(ToProfile)
                .OrderByDescending(profile => profile.IntelligenceIndex)
                .ThenBy(profile => profile.CostPerAaTaskUsd)
                .ToArray();

            if (result.Length == 0)
            {
                throw new JsonException("The model API returned no rows with usable intelligence data.");
            }

            Provenance = new("Artificial Analysis API", DateTimeOffset.UtcNow, SnapshotHash(result, ReadBenchmarkVersion(response?.IntelligenceIndexVersion)), ReadBenchmarkVersion(response?.IntelligenceIndexVersion), false);
            _cachedProfiles = result;
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or TaskCanceledException)
        {
            Console.WriteLine($"Unable to load current model data. Using the bundled snapshot. {exception.Message}");
            Provenance = new("Bundled snapshot", null, SnapshotHash(Models), null, true);
            _cachedProfiles = Models;
            return _cachedProfiles;
        }
    }

    private static string? ReadBenchmarkVersion(JsonElement? value) => value?.ValueKind switch
    {
        JsonValueKind.Number => value.Value.ToString(),
        JsonValueKind.String => string.IsNullOrWhiteSpace(value.Value.GetString()) ? null : value.Value.GetString(),
        _ => null
    };

    private static string SnapshotHash(IReadOnlyList<ModelProfile> models, string? benchmarkVersion = null) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { models, benchmarkVersion }, JsonOptions))).ToLowerInvariant();

    private static bool HasRequiredBenchmarkData(Model model) =>
        !string.IsNullOrWhiteSpace(model.Name)
        && model.Evaluations?.ArtificialAnalysisIntelligenceIndex is >= 0
        && double.IsFinite(model.Evaluations.ArtificialAnalysisIntelligenceIndex.Value);

    private static ModelProfile ToProfile(Model model) => new(
        model.ModelCreator?.Name ?? string.Empty,
        model.Name ?? string.Empty,
        model.Evaluations!.ArtificialAnalysisIntelligenceIndex!.Value,
        model.ArtificialAnalysisIntelligenceIndexCost?.CostPerTask?.TotalCost,
        "Live Artificial Analysis API data.",
        model.PerformanceV3?.MeanTimeToFirstAnswerTokenSeconds,
        model.PerformanceV3?.MeanOutputTokensPerSecond,
        model.Evaluations.ArtificialAnalysisCodingIndex,
        model.Evaluations.ArtificialAnalysisAgenticIndex);
    // Historical bundled snapshot. Benchmark version and acquisition date were not recorded.
    // The snapshot has no Performance v3 measurements. Do not use legacy timings for first-answer wait.

    public static IReadOnlyList<ModelProfile> Models { get; } =
    [
        new("Anthropic", "Claude Fable 5 (with fallback)", 60, 3.2542, "Bundled benchmark configuration."),
        new("Anthropic", "Claude Opus 4.8 (max)", 56, 2.0479, "Very high intelligence with very high chart cost."),
        new("OpenAI", "GPT-5.5 (xhigh)", 55, 0.8261, "Very high intelligence with very low verbosity."),
        new("Anthropic", "Claude Opus 4.7 (max)", 54, 1.9733, "Very high intelligence with very high chart cost."),
        new("OpenAI", "GPT-5.5 (high)", 53, 0.719, "Very high intelligence with low-moderate chart cost."),
        new("OpenAI", "GPT-5.4 (xhigh)", 51, 0.993, "Strong intelligence with high chart cost."),
        new("Z-AI", "GLM-5.2 (max)", 51, 0.4157, "Strong intelligence with moderate chart cost."),
        new("Google", "Gemini 3.5 Flash", 50, 0.6811, "Strong intelligence with moderate chart cost."),
        new("Anthropic", "Claude Sonnet 4.6 (max)", 47, 1.1356, "Moderate-high intelligence with high chart cost."),
        new("Google", "Gemini 3.1 Pro Preview", 46, 0.3372, "Moderate-high intelligence with low chart cost."),
        new("Alibaba", "Qwen3.7 Max", 46, 0.5601, "Moderate-high intelligence with moderate chart cost."),
        new("MiniMax", "Minimax-M3", 44, 0.1567, "Moderate intelligence with low chart cost."),
        new("DeepSeek", "V4 Pro Max", 44, 0.0484, "Moderate intelligence with very low chart cost."),
        new("Kimi", "K2.6", 43, 0.3146, "Moderate intelligence with low-moderate chart cost."),
        new("Xiaomi", "MiMo-V2.5-Pro", 42, 0.0322, "Moderate-lower intelligence with very low chart cost."),
        new("Kimi", "K2.7 Code", 42, 0.1838, "Moderate-lower intelligence with low chart cost."),
        new("DeepSeek", "V4 Flash (Max)", 40, 0.0279, "Lower intelligence with very low chart cost."),
        new("Z-AI", "GLM-5.1", 40, 0.2404, "Lower intelligence with low chart cost."),
        new("OpenAI", "GPT-5.4 mini (xhigh)", 40, 0.5048, "Lower intelligence with moderate chart cost."),
        new("Alibaba", "Qwen3.6 Plus", 40, 0.2667, "Lower intelligence with low-moderate chart cost."),
        new("Alibaba", "Qwen3.7 Plus", 39, 0.0492, "Lower intelligence with very low chart cost."),
        new("OpenAI", "GPT-5.4 nano (xhigh)", 38, 0.1428, "Lower intelligence with low chart cost."),
        new("MiniMax", "MiniMax-M2.7", 38, 0.0742, "Lower intelligence with very low chart cost."),
        new("NVIDIA", "Nemotron 3.0 Ultra", 38, 0.2446, "Lower intelligence with low chart cost."),
        new("xAI", "Grok 4.3 (high)", 38, 0.1858, "Lower intelligence with low chart cost."),
        new("Alibaba", "Qwen3.6 27B", 37, 0.2653, "Lower intelligence with low-moderate chart cost."),
        new("Alibaba", "Qwen3.5 397B A17B", 34, 0.3331, "Low-mid intelligence with low-moderate chart cost."),
        new("Alibaba", "Qwen3.5 122B A10B", 32, 0.2412, "Low-mid intelligence with low chart cost."),
        new("Alibaba", "Qwen3.6 35B A3B", 32, 0.1784, "Low-mid intelligence with low chart cost."),
        new("InclusionAI", "Ring-2.6-1T", 31, 0.3448, "Low-mid intelligence with low-moderate chart cost."),
        new("Mistral", "Medium 3.5", 30, 0.5971, "Lower intelligence with moderate chart cost."),
        new("StepFun", "Step 3.7 Flash", 30, 0.0884, "Lower intelligence with very low chart cost."),
        new("Anthropic", "Claude 4.5 Haiku", 30, 0.2375, "Lower intelligence with low chart cost."),
        new("Google", "Gemma 4 26B A4B", 26, 0.032, "Low intelligence score with very low chart cost."),
        new("NVIDIA", "Nemotron 3 Super 120B A12B", 25, 0.2435, "Low intelligence score with low chart cost."),
        new("Google", "Gemini 3.1 Flash-Lite", 25, 0.043, "Low intelligence score with very low chart cost."),
        new("xAI", "Grok 4.3 (Non-reasoning)", 25, 0.4526, "Low intelligence score with moderate chart cost."),
        new("OpenAI", "gpt-oss-120b (high)", 24, 0.0607, "Low intelligence score among listed models with very low chart cost."),
        new("AWS", "Nova 2.0 Pro Preview (Medium)", 22, 0.1728, "Low intelligence score with low chart cost."),
        new("OpenAI", "gpt-oss-20b (high)", 15, 0.0178, "Lowest intelligence score among listed models with lowest chart cost.")
    ];
}
public sealed class ArtificialAnalysisModels
{
    [JsonPropertyName("intelligence_index_version")]
    public JsonElement? IntelligenceIndexVersion { get; init; }

    [JsonPropertyName("models")]
    public List<Model> Models { get; init; } = [];

    [JsonPropertyName("data")]
    public List<Model> Data { get; init; } = [];

    [JsonIgnore]
    public IReadOnlyList<Model> ResolvedModels => Data.Count > 0 ? Data : Models;
}

public sealed class Model
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("slug")]
    public string? Slug { get; init; }

    [JsonPropertyName("release_date")]
    public DateTimeOffset? ReleaseDate { get; init; }

    [JsonPropertyName("model_creator")]
    public ModelCreator? ModelCreator { get; init; }

    [JsonPropertyName("evaluations")]
    public Evaluations? Evaluations { get; init; }

    [JsonPropertyName("artificial_analysis_intelligence_index_cost")]
    public ArtificialAnalysisIntelligenceIndexCost? ArtificialAnalysisIntelligenceIndexCost { get; init; }

    [JsonPropertyName("pricing")]
    public Pricing? Pricing { get; init; }

    [JsonPropertyName("performance_v3")]
    public PerformanceV3? PerformanceV3 { get; init; }
}

public sealed class ArtificialAnalysisIntelligenceIndexCost
{
    [JsonPropertyName("total_cost")]
    public double? TotalCost { get; init; }

    [JsonPropertyName("cost_per_task")]
    public CostPerTask? CostPerTask { get; init; }
}

public sealed class CostPerTask
{
    [JsonPropertyName("total_cost")]
    public double? TotalCost { get; init; }
}

public sealed class Evaluations
{
    [JsonPropertyName("artificial_analysis_intelligence_index")]
    public double? ArtificialAnalysisIntelligenceIndex { get; init; }

    [JsonPropertyName("artificial_analysis_coding_index")]
    public double? ArtificialAnalysisCodingIndex { get; init; }

    [JsonPropertyName("artificial_analysis_agentic_index")]
    public double? ArtificialAnalysisAgenticIndex { get; init; }
}

public sealed class ModelCreator
{
    [JsonPropertyName("id")]
    public Guid Id { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }
}

public sealed class PerformanceV3
{
    [JsonPropertyName("mean_time_to_first_answer_token_seconds")]
    public double? MeanTimeToFirstAnswerTokenSeconds { get; init; }

    [JsonPropertyName("mean_output_tokens_per_second")]
    public double? MeanOutputTokensPerSecond { get; init; }
}

public sealed class Pricing
{
    [JsonPropertyName("price_1m_input_tokens")]
    public double? Price1MInputTokens { get; init; }

    [JsonPropertyName("price_1m_output_tokens")]
    public double? Price1MOutputTokens { get; init; }

    [JsonPropertyName("price_1m_cache_hit_tokens")]
    public double? Price1MCacheHitTokens { get; init; }

    [JsonPropertyName("price_1m_cache_write_tokens")]
    public double? Price1MCacheWriteTokens { get; init; }
}
