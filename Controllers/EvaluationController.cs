using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using SupplierSelectionDSS.Web.Extensions;

namespace SupplierSelectionDSS.Controllers;

[Authorize(
    Roles =
        UserRole.Administrator + "," + UserRole.PurchasingStaff + "," + UserRole.Expert + "," + UserRole.Manager)]
public class EvaluationController : Controller
{
    private readonly EvaluationService _evaluationService;
    private readonly AuditLogService _auditLogService;
    private readonly AiCopilotService? _aiCopilotService;
    private readonly RfqDocumentParser _rfqDocumentParser;
    private readonly ILogger<EvaluationController> _logger;

    public EvaluationController(
        EvaluationService evaluationService,
        AuditLogService auditLogService,
        ILogger<EvaluationController>? logger = null,
        AiCopilotService? aiCopilotService = null,
        RfqDocumentParser? rfqDocumentParser = null)
    {
        _evaluationService = evaluationService;
        _auditLogService = auditLogService;
        _logger = logger ?? NullLogger<EvaluationController>.Instance;
        _aiCopilotService = aiCopilotService;
        _rfqDocumentParser = rfqDocumentParser ?? new RfqDocumentParser();
    }


    // =========================================================
    // INDEX
    // =========================================================

    [HttpGet]
    [Route("Evaluation")]
    [Route("Evaluation/Index")]
    public async Task<IActionResult> Index(
        int batchId)
    {
        if (batchId <= 0)
        {
            TempData["WarningMessage"] = "Please select an evaluation batch to enter evaluation scores.";
            return RedirectToAction("Index", "EvaluationBatch");
        }


        var model =
            await _evaluationService
                .GetEvaluationAsync(
                    batchId);


        if (model == null)
        {
            TempData["WarningMessage"] = $"Evaluation batch with ID = {batchId} not found.";
            return RedirectToAction("Index", "EvaluationBatch");
        }


        return View(
            model);
    }


    // =========================================================
    // SAVE
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(
        Roles =
            UserRole.Administrator + "," + UserRole.PurchasingStaff + "," + UserRole.Expert)]
    public async Task<IActionResult> Save(
        EvaluationScoreInputViewModel model)
    {
        var userId = User.GetUserId();
        if (!userId.HasValue)
        {
            return Unauthorized();
        }
        var evaluatedBy = userId.Value;


        if (
            model == null ||
            model.BatchId <= 0)
        {
            return BadRequest();
        }


        // =====================================================
        // CAPTURE OLD EVALUATION
        // =====================================================

        EvaluationViewModel? beforeModel = null;


        try
        {
            beforeModel =
                await _evaluationService
                    .GetEvaluationAsync(
                        model.BatchId);
        }
        catch
        {
            // Không để việc lấy snapshot audit
            // làm hỏng thao tác Save Evaluation.
        }

        if (!ModelState.IsValid)
        {
            return await RenderEvaluationWithValidationErrorsAsync(model, beforeModel);
        }

        if (Request?.HasFormContentType == true)
        {
            var form = Request.Form;
            for (var rowIndex = 0; rowIndex < (model.Rows?.Count ?? 0); rowIndex++)
            {
                var row = model.Rows![rowIndex];
                if (beforeModel != null)
                {
                    foreach (var criterion in beforeModel.Criteria)
                    {
                        var fieldName = $"Rows[{rowIndex}].Scores[{criterion.CriteriaId}]";
                        if (form.TryGetValue(fieldName, out var rawValues))
                        {
                            var rawText = rawValues.ToString().Trim();
                            if (string.IsNullOrEmpty(rawText))
                            {
                                row.ClearedCriteriaIds.Add(criterion.CriteriaId);
                            }
                        }
                        else if (model.ReplaceAllSubmittedCells)
                        {
                            row.ClearedCriteriaIds.Add(criterion.CriteriaId);
                        }
                    }
                }
            }
        }


        try
        {
            // =================================================
            // SAVE
            // =================================================

            await _evaluationService
                .SaveAsync(
                    model,
                    evaluatedBy);


            TempData["SuccessMessage"] =
                "Evaluation data has been saved.";


            // =================================================
            // CAPTURE NEW EVALUATION
            // =================================================

            EvaluationViewModel? afterModel = null;


            try
            {
                afterModel =
                    await _evaluationService
                        .GetEvaluationAsync(
                            model.BatchId);
            }
            catch
            {
                // Audit chỉ là lớp bổ sung.
                // Không làm hỏng workflow chính.
            }


            // =================================================
            // AUDIT LOG
            // =================================================

            try
            {
                var oldValue =
                    CreateEvaluationSnapshot(
                        beforeModel);


                var newValue =
                    CreateEvaluationSnapshot(
                        afterModel);


                var changedCellCount =
                    CountChangedCells(
                        beforeModel,
                        afterModel);


                var scoreCellCount =
                    CountScoreCells(
                        afterModel);


                var description =
                    $"Save evaluation data for Batch #{model.BatchId}. " +
                    $"Total score cells: {scoreCellCount}. " +
                    $"Changed cells: {changedCellCount}.";


                await _auditLogService
                    .LogAsync(
                        evaluatedBy,
                        AuditLogService
                            .Actions
                            .SaveEvaluation,
                        "EvaluationScores",
                        model.BatchId,
                        oldValue,
                        newValue,
                        description);
            }
            catch
            {
                // Audit log không được làm hỏng
                // thao tác Save Evaluation đã thành công.
            }
        }
        catch (
            BusinessRuleException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            ViewData["ErrorMessage"] = ex.Message;
            return await RenderEvaluationWithValidationErrorsAsync(model, beforeModel);
        }
        catch (
            ArgumentException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            ViewData["ErrorMessage"] = ex.Message;
            return await RenderEvaluationWithValidationErrorsAsync(model, beforeModel);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Lỗi khi lưu bảng điểm đánh giá cho đợt {BatchId}.",
                model.BatchId);
            TempData["ErrorMessage"] =
                "An error occurred while saving the evaluation scores. Please try again later.";
        }


        return RedirectToAction(
            nameof(Index),
            new
            {
                batchId =
                    model.BatchId
            });
    }

    private async Task<IActionResult> RenderEvaluationWithValidationErrorsAsync(
        EvaluationScoreInputViewModel submitted,
        EvaluationViewModel? currentViewModel)
    {
        var viewModel = currentViewModel ?? await _evaluationService.GetEvaluationAsync(submitted.BatchId);
        if (viewModel == null)
        {
            return NotFound();
        }

        if (!string.IsNullOrWhiteSpace(submitted.RowVersion))
        {
            viewModel.RowVersion = submitted.RowVersion;
        }

        var rowMap = (submitted.Rows ?? new List<EvaluationScoreInputRowViewModel>())
            .Select((r, idx) => (Row: r, Index: idx))
            .GroupBy(x => x.Row.SupplierId)
            .ToDictionary(g => g.Key, g => g.First());

        var hasFieldError = false;
        foreach (var supplierRow in viewModel.Suppliers)
        {
            if (!rowMap.TryGetValue(supplierRow.SupplierId, out var submittedEntry))
            {
                continue;
            }

            var rIdx = submittedEntry.Index;
            var sRow = submittedEntry.Row;

            foreach (var criterion in viewModel.Criteria)
            {
                var cId = criterion.CriteriaId;
                var fieldKey = $"Rows[{rIdx}].Scores[{cId}]";
                if (!supplierRow.Scores.TryGetValue(cId, out var cell))
                {
                    cell = new EvaluationCellViewModel();
                    supplierRow.Scores[cId] = cell;
                }

                if (Request?.HasFormContentType == true && Request.Form.TryGetValue(fieldKey, out var rawVal))
                {
                    cell.RawInput = rawVal.ToString();
                }
                else if (sRow.Scores != null && sRow.Scores.TryGetValue(cId, out var parsedVal))
                {
                    cell.Score = parsedVal;
                    cell.RawInput = parsedVal?.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                if (ModelState.TryGetValue(fieldKey, out var stateEntry) && stateEntry.Errors.Count > 0)
                {
                    hasFieldError = true;
                    cell.ErrorMessage = $"Invalid numeric value for '{criterion.CriteriaName}'. Please enter a valid number.";
                    if (string.IsNullOrWhiteSpace(cell.RawInput) && !string.IsNullOrWhiteSpace(stateEntry.AttemptedValue))
                    {
                        cell.RawInput = stateEntry.AttemptedValue;
                    }
                }
            }
        }

        if (hasFieldError && ViewData["ErrorMessage"] == null)
        {
            var msg = "One or more score cells contain invalid numeric values. No scores were deleted or modified. Please correct the highlighted cells and try again.";
            ModelState.AddModelError(string.Empty, msg);
            ViewData["ErrorMessage"] = msg;
        }

        return View("Index", viewModel);
    }


    // =========================================================
    // DOWNLOAD EXCEL TEMPLATE
    // =========================================================

    [HttpGet]
    [Authorize(Roles = UserRole.Administrator + "," + UserRole.PurchasingStaff + "," + UserRole.Expert)]
    public async Task<IActionResult> DownloadTemplate(int batchId)
    {
        if (batchId <= 0)
        {
            return NotFound();
        }

        try
        {
            var (content, fileName) = await _evaluationService.BuildExcelTemplateBytesAsync(batchId);
            return File(
                content,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }
        catch (BusinessRuleException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Index), new { batchId });
        }
    }


    // =========================================================
    // PREVIEW EXCEL / CSV IMPORT (AJAX)
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = UserRole.Administrator + "," + UserRole.PurchasingStaff + "," + UserRole.Expert)]
    public async Task<IActionResult> PreviewImport(int batchId, IFormFile? file)
    {
        const long maxFileBytes = 5 * 1024 * 1024;
        if (batchId <= 0 || file == null || file.Length == 0)
        {
            return BadRequest(new { message = "Please select a non-empty .xlsx, .csv, or .tsv file." });
        }

        if (file.Length > maxFileBytes)
        {
            return BadRequest(new { message = "Import file exceeds the 5 MB limit." });
        }

        try
        {
            await using var stream = file.OpenReadStream();
            var preview = await _evaluationService.PreviewImportAsync(batchId, stream, file.FileName);
            return Json(preview);
        }
        catch (BusinessRuleException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error previewing score import for batch {BatchId}.", batchId);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Unable to read the uploaded file." });
        }
    }


    // =========================================================
    // IMPORT EXCEL / CSV AND SAVE
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = UserRole.Administrator + "," + UserRole.PurchasingStaff + "," + UserRole.Expert)]
    public async Task<IActionResult> ImportFile(int batchId, string? rowVersion, IFormFile? file)
    {
        const long maxFileBytes = 5 * 1024 * 1024;
        var userId = User.GetUserId();
        if (!userId.HasValue)
        {
            return Unauthorized();
        }

        if (batchId <= 0 || file == null || file.Length == 0)
        {
            TempData["ErrorMessage"] = "Please select a valid Excel/CSV file to import.";
            return RedirectToAction(nameof(Index), new { batchId });
        }

        if (file.Length > maxFileBytes)
        {
            TempData["ErrorMessage"] = "Import file exceeds the 5 MB limit.";
            return RedirectToAction(nameof(Index), new { batchId });
        }

        try
        {
            await using var stream = file.OpenReadStream();
            var preview = await _evaluationService.ImportAndSaveAsync(
                batchId,
                stream,
                file.FileName,
                rowVersion,
                userId.Value);

            var warningNote = preview.WarningCount > 0
                ? $" ({preview.WarningCount} statistical outlier warning(s) flagged — please review highlighted cells)."
                : "";

            TempData["SuccessMessage"] =
                $"Imported {preview.ValidCellCount} scores ({preview.ChangedCellCount} updated) from '{preview.FileName}'.{warningNote}";

            try
            {
                await _auditLogService.LogAsync(
                    userId.Value,
                    AuditLogService.Actions.ImportEvaluation,
                    "EvaluationScores",
                    batchId,
                    null,
                    JsonSerializer.Serialize(new
                    {
                        BatchId = batchId,
                        preview.FileName,
                        preview.ValidCellCount,
                        preview.ChangedCellCount,
                        preview.WarningCount
                    }),
                    $"Imported {preview.ValidCellCount} evaluation scores ({preview.ChangedCellCount} changed) from '{preview.FileName}' for Batch #{batchId}.");
            }
            catch
            {
                // Audit log must not fail completed import
            }
        }
        catch (BusinessRuleException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing evaluation file for batch {BatchId}.", batchId);
            TempData["ErrorMessage"] = "Unable to import evaluation file. Verify file format and try again.";
        }

        return RedirectToAction(nameof(Index), new { batchId });
    }


    // =========================================================
    // CREATE EVALUATION SNAPSHOT
    // =========================================================

    private static string?
        CreateEvaluationSnapshot(
            EvaluationViewModel? model)
    {
        if (model == null)
        {
            return null;
        }


        var suppliers =
            model.Suppliers
                .OrderBy(
                    x =>
                        x.SupplierCode)
                .Select(
                    supplier =>
                        new
                        {
                            supplier.SupplierId,
                            supplier.SupplierCode,
                            Scores =
                                model.Criteria
                                    .OrderBy(
                                        x =>
                                            x.CriteriaCode)
                                    .Select(
                                        criterion =>
                                            new
                                            {
                                                criterion.CriteriaId,
                                                criterion.CriteriaCode,
                                                Score =
                                                    supplier.Scores
                                                        .TryGetValue(
                                                            criterion.CriteriaId,
                                                            out var cell)
                                                            ? cell.Score
                                                            : null
                                            })
                                    .ToList()
                        })
                .ToList();


        return JsonSerializer.Serialize(
            new
            {
                model.BatchId,
                Suppliers =
                    suppliers
            });
    }


    // =========================================================
    // COUNT SCORE CELLS
    // =========================================================

    private static int
        CountScoreCells(
            EvaluationViewModel? model)
    {
        if (model == null)
        {
            return 0;
        }


        var count = 0;


        foreach (
            var supplier
            in model.Suppliers)
        {
            foreach (
                var criterion
                in model.Criteria)
            {
                if (
                    supplier.Scores.TryGetValue(
                        criterion.CriteriaId,
                        out var cell)
                    &&
                    cell.Score.HasValue)
                {
                    count++;
                }
            }
        }


        return count;
    }


    // =========================================================
    // COUNT CHANGED CELLS
    // =========================================================

    private static int
        CountChangedCells(
            EvaluationViewModel? beforeModel,
            EvaluationViewModel? afterModel)
    {
        if (
            beforeModel == null &&
            afterModel == null)
        {
            return 0;
        }


        if (beforeModel == null)
        {
            return CountScoreCells(
                afterModel);
        }


        if (afterModel == null)
        {
            return CountScoreCells(
                beforeModel);
        }


        var beforeLookup =
            BuildScoreLookup(
                beforeModel);


        var afterLookup =
            BuildScoreLookup(
                afterModel);


        var allKeys =
            beforeLookup.Keys
                .Union(
                    afterLookup.Keys)
                .ToHashSet();


        var changed = 0;


        foreach (
            var key
            in allKeys)
        {
            beforeLookup.TryGetValue(
                key,
                out var beforeValue);


            afterLookup.TryGetValue(
                key,
                out var afterValue);


            if (beforeValue != afterValue)
            {
                changed++;
            }
        }


        return changed;
    }


    // =========================================================
    // BUILD SCORE LOOKUP
    // =========================================================

    private static Dictionary<
        (int SupplierId, int CriteriaId),
        decimal?>
        BuildScoreLookup(
            EvaluationViewModel model)
    {
        var lookup =
            new Dictionary<
                (int SupplierId, int CriteriaId),
                decimal?>();


        foreach (
            var supplier
            in model.Suppliers)
        {
            foreach (
                var criterion
                in model.Criteria)
            {
                var score =
                    supplier.Scores.TryGetValue(
                        criterion.CriteriaId,
                        out var cell)
                            ? cell.Score
                            : null;


                lookup[
                    (
                        supplier.SupplierId,
                        criterion.CriteriaId
                    )] =
                    score;
            }
        }


        return lookup;
    }


    // =========================================================
    // AI RFQ DOCUMENT-TO-SCORE EXTRACTION (HUMAN-IN-THE-LOOP)
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = UserRole.Administrator + "," + UserRole.PurchasingStaff + "," + UserRole.Expert)]
    [Route("EvaluationBatch/{batchId:int}/Evaluation/AiExtractRfq")]
    public async Task<IActionResult> AiExtractRfq(
        int batchId,
        List<IFormFile>? files,
        string? rawQuoteText,
        CancellationToken cancellationToken = default)
    {
        if (batchId <= 0)
        {
            return BadRequest(new { message = "Invalid batch identifier." });
        }

        var evalModel = await _evaluationService.GetEvaluationAsync(batchId);
        if (evalModel == null)
        {
            return NotFound(new { message = "Evaluation batch not found." });
        }

        if (!string.Equals(evalModel.Status, BatchStatus.Evaluating, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "AI RFQ extraction is only available while the batch is in Evaluating status." });
        }

        var safeFiles = files ?? new List<IFormFile>();
        if (safeFiles.Count > RfqDocumentParser.MaxFilesPerRequest)
        {
            return BadRequest(new { message = $"You can analyze up to {RfqDocumentParser.MaxFilesPerRequest} RFQ files at a time." });
        }

        var attachments = new List<AiDocumentAttachment>();
        try
        {
            foreach (var file in safeFiles)
            {
                if (file != null && file.Length > 0)
                {
                    attachments.Add(await _rfqDocumentParser.ParseFormFileAsync(file, cancellationToken));
                }
            }
        }
        catch (BusinessRuleException ex)
        {
            return BadRequest(new { message = ex.Message });
        }

        if (attachments.Count == 0 && string.IsNullOrWhiteSpace(rawQuoteText))
        {
            return BadRequest(new { message = "Upload at least one RFQ file (.pdf, .xlsx, .docx, .csv, .txt) or paste vendor quote text." });
        }

        AiRfqExtractionResultViewModel extraction;
        if (_aiCopilotService != null)
        {
            extraction = await _aiCopilotService.ExtractRfqScoresAsync(evalModel, attachments, rawQuoteText, cancellationToken);
        }
        else
        {
            var docs = new List<AiDocumentAttachment>(attachments);
            if (!string.IsNullOrWhiteSpace(rawQuoteText))
            {
                docs.Add(new AiDocumentAttachment
                {
                    FileName = "Pasted RFQ Notes",
                    MimeType = "text/plain",
                    ExtractedText = rawQuoteText.Trim()
                });
            }
            extraction = AiCopilotService.ExtractDeterministicRfqCandidates(evalModel, docs);
        }

        var userId = User.GetUserId();
        if (userId.HasValue)
        {
            try
            {
                await _auditLogService.LogAsync(
                    userId.Value,
                    AuditLogService.Actions.ExtractAiRfqScores,
                    "EvaluationBatches",
                    batchId,
                    null,
                    JsonSerializer.Serialize(new
                    {
                        extraction.ProviderLabel,
                        extraction.UsedFallback,
                        extraction.ProcessedDocumentCount,
                        CandidateCount = extraction.Candidates.Count
                    }),
                    $"Extracted {extraction.Candidates.Count} AI RFQ score candidate(s) from {extraction.ProcessedDocumentCount} source(s) for Batch #{batchId}.");
            }
            catch
            {
                // Audit log failure must not fail advisory extraction
            }
        }

        return Ok(extraction);
    }
}
