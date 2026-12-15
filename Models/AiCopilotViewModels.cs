using System.Text.Json;

namespace SupplierSelectionDSS.Models;

public class AiCopilotOptions
{
    public const string SectionName = "AiCopilot";

    public string Provider { get; set; } = "Offline";

    public bool AllowExternalProviders { get; set; } = false;

    public bool EnableDecisionBrief { get; set; } = false;

    public bool EnableOverrideDraft { get; set; } = false;

    public bool EnableRfqExtraction { get; set; } = false;

    public bool EnableAhpCoach { get; set; } = false;

    public bool AllowRawDocumentUpload { get; set; } = false;

    public bool MinimizeExternalPayload { get; set; } = true;

    public string GeminiEndpoint { get; set; } = "https://generativelanguage.googleapis.com/v1/interactions";

    public string GeminiModel { get; set; } = "gemini-4-hydrogen";

    public string? GeminiApiKey { get; set; }

    public string OpenAiCompatibleEndpoint { get; set; } = "http://localhost:11434/v1";

    public string OpenAiCompatibleModel { get; set; } = "qwen2.5:7b";

    public string? OpenAiCompatibleApiKey { get; set; }

    public bool EnableOpenAiCompatibleInAutoMode { get; set; } = false;

    public int TimeoutSeconds { get; set; } = 25;
}

public class AiDocumentAttachment
{
    public string FileName { get; set; } = string.Empty;

    public string MimeType { get; set; } = "text/plain";

    public byte[] RawBytes { get; set; } = Array.Empty<byte>();

    public string ExtractedText { get; set; } = string.Empty;
}

public class AiTransportRequest
{
    public string Purpose { get; set; } = "General";

    public string SystemInstruction { get; set; } = string.Empty;

    public string UserPrompt { get; set; } = string.Empty;

    public JsonElement? JsonSchema { get; set; }

    public IReadOnlyList<AiDocumentAttachment> Documents { get; set; } = Array.Empty<AiDocumentAttachment>();
}

public class AiTransportResponse
{
    public bool Success { get; set; }

    public string ProviderName { get; set; } = "Built-in Analytical Copilot";

    public string ModelName { get; set; } = "deterministic-dss-v1";

    public string? JsonText { get; set; }

    public string? ErrorMessage { get; set; }
}

public class AiDecisionBriefResultViewModel
{
    public string ProviderLabel { get; set; } = string.Empty;

    public string ModelName { get; set; } = string.Empty;

    public bool UsedFallback { get; set; }

    public string? FallbackNotice { get; set; }

    public string ExecutiveHeadline { get; set; } = string.Empty;

    public string ExecutiveSummary { get; set; } = string.Empty;

    public List<string> TopSupplierDrivers { get; set; } = new();

    public List<string> TradeOffRisks { get; set; } = new();

    public string RobustnessVerdict { get; set; } = string.Empty;

    public string CrossMethodVerdict { get; set; } = string.Empty;

    public string RecommendedActionNote { get; set; } = string.Empty;

    public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;
}

public class AiOverrideDraftResultViewModel
{
    public string ProviderLabel { get; set; } = string.Empty;

    public bool UsedFallback { get; set; }

    public int SelectedSupplierId { get; set; }

    public string SelectedSupplierCode { get; set; } = string.Empty;

    public string SelectedSupplierName { get; set; } = string.Empty;

    public int SelectedRank { get; set; }

    public bool IsOverrideOfRank1 { get; set; }

    public string DraftJustification { get; set; } = string.Empty;

    public List<string> AdvantageCriteria { get; set; } = new();

    public List<string> RiskMitigations { get; set; } = new();
}

public class AiRfqExtractedCellViewModel
{
    public int SupplierId { get; set; }

    public string SupplierCode { get; set; } = string.Empty;

    public string SupplierName { get; set; } = string.Empty;

    public int CriteriaId { get; set; }

    public string CriteriaCode { get; set; } = string.Empty;

    public string CriteriaName { get; set; } = string.Empty;

    public string? Unit { get; set; }

    public decimal? ExistingScore { get; set; }

    public decimal ProposedScore { get; set; }

    public string Confidence { get; set; } = "Medium";

    public string SourceFile { get; set; } = string.Empty;

    public string SourceSnippet { get; set; } = string.Empty;
}

public class AiRfqExtractionResultViewModel
{
    public int BatchId { get; set; }

    public string BatchCode { get; set; } = string.Empty;

    public string ProviderLabel { get; set; } = string.Empty;

    public bool UsedFallback { get; set; }

    public int ProcessedDocumentCount { get; set; }

    public List<string> Warnings { get; set; } = new();

    public List<AiRfqExtractedCellViewModel> Candidates { get; set; } = new();
}

public class AiAhpPairSuggestionViewModel
{
    public int CriteriaRowId { get; set; }

    public string CriteriaRowCode { get; set; } = string.Empty;

    public string CriteriaRowName { get; set; } = string.Empty;

    public int CriteriaColId { get; set; }

    public string CriteriaColCode { get; set; } = string.Empty;

    public string CriteriaColName { get; set; } = string.Empty;

    public string ScaleCode { get; set; } = "1";

    public decimal NumericValue { get; set; } = 1m;

    public string Rationale { get; set; } = string.Empty;
}

public class AiAhpSuggestionResultViewModel
{
    public int BatchId { get; set; }

    public string ProviderLabel { get; set; } = string.Empty;

    public bool UsedFallback { get; set; }

    public bool WasRepairedForConsistency { get; set; }

    public double ProjectedCR { get; set; }

    public bool ProjectedIsConsistent { get; set; }

    public string OverallRationale { get; set; } = string.Empty;

    public List<AHPWeightViewModel> ProjectedWeights { get; set; } = new();

    public List<AiAhpPairSuggestionViewModel> Pairs { get; set; } = new();
}

public class AhpTransitivityCycleViewModel
{
    public string TripleLabel { get; set; } = string.Empty;

    public string Severity { get; set; } = "Moderate";

    public double LogDiscrepancy { get; set; }

    public string Explanation { get; set; } = string.Empty;
}
