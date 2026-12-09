using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Infrastructure.AI;
using SupplierSelectionDSS.Infrastructure.Exports;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class AiCopilotMultiProviderTests
{
    private sealed class CapturingHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string, HttpResponseMessage> _responder;

        public string? LastRequestUrl { get; private set; }
        public string? LastRequestBody { get; private set; }
        public Dictionary<string, string> LastHeaders { get; } = new(StringComparer.OrdinalIgnoreCase);

        public CapturingHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
        {
            _responder = responder;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestUrl = request.RequestUri?.ToString();
            LastHeaders.Clear();
            foreach (var h in request.Headers)
            {
                LastHeaders[h.Key] = string.Join(",", h.Value);
            }

            LastRequestBody = request.Content != null
                ? await request.Content.ReadAsStringAsync(cancellationToken)
                : null;

            return _responder(request, LastRequestBody ?? string.Empty);
        }
    }

    private sealed class StubHttpClientFactory : IHttpClientFactory
    {
        private readonly HttpMessageHandler _handler;

        public StubHttpClientFactory(HttpMessageHandler handler)
        {
            _handler = handler;
        }

        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);
    }

    private static DecisionResultViewModel CreateSampleDecisionResult()
    {
        return new DecisionResultViewModel
        {
            BatchId = 42,
            BatchCode = "BATCH-2026-Q4",
            BatchName = "Q4 CNC Steel Tender",
            BatchStatus = BatchStatus.Completed,
            Ranking = new List<DecisionRankingViewModel>
            {
                new()
                {
                    SupplierId = 1,
                    SupplierCode = "SUP01",
                    SupplierName = "Apex Precision",
                    DistanceToPIS = 0.0412m,
                    DistanceToNIS = 0.1490m,
                    ClosenessCoefficient = 0.7834m,
                    RankNo = 1
                },
                new()
                {
                    SupplierId = 2,
                    SupplierCode = "SUP02",
                    SupplierName = "Beta Alloys",
                    DistanceToPIS = 0.0880m,
                    DistanceToNIS = 0.1050m,
                    ClosenessCoefficient = 0.5440m,
                    RankNo = 2
                }
            },
            SensitivityAnalysis = new SensitivityAnalysisResultViewModel
            {
                RobustnessPercentage = 91.7,
                IsOverallRobust = true
            },
            WhatIfData = new DecisionWhatIfPayloadViewModel
            {
                Criteria = new List<DecisionWhatIfCriterionViewModel>
                {
                    new() { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, BaseWeight = 0.45 },
                    new() { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, BaseWeight = 0.55 }
                },
                Suppliers = new List<DecisionWhatIfSupplierViewModel>
                {
                    new() { SupplierId = 1, SupplierCode = "SUP01", SupplierName = "Apex Precision", Scores = new List<double> { 210.0, 9.2 } },
                    new() { SupplierId = 2, SupplierCode = "SUP02", SupplierName = "Beta Alloys", Scores = new List<double> { 198.0, 7.6 } }
                }
            }
        };
    }

    [Fact]
    public async Task GeminiInteractionsTransport_NormalizesDeprecatedModel_SetsStoreFalse_AndSendsDocumentBlock()
    {
        var geminiResponsePayload = """
        {
          "steps": [
            {
              "type": "thought",
              "content": [{ "type": "text", "text": "Checking SUP01 metrics." }]
            },
            {
              "type": "model_output",
              "content": [{ "type": "text", "text": "```json\n{\"executiveHeadline\":\"SUP01 leads with 0.7834 CC\",\"executiveSummary\":\"SUP01 ranks #1 clearly across C01 and C02.\",\"topSupplierDrivers\":[\"Higher quality score\"],\"tradeOffRisks\":[\"Marginally higher unit price\"],\"robustnessVerdict\":\"91.7% robust\",\"crossMethodVerdict\":\"Consistent\",\"recommendedActionNote\":\"Proceed to committee approval.\"}\n```" }]
            }
          ]
        }
        """;

        var handler = new CapturingHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(geminiResponsePayload, Encoding.UTF8, "application/json")
        });

        var options = Options.Create(new AiCopilotOptions
        {
            Provider = "Gemini",
            GeminiEndpoint = "https://generativelanguage.googleapis.com/v1/interactions",
            GeminiModel = "gemini-2.5-flash",
            GeminiApiKey = "test-gemini-key"
        });

        var transport = new MultiProviderAiTransport(new StubHttpClientFactory(handler), options);

        var resp = await transport.GenerateStructuredJsonAsync(new AiTransportRequest
        {
            SystemInstruction = "Analyze suppliers",
            UserPrompt = "Summarize batch",
            Documents = new List<AiDocumentAttachment>
            {
                new()
                {
                    FileName = "quote.pdf",
                    MimeType = "application/pdf",
                    RawBytes = Encoding.ASCII.GetBytes("%PDF-1.4 sample"),
                    ExtractedText = "SUP01 quote"
                }
            }
        });

        resp.Success.Should().BeTrue();
        resp.ModelName.Should().Be("gemini-4-hydrogen");
        resp.JsonText.Should().Contain("SUP01 leads");

        handler.LastRequestUrl.Should().Be("https://generativelanguage.googleapis.com/v1/interactions");
        handler.LastHeaders.Should().ContainKey("x-goog-api-key").WhoseValue.Should().Be("test-gemini-key");

        using var sentDoc = JsonDocument.Parse(handler.LastRequestBody!);
        sentDoc.RootElement.GetProperty("model").GetString().Should().Be("gemini-4-hydrogen");
        sentDoc.RootElement.GetProperty("store").GetBoolean().Should().BeFalse();
        var inputArr = sentDoc.RootElement.GetProperty("input").EnumerateArray().ToList();
        inputArr.Should().Contain(el =>
            el.GetProperty("type").GetString() == "document" &&
            el.GetProperty("mime_type").GetString() == "application/pdf");
    }

    [Fact]
    public async Task OpenAiCompatibleTransport_CallsChatCompletions_AndBuildsBrief()
    {
        var openAiResponse = """
        {
          "choices": [
            {
              "message": {
                "content": "{\"executiveHeadline\":\"SUP01 ranks #1 in Q4 tender\",\"executiveSummary\":\"Verified TOPSIS output ranks SUP01 first (0.7834) ahead of SUP02.\",\"topSupplierDrivers\":[\"C02 Quality lead\"],\"tradeOffRisks\":[\"Price premium vs SUP02\"],\"robustnessVerdict\":\"Stable at 91.7%\",\"crossMethodVerdict\":\"Aligned\",\"recommendedActionNote\":\"Proceed to approval.\"}"
              }
            }
          ]
        }
        """;

        var handler = new CapturingHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(openAiResponse, Encoding.UTF8, "application/json")
        });

        var options = Options.Create(new AiCopilotOptions
        {
            Provider = "OpenAiCompatible",
            OpenAiCompatibleEndpoint = "http://localhost:11434/v1",
            OpenAiCompatibleModel = "qwen2.5:7b"
        });

        var transport = new MultiProviderAiTransport(new StubHttpClientFactory(handler), options);
        var copilot = new AiCopilotService(transport, new AHPCalculationService());

        var brief = await copilot.GenerateDecisionBriefAsync(CreateSampleDecisionResult());

        handler.LastRequestUrl.Should().Be("http://localhost:11434/v1/chat/completions");
        brief.UsedFallback.Should().BeFalse();
        brief.ProviderLabel.Should().Be("OpenAI-Compatible LLM");
        brief.ExecutiveHeadline.Should().Contain("SUP01");
    }

    [Fact]
    public async Task TransportHttpFailure_AutomaticallyFallsBackToDeterministicBrief()
    {
        var handler = new CapturingHttpHandler((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("{\"error\":\"upstream overloaded\"}", Encoding.UTF8, "application/json")
        });

        var options = Options.Create(new AiCopilotOptions
        {
            Provider = "Gemini",
            GeminiApiKey = "test-key"
        });

        var transport = new MultiProviderAiTransport(new StubHttpClientFactory(handler), options);
        var copilot = new AiCopilotService(transport, new AHPCalculationService());

        var brief = await copilot.GenerateDecisionBriefAsync(CreateSampleDecisionResult());

        brief.UsedFallback.Should().BeTrue();
        brief.ProviderLabel.Should().Contain("Offline Analytical Fallback");
        brief.FallbackNotice.Should().Contain("500");
        brief.ExecutiveHeadline.Should().Contain("SUP01");
        brief.TopSupplierDrivers.Should().NotBeEmpty();
    }

    [Fact]
    public async Task GenerateOverrideDraftAsync_Enforces500CharLimit_AndFlagsNonTop1Selection()
    {
        var copilot = AiCopilotService.CreateOfflineDefault();
        var result = CreateSampleDecisionResult();

        var draft = await copilot.GenerateOverrideDraftAsync(result, selectedSupplierId: 2);

        draft.SelectedSupplierCode.Should().Be("SUP02");
        draft.IsOverrideOfRank1.Should().BeTrue();
        draft.DraftJustification.Length.Should().BeLessThanOrEqualTo(500);
        draft.DraftJustification.Should().Contain("SUP02");
        draft.AdvantageCriteria.Should().NotBeEmpty();
    }

    [Fact]
    public void QuestPdfReportExporter_WithExecutiveBrief_WritesValidPdfHeader()
    {
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;

        var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
        var s1 = new Supplier { SupplierId = 1, SupplierCode = "SUP01", SupplierName = "Apex Precision", Status = EntityStatus.Active };
        var s2 = new Supplier { SupplierId = 2, SupplierCode = "SUP02", SupplierName = "Beta Alloys", Status = EntityStatus.Active };

        var batch = new EvaluationBatch
        {
            BatchId = 42,
            BatchCode = "BATCH-2026-Q4",
            BatchName = "Q4 CNC Steel Tender",
            Status = BatchStatus.Completed,
            Group = new ProductGroup { GroupId = 1, GroupCode = "STL", GroupName = "Steel" },
            Criteria = new List<Criterion> { c1 },
            Suppliers = new List<Supplier> { s1, s2 }
        };

        var brief = AiCopilotService.BuildDeterministicDecisionBrief(CreateSampleDecisionResult());

        var reportData = new ReportData
        {
            Batch = batch,
            RoundNumber = 1,
            AhpWeights = new List<ReportAHPWeight>
            {
                new() { CriteriaCode = "C01", CriteriaName = "Unit Price", WeightValue = 1.0000m }
            },
            TopsisResults = new List<TopsisResult>
            {
                new() { SupplierId = 1, Supplier = s1, DistanceToPis = 0.04m, DistanceToNis = 0.14m, ClosenessCoefficient = 0.78m, RankNo = 1 },
                new() { SupplierId = 2, Supplier = s2, DistanceToPis = 0.08m, DistanceToNis = 0.10m, ClosenessCoefficient = 0.54m, RankNo = 2 }
            },
            ExecutiveBrief = brief
        };

        var tmpPath = Path.Combine(Path.GetTempPath(), $"dss-phase3-brief-{Guid.NewGuid():N}.pdf");
        try
        {
            QuestPdfReportExporter.ExportToFile(reportData, tmpPath);
            var pdfBytes = File.ReadAllBytes(tmpPath);
            pdfBytes.Length.Should().BeGreaterThan(1000);
            Encoding.ASCII.GetString(pdfBytes, 0, 5).Should().Be("%PDF-");
        }
        finally
        {
            if (File.Exists(tmpPath))
            {
                File.Delete(tmpPath);
            }
        }
    }

    [Fact]
    public void Phase3AuditActions_FitDatabaseColumnConstraintAndAreDistinct()
    {
        var actions = new[]
        {
            AuditActions.GenerateAiDecisionBrief,
            AuditActions.GenerateAiOverrideDraft,
            AuditActions.ExtractAiRfqScores,
            AuditActions.SuggestAiAhpMatrix
        };

        actions.Should().OnlyHaveUniqueItems();
        actions.Should().AllSatisfy(a =>
        {
            a.Should().NotBeNullOrWhiteSpace();
            a.Length.Should().BeLessThanOrEqualTo(50);
        });
    }
}
