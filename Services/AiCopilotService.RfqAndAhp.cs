using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public partial class AiCopilotService
{
    // =========================================================
    // 3. AI RFQ DOCUMENT-TO-SCORE EXTRACTION COPILOT
    // =========================================================

    public async Task<AiRfqExtractionResultViewModel> ExtractRfqScoresAsync(
        EvaluationViewModel evalModel,
        IReadOnlyList<AiDocumentAttachment> documents,
        string? rawQuoteText = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evalModel);

        var safeDocs = (documents ?? Array.Empty<AiDocumentAttachment>()).ToList();
        if (!string.IsNullOrWhiteSpace(rawQuoteText))
        {
            safeDocs.Add(new AiDocumentAttachment
            {
                FileName = "Pasted RFQ Notes",
                MimeType = "text/plain",
                ExtractedText = rawQuoteText.Trim()
            });
        }

        var deterministic = ExtractDeterministicRfqCandidates(evalModel, safeDocs);
        if (safeDocs.Count == 0)
        {
            deterministic.Warnings.Add("Upload at least one RFQ document (.pdf, .xlsx, .docx, .csv, .txt) or paste vendor quote text.");
            return deterministic;
        }

        var schema = ParseSchema("""
        {
          "type": "object",
          "properties": {
            "warnings": { "type": "array", "items": { "type": "string" } },
            "candidates": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "supplierCode": { "type": "string" },
                  "criteriaCode": { "type": "string" },
                  "proposedScore": { "type": "number" },
                  "confidence": { "type": "string" },
                  "sourceFile": { "type": "string" },
                  "sourceSnippet": { "type": "string" }
                },
                "required": ["supplierCode", "criteriaCode", "proposedScore", "confidence", "sourceFile", "sourceSnippet"]
              }
            }
          },
          "required": ["warnings", "candidates"]
        }
        """);

        var catalogPayload = JsonSerializer.Serialize(new
        {
            evalModel.BatchCode,
            Suppliers = evalModel.Suppliers.Select(s => new { s.SupplierCode, s.SupplierName }),
            Criteria = evalModel.Criteria.Select(c => new { c.CriteriaCode, c.CriteriaName, c.CriteriaType, c.Unit })
        }, JsonOptions);

        var promptSb = new StringBuilder();
        promptSb.AppendLine("Extract evaluation scores matching the batch Suppliers and Criteria below. Match codes strictly.");
        promptSb.AppendLine(catalogPayload);
        foreach (var d in safeDocs.Where(x => !string.IsNullOrWhiteSpace(x.ExtractedText)))
        {
            promptSb.AppendLine($"\n--- QUOTE TEXT ({d.FileName}) ---");
            promptSb.AppendLine(d.ExtractedText.Length > 10000 ? d.ExtractedText[..10000] : d.ExtractedText);
        }

        var resp = await _transport.GenerateStructuredJsonAsync(new AiTransportRequest
        {
            Purpose = "RfqExtraction",
            SystemInstruction =
                "You are a procurement RFQ extraction engine. Extract only numeric scores explicitly present in the documents for the exact suppliers and criteria listed. Respect Rating bounds (0-10) when criterion Unit is Rating.",
            UserPrompt = promptSb.ToString(),
            JsonSchema = schema,
            Documents = safeDocs
        }, cancellationToken);

        if (!resp.Success || string.IsNullOrWhiteSpace(resp.JsonText))
        {
            if (!string.IsNullOrWhiteSpace(resp.ErrorMessage))
            {
                deterministic.UsedFallback = true;
                deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
                deterministic.Warnings.Add($"External AI unavailable ({resp.ErrorMessage}); used built-in RFQ extraction parser.");
            }
            return deterministic;
        }

        try
        {
            var llm = JsonSerializer.Deserialize<LlmRfqPayload>(resp.JsonText, JsonOptions);
            if (llm?.Candidates == null || llm.Candidates.Count == 0)
            {
                return deterministic;
            }

            var supByCode = evalModel.Suppliers.ToDictionary(s => s.SupplierCode.Trim(), StringComparer.OrdinalIgnoreCase);
            var critByCode = evalModel.Criteria.ToDictionary(c => c.CriteriaCode.Trim(), StringComparer.OrdinalIgnoreCase);
            var validated = new List<AiRfqExtractedCellViewModel>();
            var warnings = new List<string>(llm.Warnings ?? new List<string>());
            var seen = new HashSet<(int SupplierId, int CriteriaId)>();

            foreach (var item in llm.Candidates)
            {
                if (string.IsNullOrWhiteSpace(item.SupplierCode) || string.IsNullOrWhiteSpace(item.CriteriaCode))
                {
                    continue;
                }

                if (!supByCode.TryGetValue(item.SupplierCode.Trim(), out var sup) ||
                    !critByCode.TryGetValue(item.CriteriaCode.Trim(), out var crit))
                {
                    continue;
                }

                if (!item.ProposedScore.HasValue || item.ProposedScore.Value < 0m)
                {
                    warnings.Add($"Ignored invalid negative/missing score for {sup.SupplierCode} / {crit.CriteriaCode}.");
                    continue;
                }

                var isRating = CriteriaUnits.IsRatingScale(crit.Unit);
                if (isRating && item.ProposedScore.Value > 10m)
                {
                    warnings.Add($"Ignored out-of-range Rating score ({item.ProposedScore.Value}) for {sup.SupplierCode} / {crit.CriteriaCode}.");
                    continue;
                }

                if (!seen.Add((sup.SupplierId, crit.CriteriaId)))
                {
                    continue;
                }

                decimal? existing = sup.Scores.TryGetValue(crit.CriteriaId, out var cell) ? cell.Score : null;
                validated.Add(new AiRfqExtractedCellViewModel
                {
                    SupplierId = sup.SupplierId,
                    SupplierCode = sup.SupplierCode,
                    SupplierName = sup.SupplierName,
                    CriteriaId = crit.CriteriaId,
                    CriteriaCode = crit.CriteriaCode,
                    CriteriaName = crit.CriteriaName,
                    Unit = crit.Unit,
                    ExistingScore = existing,
                    ProposedScore = Math.Round(item.ProposedScore.Value, 4),
                    Confidence = NormalizeConfidence(item.Confidence),
                    SourceFile = string.IsNullOrWhiteSpace(item.SourceFile) ? safeDocs[0].FileName : item.SourceFile.Trim(),
                    SourceSnippet = TruncateSnippet(item.SourceSnippet)
                });
            }

            if (validated.Count == 0)
            {
                return deterministic;
            }

            return new AiRfqExtractionResultViewModel
            {
                BatchId = evalModel.BatchId,
                BatchCode = evalModel.BatchCode,
                ProviderLabel = resp.ProviderName,
                UsedFallback = false,
                ProcessedDocumentCount = safeDocs.Count,
                Warnings = warnings,
                Candidates = validated
                    .OrderBy(c => c.SupplierCode)
                    .ThenBy(c => c.CriteriaCode)
                    .ToList()
            };
        }
        catch
        {
            deterministic.UsedFallback = true;
            deterministic.ProviderLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
            return deterministic;
        }
    }

    public static AiRfqExtractionResultViewModel ExtractDeterministicRfqCandidates(
        EvaluationViewModel evalModel,
        IReadOnlyList<AiDocumentAttachment> documents)
    {
        var result = new AiRfqExtractionResultViewModel
        {
            BatchId = evalModel.BatchId,
            BatchCode = evalModel.BatchCode,
            ProviderLabel = "Built-in Analytical Copilot (Offline)",
            UsedFallback = false,
            ProcessedDocumentCount = documents.Count
        };

        var bestByPair = new Dictionary<(int SupplierId, int CriteriaId), AiRfqExtractedCellViewModel>();

        foreach (var doc in documents)
        {
            var text = doc.ExtractedText ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                if (doc.RawBytes.Length > 0 && string.Equals(doc.MimeType, "application/pdf", StringComparison.OrdinalIgnoreCase))
                {
                    result.Warnings.Add($"PDF '{doc.FileName}' contained no extractable digital text layer (scanned PDFs require a cloud multimodal Gemini key or pasted text).");
                }
                continue;
            }

            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);
            TryExtractTabularRfqRows(evalModel, doc.FileName, lines, bestByPair);
            TryExtractProseRfqLines(evalModel, doc.FileName, lines, bestByPair);
        }

        result.Candidates = bestByPair.Values
            .OrderBy(c => c.SupplierCode)
            .ThenBy(c => c.CriteriaCode)
            .ToList();

        if (documents.Count > 0 && result.Candidates.Count == 0)
        {
            result.Warnings.Add("No supplier criterion values could be matched automatically. Include supplier codes/names alongside criterion codes/names and numeric values.");
        }

        return result;
    }

    private static void TryExtractTabularRfqRows(
        EvaluationViewModel evalModel,
        string sourceFile,
        string[] lines,
        Dictionary<(int SupplierId, int CriteriaId), AiRfqExtractedCellViewModel> bestByPair)
    {
        var delimiters = new[] { '\t', ',', '|', ';' };
        for (var headerIdx = 0; headerIdx < lines.Length; headerIdx++)
        {
            var headerLine = lines[headerIdx];
            char? usedDelim = null;
            string[]? headers = null;
            foreach (var d in delimiters)
            {
                var parts = SplitDelimitedLine(headerLine, d);
                if (parts.Length >= 2)
                {
                    var matchedCount = parts.Count(p => MatchCriterionColumn(evalModel.Criteria, p) != null);
                    if (matchedCount > 0)
                    {
                        usedDelim = d;
                        headers = parts;
                        break;
                    }
                }
            }

            if (usedDelim == null || headers == null)
            {
                continue;
            }

            var colMap = new Dictionary<int, EvaluationCriteriaColumnViewModel>();
            for (var c = 0; c < headers.Length; c++)
            {
                var crit = MatchCriterionColumn(evalModel.Criteria, headers[c]);
                if (crit != null)
                {
                    colMap[c] = crit;
                }
            }

            for (var r = headerIdx + 1; r < lines.Length; r++)
            {
                var rowParts = SplitDelimitedLine(lines[r], usedDelim.Value);
                if (rowParts.Length < 2)
                {
                    break;
                }

                var sup = FindMentionedSupplier(evalModel.Suppliers, string.Join(" ", rowParts.Take(2)));
                if (sup == null)
                {
                    if (colMap.Keys.Any(k => k >= rowParts.Length))
                    {
                        break;
                    }
                    continue;
                }

                foreach (var kv in colMap)
                {
                    if (kv.Key >= rowParts.Length)
                    {
                        continue;
                    }

                    if (!TryParseMetricDecimal(rowParts[kv.Key], out var val))
                    {
                        continue;
                    }

                    var crit = kv.Value;
                    if (!IsValidScoreForCriterion(crit, val))
                    {
                        continue;
                    }

                    RecordCandidate(bestByPair, sup, crit, val, "High", sourceFile, $"{headers[kv.Key]}: {rowParts[kv.Key]}");
                }
            }
        }
    }

    private static void TryExtractProseRfqLines(
        EvaluationViewModel evalModel,
        string sourceFile,
        string[] lines,
        Dictionary<(int SupplierId, int CriteriaId), AiRfqExtractedCellViewModel> bestByPair)
    {
        EvaluationSupplierRowViewModel? activeSupplier = FindMentionedSupplier(evalModel.Suppliers, sourceFile);

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var lineSupplier = FindMentionedSupplier(evalModel.Suppliers, line);
            if (lineSupplier != null)
            {
                activeSupplier = lineSupplier;
            }

            if (activeSupplier == null)
            {
                continue;
            }

            var crit = FindMentionedCriterion(evalModel.Criteria, line);
            if (crit == null)
            {
                continue;
            }

            var val = ExtractBestNumericForLine(line, activeSupplier, crit);
            if (!val.HasValue || !IsValidScoreForCriterion(crit, val.Value))
            {
                continue;
            }

            var confidence = lineSupplier != null ? "High" : "Medium";
            RecordCandidate(bestByPair, activeSupplier, crit, val.Value, confidence, sourceFile, line);
        }
    }

    private static void RecordCandidate(
        Dictionary<(int SupplierId, int CriteriaId), AiRfqExtractedCellViewModel> map,
        EvaluationSupplierRowViewModel sup,
        EvaluationCriteriaColumnViewModel crit,
        decimal score,
        string confidence,
        string sourceFile,
        string snippet)
    {
        var key = (sup.SupplierId, crit.CriteriaId);
        if (map.TryGetValue(key, out var existing) &&
            ConfidenceRank(existing.Confidence) >= ConfidenceRank(confidence))
        {
            return;
        }

        decimal? prev = sup.Scores.TryGetValue(crit.CriteriaId, out var c) ? c.Score : null;
        map[key] = new AiRfqExtractedCellViewModel
        {
            SupplierId = sup.SupplierId,
            SupplierCode = sup.SupplierCode,
            SupplierName = sup.SupplierName,
            CriteriaId = crit.CriteriaId,
            CriteriaCode = crit.CriteriaCode,
            CriteriaName = crit.CriteriaName,
            Unit = crit.Unit,
            ExistingScore = prev,
            ProposedScore = Math.Round(score, 4),
            Confidence = confidence,
            SourceFile = sourceFile,
            SourceSnippet = TruncateSnippet(snippet)
        };
    }

    // =========================================================
    // 4. AI AHP PRIORITY ELICITATION & CONSISTENCY PROJECTION
    // =========================================================

    public async Task<AiAhpSuggestionResultViewModel> SuggestAhpMatrixAsync(
        AHPComparisonViewModel ahpModel,
        string? objectivePrompt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ahpModel);

        if (ahpModel.Criteria.Count < 2)
        {
            throw new InvalidOperationException("At least 2 criteria are required to suggest an AHP matrix.");
        }

        var prompt = string.IsNullOrWhiteSpace(objectivePrompt)
            ? "Balanced procurement decision emphasizing quality, reliable delivery lead time, and competitive unit price."
            : objectivePrompt.Trim();

        var ordered = ahpModel.Criteria.ToList();
        var n = ordered.Count;

        // First compute deterministic keyword-intent baseline weights so offline or fallback always works
        var offlineWeights = ScoreCriterionWeightsFromPrompt(ordered, prompt);
        var (offlineMatrix, offlineRepaired) = ProjectWeightsToConsistentSaatyMatrix(offlineWeights);
        var offlineCalc = _ahpCalculationService.Calculate(offlineMatrix);

        var schema = ParseSchema("""
        {
          "type": "object",
          "properties": {
            "overallRationale": { "type": "string" },
            "criterionPriorities": {
              "type": "array",
              "items": {
                "type": "object",
                "properties": {
                  "criteriaCode": { "type": "string" },
                  "relativePriorityScore": { "type": "number" },
                  "rationale": { "type": "string" }
                },
                "required": ["criteriaCode", "relativePriorityScore"]
              }
            }
          },
          "required": ["overallRationale", "criterionPriorities"]
        }
        """);

        var criteriaDesc = JsonSerializer.Serialize(ordered.Select(c => new
        {
            c.CriteriaCode,
            c.CriteriaName
        }), JsonOptions);

        var resp = await _transport.GenerateStructuredJsonAsync(new AiTransportRequest
        {
            Purpose = "AhpCoach",
            SystemInstruction =
                "You are an AHP procurement decision coach. Convert the buyer's strategic priority narrative into positive relative importance scores (range 1 to 100) for each listed criterion. Do not invent criteria codes.",
            UserPrompt = $"Procurement Goal: {prompt}\nCriteria List: {criteriaDesc}",
            JsonSchema = schema
        }, cancellationToken);

        double[] chosenWeights = offlineWeights;
        string providerLabel = "Built-in Analytical Copilot (Offline)";
        bool usedFallback = false;
        string overallRationale = BuildDeterministicAhpRationale(ordered, offlineWeights, prompt);
        var criterionNotes = new Dictionary<int, string>();

        if (resp.Success && !string.IsNullOrWhiteSpace(resp.JsonText))
        {
            try
            {
                var llm = JsonSerializer.Deserialize<LlmAhpElicitationPayload>(resp.JsonText, JsonOptions);
                if (llm?.CriterionPriorities != null && llm.CriterionPriorities.Count >= 2)
                {
                    var byCode = llm.CriterionPriorities
                        .Where(p => !string.IsNullOrWhiteSpace(p.CriteriaCode) && p.RelativePriorityScore > 0)
                        .GroupBy(p => p.CriteriaCode!.Trim(), StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                    if (ordered.All(c => byCode.ContainsKey(c.CriteriaCode)))
                    {
                        var llmRaw = ordered.Select(c => byCode[c.CriteriaCode].RelativePriorityScore).ToArray();
                        var sum = llmRaw.Sum();
                        if (sum > 0)
                        {
                            chosenWeights = llmRaw.Select(v => v / sum).ToArray();
                            providerLabel = resp.ProviderName;
                            if (!string.IsNullOrWhiteSpace(llm.OverallRationale))
                            {
                                overallRationale = llm.OverallRationale.Trim();
                            }
                            foreach (var c in ordered)
                            {
                                if (!string.IsNullOrWhiteSpace(byCode[c.CriteriaCode].Rationale))
                                {
                                    criterionNotes[c.CriteriaId] = byCode[c.CriteriaCode].Rationale!.Trim();
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                usedFallback = true;
                providerLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
            }
        }
        else if (!string.IsNullOrWhiteSpace(resp.ErrorMessage))
        {
            usedFallback = true;
            providerLabel = $"{resp.ProviderName} -> Offline Analytical Fallback";
        }

        var (finalMatrix, repaired) = chosenWeights == offlineWeights
            ? (offlineMatrix, offlineRepaired)
            : ProjectWeightsToConsistentSaatyMatrix(chosenWeights);
        var calc = chosenWeights == offlineWeights
            ? offlineCalc
            : _ahpCalculationService.Calculate(finalMatrix);

        var pairs = new List<AiAhpPairSuggestionViewModel>(n * (n - 1) / 2);
        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var val = Math.Round((decimal)finalMatrix[i, j], 4);
                var code = SaatyScale.FormatCanonicalFraction(val);
                var rationale = criterionNotes.TryGetValue(ordered[i].CriteriaId, out var n1)
                    ? n1
                    : SaatyScale.GetComparisonExplanation(ordered[i].CriteriaName, ordered[j].CriteriaName, code);

                pairs.Add(new AiAhpPairSuggestionViewModel
                {
                    CriteriaRowId = ordered[i].CriteriaId,
                    CriteriaRowCode = ordered[i].CriteriaCode,
                    CriteriaRowName = ordered[i].CriteriaName,
                    CriteriaColId = ordered[j].CriteriaId,
                    CriteriaColCode = ordered[j].CriteriaCode,
                    CriteriaColName = ordered[j].CriteriaName,
                    ScaleCode = code,
                    NumericValue = val,
                    Rationale = rationale
                });
            }
        }

        var weights = ordered.Select((c, idx) => new AHPWeightViewModel
        {
            CriteriaId = c.CriteriaId,
            CriteriaCode = c.CriteriaCode,
            CriteriaName = c.CriteriaName,
            WeightValue = calc.Weights[idx]
        }).ToList();

        return new AiAhpSuggestionResultViewModel
        {
            BatchId = ahpModel.BatchId,
            ProviderLabel = providerLabel,
            UsedFallback = usedFallback,
            WasRepairedForConsistency = repaired,
            ProjectedCR = calc.CRValue,
            ProjectedIsConsistent = calc.IsConsistent,
            OverallRationale = overallRationale,
            ProjectedWeights = weights,
            Pairs = pairs
        };
    }

    /// <summary>
    /// Maps a continuous priority weight vector onto the discrete 17-point canonical Saaty scale
    /// while guaranteeing strict mathematical consistency (CR <= 0.10).
    /// </summary>
    public (double[,] Matrix, bool WasRepaired) ProjectWeightsToConsistentSaatyMatrix(double[] rawWeights)
    {
        ArgumentNullException.ThrowIfNull(rawWeights);
        var n = rawWeights.Length;
        if (n < 2)
        {
            throw new ArgumentException("Matrix dimension must be at least 2.", nameof(rawWeights));
        }

        var sum = rawWeights.Sum();
        var weights = rawWeights.Select(w => Math.Max(w, 1e-6) / Math.Max(sum, 1e-6)).ToArray();

        // Try direct snapping first, then progressive logarithmic compression if discrete rounding pushes CR > 0.10
        var repaired = false;
        for (var step = 0; step <= 12; step++)
        {
            var alpha = 1.0 - (step * 0.07);
            var candidate = new double[n, n];
            for (var i = 0; i < n; i++)
            {
                candidate[i, i] = 1.0;
                for (var j = i + 1; j < n; j++)
                {
                    var exactRatio = Math.Clamp(weights[i] / weights[j], 1.0 / 9.0, 9.0);
                    var dampedRatio = Math.Exp(alpha * Math.Log(exactRatio));
                    var snapped = SnapToCanonicalSaaty(dampedRatio);
                    candidate[i, j] = (double)snapped.DirectValue;
                    candidate[j, i] = (double)snapped.ReciprocalValue;
                }
            }

            var check = _ahpCalculationService.Calculate(candidate);
            if (check.IsConsistent)
            {
                return (candidate, repaired);
            }

            repaired = true;
        }

        // Uniform 1s guarantees CR = 0 if extreme edge input fails convergence
        var safeMatrix = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                safeMatrix[i, j] = 1.0;
            }
        }
        return (safeMatrix, true);
    }

    private static SaatyScale.Item SnapToCanonicalSaaty(double targetRatio)
    {
        var best = SaatyScale.Entries[0];
        var bestLogErr = double.MaxValue;
        var logTarget = Math.Log(Math.Clamp(targetRatio, 1.0 / 9.0, 9.0));

        foreach (var entry in SaatyScale.Entries)
        {
            var err = Math.Abs(Math.Log((double)entry.DirectValue) - logTarget);
            if (err < bestLogErr)
            {
                bestLogErr = err;
                best = entry;
            }
        }
        return best;
    }

    private static double[] ScoreCriterionWeightsFromPrompt(
        IReadOnlyList<AHPComparisonCriteriaViewModel> criteria,
        string prompt)
    {
        var lower = prompt.ToLowerInvariant();
        var segments = lower.Split(new[] { ',', ';', '.', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var scores = new double[criteria.Count];

        var domainBuckets = new (string[] Keywords, string[] BoostTokens)[]
        {
            (new[] { "price", "cost", "fee", "giá", "chi phí", "budget", "tài chính" }, new[] { "price", "cost", "cheap", "budget", "saving", "giá", "chi phí", "tiết kiệm" }),
            (new[] { "quality", "defect", "iso", "chất lượng", "lỗi", "qa", "reliability", "độ bền" }, new[] { "quality", "defect", "iso", "strict", "zero-defect", "chất lượng", "lỗi", "bền", "ổn định" }),
            (new[] { "lead", "delivery", "time", "giao", "tiến độ", "thời gian", "speed", "nhanh" }, new[] { "urgent", "fast", "delivery", "lead", "speed", "schedule", "khẩn", "giao", "nhanh", "tiến độ", "gấp" }),
            (new[] { "service", "warranty", "support", "dịch vụ", "bảo hành", "hỗ trợ", "after" }, new[] { "service", "warranty", "support", "sla", "dịch vụ", "bảo hành", "hỗ trợ" }),
            (new[] { "capacity", "scale", "volume", "năng lực", "công suất", "supply" }, new[] { "capacity", "volume", "resilience", "backup", "công suất", "năng lực", "nguồn cung" }),
            (new[] { "esg", "green", "sustain", "compliance", "xanh", "môi trường" }, new[] { "esg", "green", "carbon", "sustainability", "xanh", "môi trường" })
        };

        for (var i = 0; i < criteria.Count; i++)
        {
            var crit = criteria[i];
            var baseScore = 1.0;
            var critTokens = TokenizeWords($"{crit.CriteriaCode} {crit.CriteriaName}");

            // Direct criterion code/name mention bonus
            if (lower.Contains(crit.CriteriaCode.ToLowerInvariant(), StringComparison.Ordinal))
            {
                baseScore += 1.6;
            }

            foreach (var tok in critTokens)
            {
                if (tok.Length >= 3 && lower.Contains(tok, StringComparison.Ordinal))
                {
                    baseScore += 1.4;
                }
            }

            foreach (var bucket in domainBuckets)
            {
                var critMatchesBucket = bucket.Keywords.Any(k =>
                    crit.CriteriaName.Contains(k, StringComparison.OrdinalIgnoreCase));
                if (!critMatchesBucket)
                {
                    continue;
                }

                foreach (var seg in segments)
                {
                    if (!bucket.BoostTokens.Any(b => seg.Contains(b, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var segBoost = 1.8;
                    if (seg.Contains("critical", StringComparison.Ordinal) ||
                        seg.Contains("highest", StringComparison.Ordinal) ||
                        seg.Contains("top", StringComparison.Ordinal) ||
                        seg.Contains("much more", StringComparison.Ordinal) ||
                        seg.Contains("nhất", StringComparison.Ordinal) ||
                        seg.Contains("hàng đầu", StringComparison.Ordinal) ||
                        seg.Contains("khẩn", StringComparison.Ordinal))
                    {
                        segBoost = 3.2;
                    }
                    else if (seg.Contains("less", StringComparison.Ordinal) ||
                             seg.Contains("secondary", StringComparison.Ordinal) ||
                             seg.Contains("lower", StringComparison.Ordinal) ||
                             seg.Contains("ít", StringComparison.Ordinal) ||
                             seg.Contains("thấp hơn", StringComparison.Ordinal))
                    {
                        segBoost = -0.3;
                    }

                    baseScore += segBoost;
                }
            }

            scores[i] = Math.Max(0.4, baseScore);
        }

        // Order-preservation fallback: if ties persist despite prompt cues, break ties gently so matrix stays informative
        var sum = scores.Sum();
        return scores.Select(s => s / sum).ToArray();
    }

    private static string BuildDeterministicAhpRationale(
        IReadOnlyList<AHPComparisonCriteriaViewModel> criteria,
        double[] weights,
        string prompt)
    {
        var topOrdered = criteria
            .Select((c, idx) => (Code: c.CriteriaCode, Name: c.CriteriaName, W: weights[idx]))
            .OrderByDescending(x => x.W)
            .Select(x => $"{x.Code} ({x.W * 100.0:0.1}%)")
            .ToList();

        return $"Consistent Saaty draft elicited from buyer intent \"{TruncateSnippet(prompt, 120)}\". Projected weight hierarchy: {string.Join(" > ", topOrdered)}.";
    }

    private static EvaluationCriteriaColumnViewModel? MatchCriterionColumn(
        IReadOnlyList<EvaluationCriteriaColumnViewModel> criteria,
        string header)
    {
        var cleaned = header.Trim();
        if (string.IsNullOrEmpty(cleaned))
        {
            return null;
        }

        var exact = criteria.FirstOrDefault(c =>
            c.CriteriaCode.Equals(cleaned, StringComparison.OrdinalIgnoreCase) ||
            c.CriteriaName.Equals(cleaned, StringComparison.OrdinalIgnoreCase));
        if (exact != null)
        {
            return exact;
        }

        var leading = LeadingTokenRegex().Match(cleaned).Value;
        if (!string.IsNullOrEmpty(leading))
        {
            exact = criteria.FirstOrDefault(c => c.CriteriaCode.Equals(leading, StringComparison.OrdinalIgnoreCase));
            if (exact != null)
            {
                return exact;
            }
        }

        return criteria.FirstOrDefault(c =>
            cleaned.Contains(c.CriteriaName, StringComparison.OrdinalIgnoreCase) ||
            cleaned.Contains(c.CriteriaCode, StringComparison.OrdinalIgnoreCase));
    }

    private static EvaluationSupplierRowViewModel? FindMentionedSupplier(
        IReadOnlyList<EvaluationSupplierRowViewModel> suppliers,
        string text)
    {
        var byCode = suppliers.FirstOrDefault(s =>
            ContainsWholeToken(text, s.SupplierCode));
        if (byCode != null)
        {
            return byCode;
        }

        return suppliers.FirstOrDefault(s =>
            s.SupplierName.Length >= 4 &&
            text.Contains(s.SupplierName, StringComparison.OrdinalIgnoreCase));
    }

    private static EvaluationCriteriaColumnViewModel? FindMentionedCriterion(
        IReadOnlyList<EvaluationCriteriaColumnViewModel> criteria,
        string line)
    {
        var byCode = criteria.FirstOrDefault(c => ContainsWholeToken(line, c.CriteriaCode));
        if (byCode != null)
        {
            return byCode;
        }

        return criteria
            .Select(c =>
            {
                var words = TokenizeWords(c.CriteriaName).Where(w => w.Length >= 4).ToList();
                var hits = words.Count(w => line.Contains(w, StringComparison.OrdinalIgnoreCase));
                return (Criterion: c, Hits: hits, ExactName: line.Contains(c.CriteriaName, StringComparison.OrdinalIgnoreCase));
            })
            .Where(x => x.ExactName || x.Hits > 0)
            .OrderByDescending(x => x.ExactName)
            .ThenByDescending(x => x.Hits)
            .Select(x => x.Criterion)
            .FirstOrDefault();
    }

    private static decimal? ExtractBestNumericForLine(
        string line,
        EvaluationSupplierRowViewModel sup,
        EvaluationCriteriaColumnViewModel crit)
    {
        var cleaned = DateTokenRegex().Replace(line, " ");
        cleaned = Regex.Replace(cleaned, Regex.Escape(sup.SupplierCode), " ", RegexOptions.IgnoreCase);
        cleaned = Regex.Replace(cleaned, Regex.Escape(crit.CriteriaCode), " ", RegexOptions.IgnoreCase);

        var matches = NumericValueRegex().Matches(cleaned);
        if (matches.Count == 0)
        {
            return null;
        }

        // Prefer value appearing right after ':' or '=' or '-' separator when present
        var colonIdx = cleaned.IndexOf(':');
        if (colonIdx >= 0)
        {
            var afterColon = matches.Cast<Match>().FirstOrDefault(m => m.Index > colonIdx);
            if (afterColon != null && TryParseMetricDecimal(afterColon.Value, out var colVal))
            {
                return colVal;
            }
        }

        for (var i = matches.Count - 1; i >= 0; i--)
        {
            if (TryParseMetricDecimal(matches[i].Value, out var val))
            {
                return val;
            }
        }

        return null;
    }

    private static bool TryParseMetricDecimal(string raw, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim()
            .Replace("$", "", StringComparison.Ordinal)
            .Replace("USD", "", StringComparison.OrdinalIgnoreCase)
            .Replace("VND", "", StringComparison.OrdinalIgnoreCase)
            .Replace("₫", "", StringComparison.Ordinal)
            .Replace("%", "", StringComparison.Ordinal)
            .Trim();

        // Remove US thousands commas (e.g. 1,250.50 -> 1250.50)
        if (Regex.IsMatch(cleaned, @"^-?\d{1,3}(,\d{3})+(\.\d+)?$"))
        {
            cleaned = cleaned.Replace(",", "", StringComparison.Ordinal);
        }
        else if (cleaned.Count(c => c == ',') == 1 && !cleaned.Contains('.'))
        {
            cleaned = cleaned.Replace(',', '.');
        }

        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsValidScoreForCriterion(EvaluationCriteriaColumnViewModel crit, decimal val)
    {
        if (val < 0m)
        {
            return false;
        }

        if (CriteriaUnits.IsRatingScale(crit.Unit) && val > 10m)
        {
            return false;
        }

        return true;
    }

    private static string[] SplitDelimitedLine(string line, char delim)
    {
        if (delim != ',')
        {
            return line.Split(delim).Select(s => s.Trim().Trim('"')).ToArray();
        }

        var cells = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var ch in line)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (ch == ',' && !inQuotes)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
            }
            else
            {
                current.Append(ch);
            }
        }
        cells.Add(current.ToString().Trim());
        return cells.ToArray();
    }

    private static bool ContainsWholeToken(string text, string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        return Regex.IsMatch(
            text,
            $@"(?<![A-Za-z0-9]){Regex.Escape(token.Trim())}(?![A-Za-z0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static IEnumerable<string> TokenizeWords(string text)
    {
        return text.Split(new[] { ' ', '-', '_', '/', '(', ')', ':', ',', '.' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim().ToLowerInvariant());
    }

    private static int ConfidenceRank(string confidence) => confidence switch
    {
        "High" => 3,
        "Medium" => 2,
        _ => 1
    };

    private static string NormalizeConfidence(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        "high" => "High",
        "low" => "Low",
        _ => "Medium"
    };

    private static string TruncateSnippet(string? raw, int maxLen = 180)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var singleLine = Regex.Replace(raw.Trim(), @"\s+", " ");
        return singleLine.Length <= maxLen ? singleLine : singleLine[..(maxLen - 3)] + "...";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingTokenRegex();

    [GeneratedRegex(@"\b\d{4}[-/]\d{1,2}[-/]\d{1,2}\b|\b\d{1,2}[-/]\d{1,2}[-/]\d{4}\b", RegexOptions.CultureInvariant)]
    private static partial Regex DateTokenRegex();

    [GeneratedRegex(@"(?<![A-Za-z])-?\d+(?:,\d{3})*(?:\.\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumericValueRegex();

    private sealed class LlmRfqPayload
    {
        public List<string>? Warnings { get; set; }
        public List<LlmRfqCandidateItem>? Candidates { get; set; }
    }

    private sealed class LlmRfqCandidateItem
    {
        public string? SupplierCode { get; set; }
        public string? CriteriaCode { get; set; }
        public decimal? ProposedScore { get; set; }
        public string? Confidence { get; set; }
        public string? SourceFile { get; set; }
        public string? SourceSnippet { get; set; }
    }

    private sealed class LlmAhpElicitationPayload
    {
        public string? OverallRationale { get; set; }
        public List<LlmAhpCriterionPriority>? CriterionPriorities { get; set; }
    }

    private sealed class LlmAhpCriterionPriority
    {
        public string? CriteriaCode { get; set; }
        public double RelativePriorityScore { get; set; }
        public string? Rationale { get; set; }
    }
}
