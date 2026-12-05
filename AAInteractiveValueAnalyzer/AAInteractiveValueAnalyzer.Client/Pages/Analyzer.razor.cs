using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AAInteractiveValueAnalyzer.Client.Models;
using AAInteractiveValueAnalyzer.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using static AAInteractiveValueAnalyzer.Client.Models.AnalyzerHelper;

namespace AAInteractiveValueAnalyzer.Client.Pages;

public partial class Analyzer
{
    private const string SavedConfigurationsStorageKey = "aaInteractiveValueAnalyzer.savedConfigurations.v1";

    private static readonly JsonSerializerOptions SavedConfigurationJsonOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private enum ComparisonEligibilityFilter
    {
        All,
        EligibleOnly,
        ExcludedOnly
    }

    private enum ResultsTab
    {
        RankedEligible,
        FullUniverse,
        Visualizations
    }

    private sealed record SavedConfiguration(string Name, UseCaseInputs Inputs);

    private UseCaseInputs Inputs { get; set; } = new();

    private HashSet<string> VisibleRecommendationColumns { get; set; } = CreateDefaultColumns(RecommendationColumns);
    private HashSet<string> VisibleComparisonColumns { get; set; } = CreateDefaultColumns(ComparisonColumns);
    private SortState RecommendationSort { get; set; } = new("ev", true);
    private SortState ComparisonSort { get; set; } = new("ev", true);
    private string RecommendationFilterText { get; set; } = string.Empty;
    private string ComparisonFilterText { get; set; } = string.Empty;
    private ComparisonEligibilityFilter ComparisonFilter { get; set; }
    private ResultsTab ActiveResultsTab { get; set; } = ResultsTab.RankedEligible;
    private RecommendationResult? ActiveModalResult { get; set; }
    private string ActiveModalTitle { get; set; } = string.Empty;
    private string? ActiveHelpKey { get; set; }
    private bool IsAnalyzing { get; set; }
    private string? AnalysisError { get; set; }
    private bool _analysisPending;
    private bool IsCalibrationEditorOpen { get; set; }
    private List<SavedConfiguration> SavedConfigurations { get; set; } = [];
    private string ConfigurationName { get; set; } = string.Empty;
    private string SelectedConfigurationName { get; set; } = string.Empty;
    private string? SavedConfigurationStatus { get; set; }
    private bool SavedConfigurationStatusIsError { get; set; }
    private bool IsSavingConfiguration { get; set; }
    private bool HasSelectedConfiguration => SavedConfigurations.Any(configuration =>
        string.Equals(configuration.Name, SelectedConfigurationName, StringComparison.OrdinalIgnoreCase));

    [Inject]
    private IJSRuntime JsRuntime { get; set; } = null!;
    [Inject]
    private RecommendationEngine RecommendationEngine { get; set; } = null!;

    private AnalysisSummary Summary { get; set; } = new();

    private async Task Update()
    {
        _analysisPending = true;

        if (IsAnalyzing)
        {
            return;
        }

        IsAnalyzing = true;
        AnalysisError = null;

        try
        {
            while (_analysisPending)
            {
                _analysisPending = false;
                Summary = await RecommendationEngine.Analyze(Inputs);
            }
        }
        catch (Exception exception)
        {
            AnalysisError = $"The analysis could not be refreshed: {exception.Message}";
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    protected override async Task OnInitializedAsync()
    {
        await LoadSavedConfigurationsAsync();
        await Update();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
        {
            return;
        }

        await JsRuntime.InvokeVoidAsync(
            "aaInteractiveValueAnalyzer.initializeConfigurationDrawer",
            "scenario-configuration",
            "pin-controls",
            1181);
    }


    // The engine stores "no latency ceiling" as PositiveInfinity, which does not round-trip through a
    // number input. This proxy presents an empty box for "no limit" and treats 0 or blank the same
    // way, so the UI never has to render or parse infinity.
    private double? MaxLatencyInput
    {
        get => double.IsPositiveInfinity(Inputs.MaxAcceptableLatencySeconds)
            ? null
            : Inputs.MaxAcceptableLatencySeconds;
        set => Inputs.MaxAcceptableLatencySeconds = value is null or <= 0
            ? double.PositiveInfinity
            : value.Value;
    }

    private TaskCategoryProfile ActiveTaskCategoryProfile => RecommendationEngine.ResolveTaskCategoryProfile(Inputs.TaskCategory);
    private FieldHelp? ActiveFieldHelp =>
        ActiveHelpKey is not null && FieldHelpContent.TryGetValue(ActiveHelpKey, out var help)
            ? help
            : null;
    private IReadOnlyList<KeyValuePair<string, string>> ActiveCategoryPresetDetails => BuildCategoryPresetDetails(ActiveTaskCategoryProfile);
    private bool HasPendingCategoryChange => Inputs.TaskCategory != Inputs.LastAppliedTaskCategory;
    private string ActiveCategoryPresetSummary => BuildCategoryPresetSummary(ActiveTaskCategoryProfile);
    private string CategoryPresetPrompt => ActiveTaskCategoryProfile.HasPresetDefaults
        ? $"Apply recommended defaults? {ActiveCategoryPresetSummary}"
        : "This category does not have automatic defaults. Keep the current workload inputs or adjust them manually.";

    private int MaxRecommendations { get; set; } = 8;
    private async Task ResetDefaults()
    {
        Inputs = new UseCaseInputs();
        ActiveModalResult = null;
        ActiveModalTitle = string.Empty;
        ActiveHelpKey = null;
        VisibleRecommendationColumns = CreateDefaultColumns(RecommendationColumns);
        VisibleComparisonColumns = CreateDefaultColumns(ComparisonColumns);
        RecommendationSort = new("ev", true);
        ComparisonSort = new("ev", true);
        RecommendationFilterText = string.Empty;
        ComparisonFilterText = string.Empty;
        ComparisonFilter = ComparisonEligibilityFilter.All;
        ActiveResultsTab = ResultsTab.RankedEligible;
        await Update();
    }

    private void SelectResultsTab(ResultsTab tab) => ActiveResultsTab = tab;

    private void OnSavedConfigurationSelected()
    {
        if (!string.IsNullOrWhiteSpace(SelectedConfigurationName))
        {
            ConfigurationName = SelectedConfigurationName;
        }

        SavedConfigurationStatus = null;
        SavedConfigurationStatusIsError = false;
    }

    private async Task SaveConfigurationAsync()
    {
        var name = ConfigurationName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetSavedConfigurationStatus("Enter a configuration name before saving.", isError: true);
            return;
        }

        if (name.Length > 60)
        {
            SetSavedConfigurationStatus("Configuration names must be 60 characters or fewer.", isError: true);
            return;
        }

        IsSavingConfiguration = true;
        try
        {
            var existingIndex = SavedConfigurations.FindIndex(configuration =>
                string.Equals(configuration.Name, name, StringComparison.OrdinalIgnoreCase));
            var savedConfiguration = new SavedConfiguration(name, CloneInputs(Inputs));
            if (existingIndex >= 0)
            {
                SavedConfigurations[existingIndex] = savedConfiguration;
            }
            else
            {
                SavedConfigurations.Add(savedConfiguration);
            }

            SortSavedConfigurations();
            SelectedConfigurationName = name;
            ConfigurationName = name;
            await PersistSavedConfigurationsAsync();
            SetSavedConfigurationStatus(existingIndex >= 0
                ? $"Updated '{name}'."
                : $"Saved '{name}' in this browser.");
        }
        catch (Exception exception)
        {
            SetSavedConfigurationStatus($"The configuration could not be saved: {exception.Message}", isError: true);
        }
        finally
        {
            IsSavingConfiguration = false;
        }
    }

    private async Task LoadConfigurationAsync()
    {
        var savedConfiguration = SavedConfigurations.FirstOrDefault(configuration =>
            string.Equals(configuration.Name, SelectedConfigurationName, StringComparison.OrdinalIgnoreCase));
        if (savedConfiguration is null)
        {
            SetSavedConfigurationStatus("Select a saved configuration to load.", isError: true);
            return;
        }

        Inputs = CloneInputs(savedConfiguration.Inputs);
        ConfigurationName = savedConfiguration.Name;
        ActiveModalResult = null;
        ActiveModalTitle = string.Empty;
        ActiveHelpKey = null;
        await Update();
        SetSavedConfigurationStatus($"Loaded '{savedConfiguration.Name}'.");
    }

    private async Task DeleteConfigurationAsync()
    {
        IsSavingConfiguration = true;
        try
        {
            var removed = SavedConfigurations.RemoveAll(configuration =>
                string.Equals(configuration.Name, SelectedConfigurationName, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
            {
                SetSavedConfigurationStatus("Select a saved configuration to delete.", isError: true);
                return;
            }

            var deletedName = SelectedConfigurationName;
            SelectedConfigurationName = string.Empty;
            ConfigurationName = string.Empty;
            await PersistSavedConfigurationsAsync();
            SetSavedConfigurationStatus($"Deleted '{deletedName}'.");
        }
        catch (Exception exception)
        {
            SetSavedConfigurationStatus($"The configuration could not be deleted: {exception.Message}", isError: true);
        }
        finally
        {
            IsSavingConfiguration = false;
        }
    }

    private async Task LoadSavedConfigurationsAsync()
    {
        try
        {
            var json = await JsRuntime.InvokeAsync<string?>(
                "aaInteractiveValueAnalyzer.getLocalStorage",
                SavedConfigurationsStorageKey);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            var savedConfigurations = JsonSerializer.Deserialize<List<SavedConfiguration>>(
                json,
                SavedConfigurationJsonOptions);
            SavedConfigurations = savedConfigurations?
                .Where(configuration => configuration.Inputs is not null && !string.IsNullOrWhiteSpace(configuration.Name))
                .GroupBy(configuration => configuration.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(group => new SavedConfiguration(group.Key[..Math.Min(group.Key.Length, 60)], CloneInputs(group.Last().Inputs)))
                .ToList() ?? [];
            SortSavedConfigurations();
        }
        catch
        {
            SavedConfigurations = [];
            SetSavedConfigurationStatus(
                "Saved configurations could not be read. Existing calculator defaults are still active.",
                isError: true);
        }
    }

    private async Task PersistSavedConfigurationsAsync()
    {
        var json = JsonSerializer.Serialize(SavedConfigurations, SavedConfigurationJsonOptions);
        await JsRuntime.InvokeVoidAsync(
            "aaInteractiveValueAnalyzer.setLocalStorage",
            SavedConfigurationsStorageKey,
            json);
    }

    private void SortSavedConfigurations()
    {
        SavedConfigurations = SavedConfigurations
            .OrderBy(configuration => configuration.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static UseCaseInputs CloneInputs(UseCaseInputs inputs)
    {
        var json = JsonSerializer.Serialize(inputs, SavedConfigurationJsonOptions);
        return JsonSerializer.Deserialize<UseCaseInputs>(json, SavedConfigurationJsonOptions) ?? new UseCaseInputs();
    }

    private void SetSavedConfigurationStatus(string message, bool isError = false)
    {
        SavedConfigurationStatus = message;
        SavedConfigurationStatusIsError = isError;
    }

    private void OpenCalibrationEditor() => IsCalibrationEditorOpen = true;

    private void CloseCalibrationEditor() => IsCalibrationEditorOpen = false;

    private async Task ApplyCategoryDefaults()
    {
        if (!ActiveTaskCategoryProfile.HasPresetDefaults)
        {
            Inputs.LastAppliedTaskCategory = Inputs.TaskCategory;
            return;
        }

        Inputs.ApplyCategoryDefaults(ActiveTaskCategoryProfile);
        await Update();
    }

    private void KeepCurrentInputs()
    {
        Inputs.LastAppliedTaskCategory = Inputs.TaskCategory;
    }



    private void ToggleColumn(HashSet<string> visibleColumns, string key, bool isChecked)
    {
        if (isChecked)
        {
            visibleColumns.Add(key);
            return;
        }

        if (visibleColumns.Count > 1)
        {
            visibleColumns.Remove(key);
        }
    }

    private void ToggleSort(bool isRecommendationTable, string columnKey)
    {
        var current = isRecommendationTable ? RecommendationSort : ComparisonSort;
        var next = current.ColumnKey == columnKey
            ? current with { Descending = !current.Descending }
            : new SortState(columnKey, GetDefaultSortDescending(columnKey));

        if (isRecommendationTable)
        {
            RecommendationSort = next;
        }
        else
        {
            ComparisonSort = next;
        }
    }

    private static bool GetDefaultSortDescending(string columnKey) => columnKey != "model";

    private static string GetSortIndicator(SortState sort, string columnKey)
    {
        if (sort.ColumnKey != columnKey)
        {
            return "";
        }

        return sort.Descending ? " ↓" : " ↑";
    }

    private string RecommendationSummaryText(AnalysisSummary summary)
    {
        var filteredCount = GetFilteredRecommendationRows(summary).Count();
        var baseText = $"{summary.EligibleResults.Count} eligible models at difficulty {summary.EffectiveDifficulty:0.0} using a {Inputs.DifficultySensitivity.DisplayName().ToLowerInvariant()} curve.";

        return string.IsNullOrWhiteSpace(RecommendationFilterText)
            ? baseText
            : $"{baseText} Showing {Math.Min(filteredCount, 8)} filtered results.";
    }

    private string ComparisonSummaryText(AnalysisSummary summary)
    {
        var filteredCount = GetFilteredComparisonRows(summary).Count();
        return $"Showing {filteredCount} of {summary.Results.Count} models with the current sort and filters.";
    }

    private IEnumerable<RecommendationResult> GetRecommendationRows(AnalysisSummary summary, int take = 8)
    {
        return SortRecommendationRows(GetFilteredRecommendationRows(summary)).Take(take);
    }

    private IEnumerable<RecommendationResult> GetFilteredRecommendationRows(AnalysisSummary summary)
    {
        var filter = RecommendationFilterText.Trim();
        if (string.IsNullOrWhiteSpace(filter))
        {
            return summary.EligibleResults;
        }

        return summary.EligibleResults.Where(item => MatchesFilter(item, filter));
    }

    private IEnumerable<RecommendationResult> GetComparisonRows(AnalysisSummary summary)
    {
        return SortComparisonRows(GetFilteredComparisonRows(summary));
    }

    private IEnumerable<RecommendationResult> GetFilteredComparisonRows(AnalysisSummary summary)
    {
        var items = summary.Results.AsEnumerable();

        items = ComparisonFilter switch
        {
            ComparisonEligibilityFilter.EligibleOnly => items.Where(item => item.IsEligible),
            ComparisonEligibilityFilter.ExcludedOnly => items.Where(item => !item.IsEligible),
            _ => items
        };

        var filter = ComparisonFilterText.Trim();
        if (string.IsNullOrWhiteSpace(filter))
        {
            return items;
        }

        return items.Where(item => MatchesFilter(item, filter));
    }

    private IEnumerable<RecommendationResult> SortRecommendationRows(IEnumerable<RecommendationResult> items)
    {
        return ApplySort(items, RecommendationSort, useEligibilityTieBreak: false);
    }

    private IEnumerable<RecommendationResult> SortComparisonRows(IEnumerable<RecommendationResult> items)
    {
        return ApplySort(items, ComparisonSort, useEligibilityTieBreak: true);
    }

    private static IEnumerable<RecommendationResult> ApplySort(IEnumerable<RecommendationResult> items, SortState sort, bool useEligibilityTieBreak)
    {
        IOrderedEnumerable<RecommendationResult> ordered = sort.ColumnKey switch
        {
            "model" => sort.Descending
                ? items.OrderByDescending(item => item.Model.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.Model.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            "intel" => OrderBy(items, item => item.AdjustedIntelligence, sort.Descending),
            "aacost" => OrderBy(items, item => item.Model.CostPerAaTaskUsd ?? (sort.Descending ? double.NegativeInfinity : double.PositiveInfinity), sort.Descending),
            "success" => OrderBy(items, item => item.EffectiveSuccessRate, sort.Descending),
            "single" => OrderBy(items, item => item.SingleAttemptSuccessRate, sort.Descending),
            "critical" => OrderBy(items, item => item.CriticalFailureRate, sort.Descending),
            "attempts" => OrderBy(items, item => item.ExpectedAttempts, sort.Descending),
            "modelcost" => OrderBy(items, item => item.ModelCostPerThousandTasksUsd, sort.Descending),
            "review" => OrderBy(items, item => item.ReviewCostPerThousandTasksUsd, sort.Descending),
            "retry" => OrderBy(items, item => item.RetryCostPerThousandTasksUsd, sort.Descending),
            "latency" => OrderBy(items, item => item.Model.HasLatencyData ? item.ExpectedLatencySeconds : (sort.Descending ? double.NegativeInfinity : double.PositiveInfinity), sort.Descending),
            "latcost" => OrderBy(items, item => item.Model.HasLatencyData ? item.LatencyCostPerThousandTasksUsd : (sort.Descending ? double.NegativeInfinity : double.PositiveInfinity), sort.Descending),
            "critfail" => OrderBy(items, item => item.CriticalFailureLossPerThousandTasksUsd, sort.Descending),
            "benignfail" => OrderBy(items, item => item.BenignFailureLossPerThousandTasksUsd, sort.Descending),
            "direct" => OrderBy(items, item => item.DirectCostPerThousandTasksUsd, sort.Descending),
            "costsuccess" => OrderBy(items, item => item.CostPerThousandSuccessfulTasksUsd, sort.Descending),
            "successdollar" => OrderBy(items, item => item.SuccessPerDollar, sort.Descending),
            "status" => sort.Descending
                ? items.OrderByDescending(item => item.IsEligible)
                : items.OrderBy(item => item.IsEligible),
            "why" => sort.Descending
                ? items.OrderByDescending(item => item.RecommendationReason, StringComparer.CurrentCultureIgnoreCase)
                : items.OrderBy(item => item.RecommendationReason, StringComparer.CurrentCultureIgnoreCase),
            _ => OrderBy(items, item => item.ExpectedValuePerThousandTasksUsd, sort.Descending)
        };

        if (useEligibilityTieBreak && sort.ColumnKey != "status")
        {
            ordered = ordered.ThenByDescending(item => item.IsEligible);
        }

        return ordered
            .ThenByDescending(item => item.ExpectedValuePerThousandTasksUsd)
            .ThenByDescending(item => item.EffectiveSuccessRate)
            .ThenBy(item => item.DirectCostPerThousandTasksUsd)
            .ThenBy(item => item.Model.DisplayName, StringComparer.CurrentCultureIgnoreCase);
    }

    private static IOrderedEnumerable<RecommendationResult> OrderBy<TKey>(IEnumerable<RecommendationResult> items, Func<RecommendationResult, TKey> keySelector, bool descending)
    {
        return descending ? items.OrderByDescending(keySelector) : items.OrderBy(keySelector);
    }

    private static bool MatchesFilter(RecommendationResult item, string filter)
    {
        return item.Model.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
            || (!string.IsNullOrWhiteSpace(item.Model.Notes) && item.Model.Notes.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            || (!string.IsNullOrWhiteSpace(item.RecommendationReason) && item.RecommendationReason.Contains(filter, StringComparison.CurrentCultureIgnoreCase));
    }

    private void ShowAdditionalData(string title, RecommendationResult item)
    {
        ActiveHelpKey = null;
        ActiveModalTitle = title;
        ActiveModalResult = item;
    }

    private void ShowFieldHelp(string key)
    {
        ActiveModalResult = null;
        ActiveModalTitle = string.Empty;
        ActiveHelpKey = key;
    }

    private void CloseFieldHelp()
    {
        ActiveHelpKey = null;
    }

    private static string GetFieldHelpAriaLabel(string key)
    {
        if (!FieldHelpContent.TryGetValue(key, out var help))
        {
            return "Explain this field";
        }

        return $"Explain {help.Title}. {help.Description} Calculation impact: {help.CalculationImpact}";
    }

    private void ShowRecommendationData(RecommendationResult item)
    {
        ShowAdditionalData("Recommendation details", item);
    }

    private void ShowComparisonData(RecommendationResult item)
    {
        ShowAdditionalData("Comparison details", item);
    }

    private void CloseAdditionalData()
    {
        ActiveModalResult = null;
        ActiveModalTitle = string.Empty;
    }

    private async Task DownloadComparisonCsv()
    {
        var summary = await RecommendationEngine.Analyze(Inputs);
        var comparisonRows = GetComparisonRows(summary).ToList();
        if (comparisonRows.Count == 0)
        {
            return;
        }

        var csv = BuildComparisonCsv(comparisonRows);
        await JsRuntime.InvokeVoidAsync(
            "aaInteractiveValueAnalyzer.downloadTextFile",
            BuildComparisonCsvFileName(),
            csv,
            "text/csv;charset=utf-8");
    }

    private static string Percent(double value, int decimals = 1)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return "n/a";
        }

        return value.ToString(decimals == 2 ? "P2" : "P1", CultureInfo.CurrentCulture);
    }

    private static string Currency(double value) => RecommendationEngine.FormatCurrency(value);

    private static string MetricCurrency(double? value) => value.HasValue ? Currency(value.Value) : "—";

    private static string MetricModel(RecommendationResult? result) => result?.Model.DisplayName ?? "No eligible model";

    private static string MetricAttempts(RecommendationResult? result) => result is null
        ? "No eligible model"
        : $"{result.ExpectedAttempts:0.00} exp. tries";

    private static string BestEvSpread(AnalysisSummary summary)
    {
        if (summary.BestExpectedValue is null || summary.CheapestEligible is null)
        {
            return "—";
        }

        return Currency(summary.BestExpectedValue.ExpectedValuePerThousandTasksUsd - summary.CheapestEligible.ExpectedValuePerThousandTasksUsd);
    }

    private static string GetEvBarWidth(RecommendationResult item, IEnumerable<RecommendationResult> visibleRows)
    {
        var maximum = visibleRows.Select(row => Math.Max(0, row.ExpectedValuePerThousandTasksUsd)).DefaultIfEmpty(0).Max();
        if (maximum <= 0 || item.ExpectedValuePerThousandTasksUsd <= 0)
        {
            return "0%";
        }

        var width = Math.Clamp(item.ExpectedValuePerThousandTasksUsd / maximum * 100, 0, 100);
        return width.ToString("0.#", CultureInfo.InvariantCulture) + "%";
    }

    private static string BatchCurrency(double? value)
    {
        return value.HasValue
            ? Currency(value.Value * RecommendationEngine.TaskBatchSize)
            : "n/a";
    }

    private static string LatencySeconds(RecommendationResult item)
    {
        return item.Model.HasLatencyData
            ? $"{item.ExpectedLatencySeconds.ToString("0.0", CultureInfo.CurrentCulture)}s"
            : "n/a";
    }

    private static string LatencyCost(RecommendationResult item)
    {
        return item.Model.HasLatencyData
            ? Currency(item.LatencyCostPerThousandTasksUsd)
            : "n/a";
    }

    private static string Number(double value, string format = "0.##")
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return "n/a";
        }

        return value.ToString(format, CultureInfo.CurrentCulture);
    }

    private static string Width(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return "0%";
        }

        return $"{Math.Clamp(value, 0, 1) * 100:0.##}%";
    }

    private string BuildComparisonCsv(IReadOnlyList<RecommendationResult> items)
    {
        //var columns = ComparisonColumns.ToList();
        var csv = new StringBuilder();

        csv.Append(EscapeCsv("Model"));
        foreach (var column in ComparisonColumns)
        {
            csv.Append(',').Append(EscapeCsv(column.Label));
        }

        foreach (var field in AnalysisEvidenceFields.For(Summary, null))
            csv.Append(',').Append(EscapeCsv(field.Key));
        csv.AppendLine();

        foreach (var item in items)
        {
            csv.Append(EscapeCsv(item.Model.DisplayName));
            foreach (var column in ComparisonColumns)
            {
                csv.Append(',').Append(EscapeCsv(GetComparisonCsvValue(column.Key, item)));
            }

            foreach (var field in AnalysisEvidenceFields.For(Summary, item))
                csv.Append(',').Append(EscapeCsv(field.Value));
            csv.AppendLine();
        }

        return csv.ToString();
    }

    private string BuildComparisonCsvFileName()
    {
        return $"model-ev-calculator-full-comparison-{DateTimeOffset.Now:yyyyMMdd-HHmmss}.csv";
    }

    private static string EscapeCsv(string value)
    {
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private static string GetComparisonCsvValue(string columnKey, RecommendationResult item)
    {
        return columnKey switch
        {
            "intel" => $"{item.AdjustedIntelligence:0.0} (modeled capability; transformed general index)",
            "aacost" => BatchCurrency(item.Model.CostPerAaTaskUsd),
            "success" => Percent(item.EffectiveSuccessRate),
            "single" => Percent(item.SingleAttemptSuccessRate),
            "critical" => Percent(item.CriticalFailureRate, 2),
            "attempts" => Number(item.ExpectedAttempts, "0.00"),
            "modelcost" => Currency(item.ModelCostPerThousandTasksUsd),
            "review" => Currency(item.ReviewCostPerThousandTasksUsd),
            "retry" => Currency(item.RetryCostPerThousandTasksUsd),
            "latency" => LatencySeconds(item),
            "latcost" => LatencyCost(item),
            "critfail" => item.Model.HasCostData ? Currency(item.CriticalFailureLossPerThousandTasksUsd) : "n/a",
            "benignfail" => item.Model.HasCostData ? Currency(item.BenignFailureLossPerThousandTasksUsd) : "n/a",
            "direct" => Currency(item.DirectCostPerThousandTasksUsd),
            "costsuccess" => Currency(item.CostPerThousandSuccessfulTasksUsd),
            "successdollar" => Number(item.SuccessPerDollar, "0.00"),
            "ev" => Currency(item.ExpectedValuePerThousandTasksUsd),
            "status" => item.IsEligible ? "Eligible" : "Excluded",
            _ => string.Empty
        };
    }

    private static string BuildCategoryPresetSummary(TaskCategoryProfile profile)
    {
        if (!profile.HasPresetDefaults)
        {
            return "No category preset is defined for this option.";
        }

        var parts = new List<string>();

        if (profile.DefaultBaseDifficulty is { } baseDifficulty)
        {
            parts.Add($"Difficulty: {baseDifficulty:0.0}");
        }

        if (profile.DefaultContextRequirement is { } context)
        {
            parts.Add($"Context: {context.DisplayName()}");
        }

        if (profile.DefaultReasoningDepth is { } reasoning)
        {
            parts.Add($"Reasoning: {reasoning.DisplayName()}");
        }

        if (profile.DefaultToolUse is { } toolUse)
        {
            parts.Add($"Tool use: {toolUse.DisplayName()}");
        }

        if (profile.DefaultVerifiability is { } verifiability)
        {
            parts.Add($"Verifiability: {verifiability.DisplayName()}");
        }

        if (profile.DefaultOutputConstraint is { } output)
        {
            parts.Add($"Output: {output.DisplayName()}");
        }

        return string.Join(". ", parts) + ".";
    }

    private static IReadOnlyList<KeyValuePair<string, string>> BuildCategoryPresetDetails(TaskCategoryProfile profile)
    {
        if (!profile.HasPresetDefaults)
        {
            return [];
        }

        var details = new List<KeyValuePair<string, string>>();

        if (profile.DefaultBaseDifficulty is { } baseDifficulty)
        {
            details.Add(new("Difficulty", baseDifficulty.ToString("0.0", CultureInfo.CurrentCulture)));
        }

        AddPresetDetail(details, "Context", profile.DefaultContextRequirement);
        AddPresetDetail(details, "Reasoning", profile.DefaultReasoningDepth);
        AddPresetDetail(details, "Domain", profile.DefaultDomainSpecificity);
        AddPresetDetail(details, "Tool use", profile.DefaultToolUse);
        AddPresetDetail(details, "Verifiability", profile.DefaultVerifiability);
        AddPresetDetail(details, "Output", profile.DefaultOutputConstraint);
        AddPresetFlag(details, "Validation", profile.DefaultHasDeterministicValidation, "Deterministic", "Manual");
        if (profile.Category == TaskCategoryOption.Extraction)
        {
            AddPresetFlag(details, "Structured", profile.DefaultRequiresStrictStructuredOutput, "Strict", "Flexible");
        }
        AddPresetFlag(details, "Silent risk", profile.DefaultHasSilentFailureRisk, "High", "Lower");
        AddPresetFlag(details, "Customer-facing", profile.DefaultCustomerFacing, "Yes", "No");
        AddPresetFlag(details, "Approval", profile.DefaultHumanApprovalForHighRiskActions, "Required", "Optional");
        AddPresetFlag(details, "Retries", profile.DefaultRetriesAllowed, "Allowed", "Off");

        if (profile.DefaultMaxAttempts is { } maxAttempts)
        {
            details.Add(new("Max attempts", maxAttempts.ToString(CultureInfo.CurrentCulture)));
        }

        return details;
    }

    private static void AddPresetDetail<TEnum>(ICollection<KeyValuePair<string, string>> details, string label, TEnum? value)
        where TEnum : struct, Enum
    {
        if (value.HasValue)
        {
            details.Add(new(label, value.Value.DisplayName()));
        }
    }

    private static void AddPresetFlag(ICollection<KeyValuePair<string, string>> details, string label, bool? value, string trueLabel, string falseLabel)
    {
        if (value.HasValue)
        {
            details.Add(new(label, value.Value ? trueLabel : falseLabel));
        }
    }

    private static IReadOnlyList<string> GetRecommendationTags(AnalysisSummary summary, RecommendationResult item)
    {
        var tags = new List<string>();

        if (ReferenceEquals(item, summary.BestExpectedValue))
        {
            tags.Add("Best EV");
        }

        if (ReferenceEquals(item, summary.CheapestEligible))
        {
            tags.Add("Cheapest");
        }

        if (ReferenceEquals(item, summary.HighestQualityEligible))
        {
            tags.Add("Best quality");
        }

        if (ReferenceEquals(item, summary.BestSuccessPerDollar))
        {
            tags.Add("Best success/$");
        }

        if (item.HasNegativeExpectedValue) tags.Add("Negative EV");
        return tags;
    }

    private static string BuildCostBreakdown(RecommendationResult item)
    {
        return $"Auto {Number(item.WorkloadCostMultiplier, "0.000")}x × manual {Number(item.ManualCostMultiplier, "0.000")}x = {Number(item.EffectiveCostMultiplier, "0.000")}x | Model/1k {Currency(item.ModelCostPerThousandTasksUsd)} | Review/1k {Currency(item.ReviewCostPerThousandTasksUsd)} | Retry/1k {Currency(item.RetryCostPerThousandTasksUsd)}";
    }

    private static IReadOnlyList<KeyValuePair<string, string>> BuildAdditionalMetrics(RecommendationResult item)
    {
        return
        [
            new("General index used for success", $"{item.CapabilityIndexName}: {item.RawCapabilityScore:0.0}"),
            new("Single-attempt success", Percent(item.SingleAttemptSuccessRate)),
            new("Effective success", Percent(item.EffectiveSuccessRate)),
            new("Realized full-success share", Percent(item.RealizedGoodOutcomeShare)),
            new("Blended value / 1k successes", Currency(item.BlendedValuePerThousandSuccessesUsd)),
            new("Critical-failure rate", Percent(item.CriticalFailureRate, 2)),
            new("Expected attempts", Number(item.ExpectedAttempts, "0.00")),
            new("Fitted workload cost approximation", Number(item.WorkloadCostMultiplier, "0.000") + "x"),
            new("Manual AA adjustment", Number(item.ManualCostMultiplier, "0.000") + "x"),
            new("Combined model-cost factor", Number(item.EffectiveCostMultiplier, "0.000") + "x"),
            new("Expected model cost / 1k tasks", Currency(item.ModelCostPerThousandTasksUsd)),
            new("Expected review cost / 1k tasks", Currency(item.ReviewCostPerThousandTasksUsd)),
            new("Expected retry overhead / 1k tasks", Currency(item.RetryCostPerThousandTasksUsd)),
            new("Expected direct cost / 1k tasks", Currency(item.DirectCostPerThousandTasksUsd)),
            new("Estimated first-answer wait (s/task)", LatencySeconds(item)),
            new("Expected latency cost / 1k tasks", LatencyCost(item)),
            new("Expected critical-failure cost / 1k tasks", item.Model.HasCostData ? Currency(item.CriticalFailureLossPerThousandTasksUsd) : "n/a"),
            new("Expected benign-failure cost / 1k tasks", item.Model.HasCostData ? Currency(item.BenignFailureLossPerThousandTasksUsd) : "n/a"),

            new("Cost per 1k successful tasks", Currency(item.CostPerThousandSuccessfulTasksUsd)),
            new("Success per dollar", Number(item.SuccessPerDollar, "0.00")),
            new("Expected value / 1k tasks", Currency(item.ExpectedValuePerThousandTasksUsd))
        ];
    }
}
