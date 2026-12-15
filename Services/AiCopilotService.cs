using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Infrastructure.AI;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public partial class AiCopilotService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IAiCopilotTransport _transport;
    private readonly AHPCalculationService _ahpCalculationService;
    private readonly ILogger<AiCopilotService> _logger;

    public AiCopilotService(
        IAiCopilotTransport transport,
        AHPCalculationService ahpCalculationService,
        ILogger<AiCopilotService>? logger = null)
    {
        _transport = transport;
        _ahpCalculationService = ahpCalculationService;
        _logger = logger ?? NullLogger<AiCopilotService>.Instance;
    }

    public string GetActiveModeDescription() => _transport.DescribeConfiguredMode();

    public static AiCopilotService CreateOfflineDefault()
        => new(new OfflineDeterministicTransport(), new AHPCalculationService());

    private sealed class OfflineDeterministicTransport : IAiCopilotTransport
    {
        public Task<AiTransportResponse> GenerateStructuredJsonAsync(
            AiTransportRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new AiTransportResponse
            {
                Success = false,
                ProviderName = "Built-in Analytical Copilot (Offline)",
                ModelName = "deterministic-dss-v1"
            });
        }

        public string DescribeConfiguredMode() => "Built-in Analytical Copilot (Offline)";
    }

    // =========================================================
    // 1. AI EXECUTIVE DECISION BRIEF
    // =========================================================

    public async Task<AiDecisionBriefResultViewModel> GenerateDecisionBriefAsync(
        DecisionResultViewModel result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);

        var deterministic = BuildDeterministicDecisionBrief(result);
        var schema = ParseSchema("""
        {
          "type": "object",
          "properties": {
            "executiveHeadline": { "type": "string" },
            "executiveSummary": { "type": "string" },
            "topSupplierDrivers": { "type": "array", "items": { "type": "string" } },
            "tradeOffRisks": { "type": "array", "items": { "type": "string" } },
            "robustnessVerdict": { "type": "string" },
            "crossMethodVerdict": { "type": "string" },
            "recommendedActionNote": { "type": "string" }
          },
          "required": ["executiveHeadline", "executiveSummary", "topSupplierDrivers", "tradeOffRisks", "robustnessVerdict", "crossMethodVerdict", "recommendedActionNote"]
        }
        """);

        var groundedFacts = BuildGroundedDecisionFacts(result);
        var transportReq = new AiTransportRequest
        {
            Purpose = "DecisionBrief",
            SystemInstruction =
                "You are an enterprise procurement decision analyst. Summarize only the verified AHP/TOPSIS/VIKOR/Sensitivity JSON data provided. Never invent numbers, suppliers, or criteria not present in the facts. Keep output crisp, formal English.",
            UserPrompt =
                "Generate an executive decision brief JSON matching the schema based strictly on these verified MCDM results:\n" +
                groundedFacts,
            JsonSchema = schema
        };

        var resp = await _transport.GenerateStructuredJsonAsync(transportReq, cancellationToken);
        if (!resp.Success || string.IsNullOrWhiteSpace(resp.JsonText))
        {
            if (!string.IsNullOrWhiteSpace(resp.ErrorMessage))
            {
                deterministic.UsedFallback = true;
                deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
                deterministic.FallbackNotice = resp.ErrorMessage;
            }
            return deterministic;
        }

        try
        {
            var llm = JsonSerializer.Deserialize<LlmDecisionBriefPayload>(resp.JsonText, JsonOptions);
            var recommendedCode = result.RecommendedSupplier?.SupplierCode ?? string.Empty;
            if (llm == null ||
                string.IsNullOrWhiteSpace(llm.ExecutiveHeadline) ||
                string.IsNullOrWhiteSpace(llm.ExecutiveSummary) ||
                (!string.IsNullOrWhiteSpace(recommendedCode) &&
                 !llm.ExecutiveSummary.Contains(recommendedCode, StringComparison.OrdinalIgnoreCase) &&
                 !llm.ExecutiveHeadline.Contains(recommendedCode, StringComparison.OrdinalIgnoreCase)))
            {
                deterministic.UsedFallback = true;
                deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
                deterministic.FallbackNotice = "External AI output failed factual grounding check; using verified analytical synthesis.";
                return deterministic;
            }

            return new AiDecisionBriefResultViewModel
            {
                ProviderLabel = resp.ProviderName,
                ModelName = resp.ModelName,
                UsedFallback = false,
                ExecutiveHeadline = llm.ExecutiveHeadline.Trim(),
                ExecutiveSummary = llm.ExecutiveSummary.Trim(),
                TopSupplierDrivers = llm.TopSupplierDrivers?.Where(s => !string.IsNullOrWhiteSpace(s)).Take(4).ToList()
                    ?? deterministic.TopSupplierDrivers,
                TradeOffRisks = llm.TradeOffRisks?.Where(s => !string.IsNullOrWhiteSpace(s)).Take(4).ToList()
                    ?? deterministic.TradeOffRisks,
                RobustnessVerdict = string.IsNullOrWhiteSpace(llm.RobustnessVerdict)
                    ? deterministic.RobustnessVerdict
                    : llm.RobustnessVerdict.Trim(),
                CrossMethodVerdict = string.IsNullOrWhiteSpace(llm.CrossMethodVerdict)
                    ? deterministic.CrossMethodVerdict
                    : llm.CrossMethodVerdict.Trim(),
                RecommendedActionNote = string.IsNullOrWhiteSpace(llm.RecommendedActionNote)
                    ? deterministic.RecommendedActionNote
                    : llm.RecommendedActionNote.Trim(),
                GeneratedAtUtc = DateTime.UtcNow
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize AI Decision Brief payload; returning deterministic brief.");
            deterministic.UsedFallback = true;
            deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
            deterministic.FallbackNotice = "Invalid JSON response from external LLM provider.";
            return deterministic;
        }
    }

    public static AiDecisionBriefResultViewModel BuildDeterministicDecisionBrief(DecisionResultViewModel result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var ordered = result.Ranking.OrderBy(r => r.RankNo).ToList();
        var top1 = ordered.FirstOrDefault();
        var runnerUp = ordered.Skip(1).FirstOrDefault();
        var brief = new AiDecisionBriefResultViewModel
        {
            ProviderLabel = "Built-in Analytical Copilot (Offline)",
            ModelName = "deterministic-dss-v1",
            UsedFallback = false,
            GeneratedAtUtc = DateTime.UtcNow
        };

        if (top1 == null)
        {
            brief.ExecutiveHeadline = $"Batch {result.BatchCode}: Pending TOPSIS Calculation";
            brief.ExecutiveSummary = "No ranked supplier data is available yet for synthesis.";
            brief.RobustnessVerdict = "Unavailable until TOPSIS ranking is executed.";
            brief.CrossMethodVerdict = "Unavailable until TOPSIS ranking is executed.";
            brief.RecommendedActionNote = "Complete evaluation scoring, AHP consistency, and TOPSIS calculation first.";
            return brief;
        }

        var gap = runnerUp != null ? top1.ClosenessCoefficient - runnerUp.ClosenessCoefficient : top1.ClosenessCoefficient;
        brief.ExecutiveHeadline = runnerUp != null
            ? $"{top1.SupplierCode} ({top1.SupplierName}) leads {ordered.Count} suppliers by +{gap:0.0000} CC over {runnerUp.SupplierCode}"
            : $"{top1.SupplierCode} ({top1.SupplierName}) leads with CC = {top1.ClosenessCoefficient:0.0000}";

        var summaryBuilder = new StringBuilder();
        summaryBuilder.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"Under the AHP-TOPSIS evaluation for batch {result.BatchCode}, {top1.SupplierCode} ({top1.SupplierName}) ranks #1 with a closeness coefficient of {top1.ClosenessCoefficient:0.0000} (D+ = {top1.DistanceToPIS:0.0000}, D- = {top1.DistanceToNIS:0.0000})."));

        if (runnerUp != null)
        {
            summaryBuilder.Append(string.Create(
                CultureInfo.InvariantCulture,
                $" The runner-up {runnerUp.SupplierCode} ({runnerUp.SupplierName}) achieved CC = {runnerUp.ClosenessCoefficient:0.0000}, yielding a {gap:0.0000} closeness lead."));
        }

        if (result.HasApproval && !string.IsNullOrWhiteSpace(result.SelectedSupplierCode) &&
            !string.Equals(result.SelectedSupplierCode, top1.SupplierCode, StringComparison.OrdinalIgnoreCase))
        {
            summaryBuilder.Append($" Executive approval recorded an override in favor of {result.SelectedSupplierCode}.");
        }

        brief.ExecutiveSummary = summaryBuilder.ToString();

        // Drivers & trade-offs from raw/normalized criterion data if available
        if (result.WhatIfData != null && result.WhatIfData.Criteria.Count > 0)
        {
            var topCriteria = result.WhatIfData.Criteria
                .OrderByDescending(c => c.BaseWeight)
                .Take(3)
                .Select(c => $"{c.CriteriaCode} · {c.CriteriaName} ({c.BaseWeight * 100.0:0.1}%, {c.CriteriaType})")
                .ToList();

            brief.TopSupplierDrivers.Add($"Highest-weighted criteria driving AHP preferences: {string.Join("; ", topCriteria)}.");

            var supRow = result.WhatIfData.Suppliers.FirstOrDefault(s => s.SupplierId == top1.SupplierId);
            var runnerRow = runnerUp != null
                ? result.WhatIfData.Suppliers.FirstOrDefault(s => s.SupplierId == runnerUp.SupplierId)
                : null;

            if (supRow != null && runnerRow != null)
            {
                var advantages = new List<string>();
                var trailing = new List<string>();

                for (var j = 0; j < result.WhatIfData.Criteria.Count && j < supRow.Scores.Count && j < runnerRow.Scores.Count; j++)
                {
                    var crit = result.WhatIfData.Criteria[j];
                    var isCost = string.Equals(crit.CriteriaType, CriteriaType.Cost, StringComparison.OrdinalIgnoreCase);
                    var sVal = supRow.Scores[j];
                    var rVal = runnerRow.Scores[j];
                    var better = isCost ? sVal < rVal - 1e-6 : sVal > rVal + 1e-6;
                    var worse = isCost ? sVal > rVal + 1e-6 : sVal < rVal - 1e-6;

                    if (better)
                    {
                        advantages.Add(string.Create(CultureInfo.InvariantCulture, $"{crit.CriteriaCode} ({sVal:0.##} vs {rVal:0.##})"));
                    }
                    else if (worse)
                    {
                        trailing.Add(string.Create(CultureInfo.InvariantCulture, $"{crit.CriteriaCode} ({sVal:0.##} vs {rVal:0.##})"));
                    }
                }

                if (advantages.Count > 0)
                {
                    brief.TopSupplierDrivers.Add($"{top1.SupplierCode} outperforms {runnerUp!.SupplierCode} on: {string.Join(", ", advantages.Take(4))}.");
                }
                if (trailing.Count > 0)
                {
                    brief.TradeOffRisks.Add($"{runnerUp!.SupplierCode} holds an edge over #1 on: {string.Join(", ", trailing.Take(3))} — verify contract SLA mitigation.");
                }
            }
        }

        if (brief.TopSupplierDrivers.Count == 0)
        {
            brief.TopSupplierDrivers.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{top1.SupplierCode} achieves the shortest weighted Euclidean distance to PIS ({top1.DistanceToPIS:0.0000})."));
        }

        if (result.SensitivityAnalysis != null)
        {
            brief.RobustnessVerdict = string.Create(
                CultureInfo.InvariantCulture,
                $"Sensitivity robustness is {result.SensitivityAnalysis.RobustnessPercentage:0.0}% across ±10%/±20% weight scenarios ({(result.SensitivityAnalysis.IsOverallRobust ? "Rank #1 holds in all tested shifts" : "Rank shifts detected under weight stress")}).");

            if (!result.SensitivityAnalysis.IsOverallRobust)
            {
                brief.TradeOffRisks.Add("Sensitivity analysis indicates rank #1 is responsive to weight shifts; review contract risk before finalizing.");
            }
        }
        else
        {
            brief.RobustnessVerdict = "Sensitivity scenario data was not computed for this batch.";
        }

        if (result.CrossValidation != null)
        {
            var cv = result.CrossValidation;
            var agreementTag = cv.AllMethodsAgreeTop1
                ? "Unanimous #1 consensus across AHP-TOPSIS, AHP-VIKOR, Hybrid 50/50, and Shannon Entropy"
                : "Mixed #1 consensus across objective/compromise methods";

            brief.CrossMethodVerdict = string.Create(
                CultureInfo.InvariantCulture,
                $"{agreementTag} (Spearman rho TOPSIS vs VIKOR = {cv.SpearmanTopsisVsVikor:0.000}; Kendall tau-b = {cv.KendallTopsisVsVikor:0.000}). Most sensitive criterion: {cv.MostCriticalCriterionCode ?? "None"}.");

            if (!string.IsNullOrWhiteSpace(cv.MostCriticalCriterionCode) &&
                cv.MostCriticalRelativeShiftPercent.HasValue &&
                Math.Abs(cv.MostCriticalRelativeShiftPercent.Value) <= 25.0)
            {
                brief.TradeOffRisks.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Critical weight threshold: criterion {cv.MostCriticalCriterionCode} flips Rank #1 after a {cv.MostCriticalRelativeShiftPercent.Value:+0.0;-0.0}% weight shift."));
            }
        }
        else
        {
            brief.CrossMethodVerdict = "Cross-method validation requires complete criterion matrices with >= 2 suppliers and criteria.";
        }

        if (brief.TradeOffRisks.Count == 0)
        {
            brief.TradeOffRisks.Add("No immediate sensitivity reversal or close-tie warning detected within the evaluated parameters.");
        }

        brief.RecommendedActionNote = gap < 0.03m
            ? $"Close margin ({gap:0.0000}) between #1 and #2: review VIKOR compromise set and document commercial rationale during Manager approval."
            : $"Proceed with formal review for {top1.SupplierCode}; all audit governance checks and human approval rules remain enforced.";

        return brief;
    }

    public static AiDecisionBriefResultViewModel? BuildDeterministicDecisionBriefFromReportData(ReportData data)
    {
        if (data?.TopsisResults == null || data.TopsisResults.Count == 0)
        {
            return null;
        }

        var vm = new DecisionResultViewModel
        {
            BatchId = data.Batch.BatchId,
            BatchCode = data.Batch.BatchCode,
            BatchName = data.Batch.BatchName,
            BatchStatus = data.Batch.Status,
            HasApproval = data.Approval != null,
            SelectedSupplierId = data.Approval?.SelectedSupplierId,
            SelectedSupplierCode = data.Approval?.SelectedSupplier?.SupplierCode,
            SelectedSupplierName = data.Approval?.SelectedSupplier?.SupplierName,
            SensitivityAnalysis = data.SensitivityAnalysis,
            Ranking = data.TopsisResults
                .OrderBy(r => r.RankNo)
                .Select(r => new DecisionRankingViewModel
                {
                    SupplierId = r.SupplierId,
                    SupplierCode = r.Supplier?.SupplierCode ?? $"SUP-{r.SupplierId}",
                    SupplierName = r.Supplier?.SupplierName ?? string.Empty,
                    DistanceToPIS = r.DistanceToPis,
                    DistanceToNIS = r.DistanceToNis,
                    ClosenessCoefficient = r.ClosenessCoefficient,
                    RankNo = r.RankNo
                })
                .ToList()
        };

        if (data.Batch.Criteria.Count > 0 && data.AhpWeights.Count > 0 && data.Scores.Count > 0)
        {
            var orderedCriteria = data.Batch.Criteria.OrderBy(c => c.CriteriaCode).ToList();
            var weightByCode = data.AhpWeights.ToDictionary(w => w.CriteriaCode, w => (double)w.WeightValue, StringComparer.OrdinalIgnoreCase);
            var scoreMap = data.Scores.ToDictionary(s => (s.SupplierId, s.CriteriaId), s => (double)s.ScoreValue);

            vm.WhatIfData = new DecisionWhatIfPayloadViewModel
            {
                Criteria = orderedCriteria.Select(c => new DecisionWhatIfCriterionViewModel
                {
                    CriteriaId = c.CriteriaId,
                    CriteriaCode = c.CriteriaCode,
                    CriteriaName = c.CriteriaName,
                    CriteriaType = c.CriteriaType,
                    BaseWeight = weightByCode.TryGetValue(c.CriteriaCode, out var w) ? w : 0.0
                }).ToList(),
                Suppliers = data.TopsisResults.OrderBy(r => r.RankNo).Select(r => new DecisionWhatIfSupplierViewModel
                {
                    SupplierId = r.SupplierId,
                    SupplierCode = r.Supplier?.SupplierCode ?? string.Empty,
                    SupplierName = r.Supplier?.SupplierName ?? string.Empty,
                    BaselineRank = r.RankNo,
                    BaselineCloseness = (double)r.ClosenessCoefficient,
                    Scores = orderedCriteria.Select(c => scoreMap.TryGetValue((r.SupplierId, c.CriteriaId), out var val) ? val : 0.0).ToList()
                }).ToList()
            };
        }

        return BuildDeterministicDecisionBrief(vm);
    }

    // =========================================================
    // 2. AI OVERRIDE JUSTIFICATION DRAFT COPILOT
    // =========================================================

    public async Task<AiOverrideDraftResultViewModel> GenerateOverrideDraftAsync(
        DecisionResultViewModel result,
        int selectedSupplierId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);

        var deterministic = BuildDeterministicOverrideDraft(result, selectedSupplierId);
        var schema = ParseSchema("""
        {
          "type": "object",
          "properties": {
            "draftJustification": { "type": "string" },
            "advantageCriteria": { "type": "array", "items": { "type": "string" } },
            "riskMitigations": { "type": "array", "items": { "type": "string" } }
          },
          "required": ["draftJustification", "advantageCriteria", "riskMitigations"]
        }
        """);

        var facts = JsonSerializer.Serialize(new
        {
            result.BatchCode,
            Selected = new
            {
                deterministic.SelectedSupplierCode,
                deterministic.SelectedSupplierName,
                deterministic.SelectedRank,
                deterministic.IsOverrideOfRank1
            },
            RecommendedRank1 = result.RecommendedSupplier?.SupplierCode,
            ObservedAdvantages = deterministic.AdvantageCriteria,
            ObservedMitigations = deterministic.RiskMitigations
        }, JsonOptions);

        var resp = await _transport.GenerateStructuredJsonAsync(new AiTransportRequest
        {
            Purpose = "OverrideDraft",
            SystemInstruction =
                "You are a procurement governance assistant helping a Manager write an audit-ready approval/override justification. Keep draftJustification concise (max 450 characters), factual, and strictly aligned to the provided numbers.",
            UserPrompt = "Draft a concise approval justification based on:\n" + facts,
            JsonSchema = schema
        }, cancellationToken);

        if (!resp.Success || string.IsNullOrWhiteSpace(resp.JsonText))
        {
            if (!string.IsNullOrWhiteSpace(resp.ErrorMessage))
            {
                deterministic.UsedFallback = true;
                deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
            }
            return deterministic;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<LlmOverridePayload>(resp.JsonText, JsonOptions);
            if (parsed == null || string.IsNullOrWhiteSpace(parsed.DraftJustification))
            {
                deterministic.UsedFallback = true;
                deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
                return deterministic;
            }

            var cleaned = parsed.DraftJustification.Trim();
            if (cleaned.Length > 480)
            {
                cleaned = cleaned[..477] + "...";
            }

            deterministic.ProviderLabel = resp.ProviderName;
            deterministic.UsedFallback = false;
            deterministic.DraftJustification = cleaned;
            if (parsed.AdvantageCriteria?.Count > 0)
            {
                deterministic.AdvantageCriteria = parsed.AdvantageCriteria.Where(s => !string.IsNullOrWhiteSpace(s)).Take(4).ToList();
            }
            if (parsed.RiskMitigations?.Count > 0)
            {
                deterministic.RiskMitigations = parsed.RiskMitigations.Where(s => !string.IsNullOrWhiteSpace(s)).Take(3).ToList();
            }
            return deterministic;
        }
        catch
        {
            deterministic.UsedFallback = true;
            deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
            return deterministic;
        }
    }

    public static AiOverrideDraftResultViewModel BuildDeterministicOverrideDraft(
        DecisionResultViewModel result,
        int selectedSupplierId)
    {
        var selected = result.Ranking.FirstOrDefault(r => r.SupplierId == selectedSupplierId)
            ?? result.RecommendedSupplier
            ?? throw new InvalidOperationException("No ranked suppliers are available.");

        var top1 = result.Ranking.OrderBy(r => r.RankNo).First();
        var isOverride = selected.SupplierId != top1.SupplierId;

        var advantages = new List<string>();
        var mitigations = new List<string>();

        if (isOverride && result.WhatIfData != null)
        {
            var selRow = result.WhatIfData.Suppliers.FirstOrDefault(s => s.SupplierId == selected.SupplierId);
            var topRow = result.WhatIfData.Suppliers.FirstOrDefault(s => s.SupplierId == top1.SupplierId);
            if (selRow != null && topRow != null)
            {
                for (var j = 0; j < result.WhatIfData.Criteria.Count && j < selRow.Scores.Count && j < topRow.Scores.Count; j++)
                {
                    var crit = result.WhatIfData.Criteria[j];
                    var isCost = string.Equals(crit.CriteriaType, CriteriaType.Cost, StringComparison.OrdinalIgnoreCase);
                    var sv = selRow.Scores[j];
                    var tv = topRow.Scores[j];
                    if ((isCost && sv < tv - 1e-6) || (!isCost && sv > tv + 1e-6))
                    {
                        advantages.Add(string.Create(CultureInfo.InvariantCulture, $"{crit.CriteriaCode} {crit.CriteriaName} ({sv:0.##} vs #1's {tv:0.##})"));
                    }
                    else if ((isCost && sv > tv + 1e-6) || (!isCost && sv < tv - 1e-6))
                    {
                        mitigations.Add(string.Create(CultureInfo.InvariantCulture, $"Monitor SLA on {crit.CriteriaCode} ({sv:0.##} vs #1's {tv:0.##})"));
                    }
                }
            }
        }

        if (!isOverride)
        {
            advantages.Add(string.Create(CultureInfo.InvariantCulture, $"TOPSIS Rank #1 leader with CC = {selected.ClosenessCoefficient:0.0000}"));
            if (result.CrossValidation?.AllMethodsAgreeTop1 == true)
            {
                advantages.Add("Confirmed Rank #1 across VIKOR, Hybrid 50/50, and Shannon Entropy models");
            }
        }

        string draftText;
        if (!isOverride)
        {
            draftText = string.Create(
                CultureInfo.InvariantCulture,
                $"Approved TOPSIS Rank #1 supplier {selected.SupplierCode} ({selected.SupplierName}, CC={selected.ClosenessCoefficient:0.0000}), aligned with AHP weighted criteria priorities.");
        }
        else if (advantages.Count > 0)
        {
            var advSummary = string.Join("; ", advantages.Take(2));
            draftText = string.Create(
                CultureInfo.InvariantCulture,
                $"Selected Rank #{selected.RankNo} {selected.SupplierCode} (CC={selected.ClosenessCoefficient:0.0000}) over #1 {top1.SupplierCode} (CC={top1.ClosenessCoefficient:0.0000}) due to superior {advSummary} and operational resilience.");
        }
        else
        {
            draftText = string.Create(
                CultureInfo.InvariantCulture,
                $"Selected Rank #{selected.RankNo} {selected.SupplierCode} (CC={selected.ClosenessCoefficient:0.0000}) over #1 {top1.SupplierCode} to mitigate single-source continuity risk and commercial terms.");
        }

        if (draftText.Length > 480)
        {
            draftText = draftText[..477] + "...";
        }

        return new AiOverrideDraftResultViewModel
        {
            ProviderLabel = "Built-in Analytical Copilot (Offline)",
            UsedFallback = false,
            SelectedSupplierId = selected.SupplierId,
            SelectedSupplierCode = selected.SupplierCode,
            SelectedSupplierName = selected.SupplierName,
            SelectedRank = selected.RankNo,
            IsOverrideOfRank1 = isOverride,
            DraftJustification = draftText,
            AdvantageCriteria = advantages,
            RiskMitigations = mitigations.Count > 0
                ? mitigations
                : new List<string> { "Standard post-award KPI tracking and quarterly scorecard review." }
        };
    }

    private static string BuildGroundedDecisionFacts(DecisionResultViewModel result)
    {
        return JsonSerializer.Serialize(new
        {
            result.BatchCode,
            result.BatchName,
            Ranking = result.Ranking.OrderBy(r => r.RankNo).Select(r => new
            {
                r.RankNo,
                r.SupplierCode,
                r.SupplierName,
                r.ClosenessCoefficient,
                r.DistanceToPIS,
                r.DistanceToNIS
            }),
            SensitivityRobustnessPercent = result.SensitivityAnalysis?.RobustnessPercentage,
            SensitivityOverallRobust = result.SensitivityAnalysis?.IsOverallRobust,
            CrossValidation = result.CrossValidation == null ? null : new
            {
                result.CrossValidation.AllMethodsAgreeTop1,
                result.CrossValidation.SpearmanTopsisVsVikor,
                result.CrossValidation.KendallTopsisVsVikor,
                result.CrossValidation.MostCriticalCriterionCode,
                result.CrossValidation.MostCriticalRelativeShiftPercent
            },
            Criteria = result.WhatIfData?.Criteria.Select(c => new
            {
                c.CriteriaCode,
                c.CriteriaName,
                c.CriteriaType,
                c.BaseWeight
            })
        }, JsonOptions);
    }

    private static JsonElement ParseSchema(string schemaJson)
    {
        using var doc = JsonDocument.Parse(schemaJson);
        return doc.RootElement.Clone();
    }

    private sealed class LlmDecisionBriefPayload
    {
        public string? ExecutiveHeadline { get; set; }
        public string? ExecutiveSummary { get; set; }
        public List<string>? TopSupplierDrivers { get; set; }
        public List<string>? TradeOffRisks { get; set; }
        public string? RobustnessVerdict { get; set; }
        public string? CrossMethodVerdict { get; set; }
        public string? RecommendedActionNote { get; set; }
    }

    private sealed class LlmOverridePayload
    {
        public string? DraftJustification { get; set; }
        public List<string>? AdvantageCriteria { get; set; }
        public List<string>? RiskMitigations { get; set; }
    }
}
