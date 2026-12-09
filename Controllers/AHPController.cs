using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using SupplierSelectionDSS.Web.Extensions;
using System.Text.Json;

namespace SupplierSelectionDSS.Controllers;

[Authorize(
    Roles =
        UserRole.Administrator + "," + UserRole.Expert)]
public class AHPController : Controller
{
    private readonly AHPService _ahpService;
    private readonly GroupAHPService _groupAhpService;
    private readonly AuditLogService _auditLogService;
    private readonly AiCopilotService? _aiCopilotService;
    private readonly ILogger<AHPController> _logger;

    public AHPController(
        AHPService ahpService,
        AuditLogService auditLogService,
        ILogger<AHPController>? logger = null,
        GroupAHPService? groupAhpService = null,
        AiCopilotService? aiCopilotService = null)
    {
        _ahpService = ahpService;
        _auditLogService = auditLogService;
        _logger = logger ?? NullLogger<AHPController>.Instance;
        _groupAhpService = groupAhpService ?? new GroupAHPService(null!, new AHPCalculationService());
        _aiCopilotService = aiCopilotService;
    }


    // =========================================================
    // GET
    // /EvaluationBatch/{batchId}/AHP
    // =========================================================

    [HttpGet]
    [Route("EvaluationBatch/{batchId:int}/AHP")]
    [Route("AHP")]
    [Route("AHP/Index")]
    public async Task<IActionResult> Index(
        int batchId)
    {
        if (batchId <= 0)
        {
            TempData["WarningMessage"] = "Please select an evaluation batch to perform AHP matrix analysis.";
            return RedirectToAction("Index", "EvaluationBatch");
        }


        var model =
            await _ahpService
                .GetComparisonMatrixAsync(
                    batchId,
                    User.GetUserId());


        if (model == null)
        {
            TempData["WarningMessage"] = $"Evaluation batch with ID = {batchId} not found.";
            return RedirectToAction("Index", "EvaluationBatch");
        }


        return View(model);
    }


    // =========================================================
    // GET TEMPLATE COMPARISONS (JSON)
    // /EvaluationBatch/{batchId}/AHP/Template/{sourceBatchId}
    // =========================================================

    [HttpGet]
    [Route("EvaluationBatch/{batchId:int}/AHP/Template/{sourceBatchId:int}")]
    public async Task<IActionResult> Template(
        int batchId,
        int sourceBatchId)
    {
        if (batchId <= 0 || sourceBatchId <= 0)
        {
            return BadRequest(new { message = "Invalid batch identifier." });
        }

        try
        {
            var result = await _ahpService.GetTemplateComparisonsAsync(batchId, sourceBatchId);
            return Json(new
            {
                sourceBatchCode = result.SourceBatchCode,
                appliedCount = result.AppliedCount,
                totalPairCount = result.TotalPairCount,
                pairs = result.Pairs
            });
        }
        catch (BusinessRuleException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error loading AHP template {SourceBatchId} for batch {BatchId}.", sourceBatchId, batchId);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Unable to load AHP template." });
        }
    }


    // =========================================================
    // SAVE PAIRWISE COMPARISON
    // /EvaluationBatch/{batchId}/AHP/Save
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route(
        "EvaluationBatch/{batchId:int}/AHP/Save")]
    public async Task<IActionResult> Save(
        int batchId,
        AHPComparisonInputViewModel model)
    {
        if (batchId <= 0)
        {
            return NotFound();
        }


        if (model == null)
        {
            TempData["ErrorMessage"] =
                "Invalid AHP matrix data.";


            return RedirectToAction(
                nameof(Index),
                new
                {
                    batchId
                });
        }


        // =====================================================
        // BATCH ID FROM ROUTE
        // =====================================================

        model.BatchId =
            batchId;


        // =====================================================
        // CURRENT USER
        // =====================================================

        var userId = User.GetUserId();
        if (!userId.HasValue)
        {
            return Unauthorized();
        }
        var evaluatedBy = userId.Value;


        // =====================================================
        // CAPTURE OLD AHP STATE
        // =====================================================

        AHPComparisonViewModel? beforeModel =
            null;


        try
        {
            beforeModel =
                await _ahpService
                    .GetComparisonMatrixAsync(
                        batchId);
        }
        catch
        {
            // Không để snapshot audit
            // ảnh hưởng workflow AHP.
        }


        try
        {
            // =================================================
            // SAVE
            // =================================================

            await _ahpService
                .SaveComparisonsAsync(
                    model,
                    evaluatedBy);


            TempData["SuccessMessage"] =
                "AHP comparison matrix has been saved.";


            // =================================================
            // CAPTURE NEW AHP STATE
            // =================================================

            AHPComparisonViewModel? afterModel =
                null;


            try
            {
                afterModel =
                    await _ahpService
                        .GetComparisonMatrixAsync(
                            batchId);
            }
            catch
            {
                // Audit không được làm hỏng
                // thao tác Save đã thành công.
            }


            // =================================================
            // AUDIT LOG
            // =================================================

            try
            {
                var oldValue =
                    CreateComparisonSnapshot(
                        beforeModel);


                var newValue =
                    CreateComparisonSnapshot(
                        afterModel);


                var comparisonCount =
                    afterModel?.Values
                        .Count(
                            x =>
                                IsNonDiagonalComparison(
                                    x.Key,
                                    afterModel.Criteria))
                    ?? 0;


                var description =
                    $"Save AHP comparison matrix for Batch #{batchId}. " +
                    $"Direct pairwise comparisons: {comparisonCount / 2}.";


                await _auditLogService
                    .LogAsync(
                        evaluatedBy,
                        AuditLogService
                            .Actions
                            .SaveAHP,
                        "AHPPairwiseComparisons",
                        batchId,
                        oldValue,
                        newValue,
                        description);
            }
            catch
            {
                // Audit log không được làm hỏng
                // thao tác AHP đã thành công.
            }
        }
        catch (
            BusinessRuleException ex)
        {
            TempData["ErrorMessage"] =
                ex.Message;
        }
        catch (
            ArgumentException ex)
        {
            TempData["ErrorMessage"] =
                ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Lỗi khi lưu ma trận AHP cho đợt {BatchId}.",
                batchId);
            TempData["ErrorMessage"] =
                "An error occurred while saving the AHP matrix. Please try again later.";
        }


        return RedirectToAction(
            nameof(Index),
            new
            {
                batchId
            });
    }


    // =========================================================
    // GROUP AHP: CONFIGURE COMMITTEE
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = UserRole.Administrator)]
    [Route("EvaluationBatch/{batchId:int}/AHP/Committee/Save")]
    public async Task<IActionResult> SaveCommittee(
        int batchId,
        GroupAHPCommitteeSaveInputModel model)
    {
        if (batchId <= 0)
        {
            return NotFound();
        }

        var userId = User.GetUserId();
        if (!userId.HasValue)
        {
            return Unauthorized();
        }

        try
        {
            var members = model?.Members ?? new List<GroupAHPCommitteeMemberInput>();
            await _groupAhpService.SaveCommitteeAsync(batchId, members, model?.RowVersion);

            var selectedMembers = members.Where(m => m.Selected).ToList();
            TempData["SuccessMessage"] = selectedMembers.Count == 0
                ? "Group AHP committee cleared. Batch is now in Single AHP mode."
                : $"Group AHP committee saved ({selectedMembers.Count} evaluators assigned).";

            try
            {
                await _auditLogService.LogAsync(
                    userId.Value,
                    AuditLogService.Actions.ManageAHPCommittee,
                    "AHPEvaluatorAssignments",
                    batchId,
                    null,
                    JsonSerializer.Serialize(new { BatchId = batchId, Members = selectedMembers.Select(m => new { m.UserId, m.ExpertWeight }) }),
                    $"Configured Group AHP committee for Batch #{batchId} with {selectedMembers.Count} evaluator(s).");
            }
            catch
            {
                // Audit log failure must not fail saved committee state
            }
        }
        catch (BusinessRuleException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving Group AHP committee for batch {BatchId}.", batchId);
            TempData["ErrorMessage"] = "An error occurred while saving the Group AHP committee.";
        }

        return RedirectToAction(nameof(Index), new { batchId });
    }


    // =========================================================
    // GROUP AHP: SAVE OR SUBMIT EXPERT MATRIX
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("EvaluationBatch/{batchId:int}/AHP/Expert/Save")]
    public async Task<IActionResult> SaveExpert(
        int batchId,
        AHPComparisonInputViewModel model,
        string? submitAction = "draft")
    {
        if (batchId <= 0)
        {
            return NotFound();
        }

        var userId = User.GetUserId();
        if (!userId.HasValue)
        {
            return Unauthorized();
        }

        if (model == null)
        {
            TempData["ErrorMessage"] = "Invalid AHP matrix data.";
            return RedirectToAction(nameof(Index), new { batchId });
        }

        model.BatchId = batchId;
        var submitFinal = string.Equals(submitAction, "submit", StringComparison.OrdinalIgnoreCase);

        try
        {
            var result = await _groupAhpService.SaveExpertComparisonsAsync(model, userId.Value, submitFinal);

            TempData["SuccessMessage"] = submitFinal
                ? $"Your expert AHP matrix has been submitted (CR = {result.Calculation.CRValue:0.0000})."
                : $"Your expert AHP matrix draft has been saved (CR = {result.Calculation.CRValue:0.0000}).";

            try
            {
                await _auditLogService.LogAsync(
                    userId.Value,
                    submitFinal ? AuditLogService.Actions.SubmitExpertAHP : AuditLogService.Actions.SaveExpertAHP,
                    "AHPEvaluatorComparisons",
                    batchId,
                    null,
                    JsonSerializer.Serialize(new
                    {
                        BatchId = batchId,
                        ExpertUserId = userId.Value,
                        Status = result.Status,
                        CR = result.Calculation.CRValue,
                        result.Calculation.IsConsistent
                    }),
                    $"{(submitFinal ? "Submitted" : "Saved draft")} individual AHP matrix for Batch #{batchId} (CR = {result.Calculation.CRValue:0.0000}).");
            }
            catch
            {
                // Audit log failure must not fail saved expert matrix
            }
        }
        catch (BusinessRuleException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        catch (ArgumentException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error saving expert AHP matrix for batch {BatchId}, user {UserId}.", batchId, userId.Value);
            TempData["ErrorMessage"] = "An error occurred while saving your AHP matrix.";
        }

        return RedirectToAction(nameof(Index), new { batchId });
    }


    // =========================================================
    // GROUP AHP: AGGREGATE CONSENSUS (AIJ)
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Authorize(Roles = UserRole.Administrator)]
    [Route("EvaluationBatch/{batchId:int}/AHP/Committee/Aggregate")]
    public async Task<IActionResult> AggregateCommittee(
        int batchId,
        string? rowVersion = null)
    {
        if (batchId <= 0)
        {
            return NotFound();
        }

        var userId = User.GetUserId();
        if (!userId.HasValue)
        {
            return Unauthorized();
        }

        try
        {
            var aggregated = await _groupAhpService.AggregateConsensusAsync(batchId, userId.Value, rowVersion);
            var ahp = aggregated.AhpResult;

            TempData[ahp.IsConsistent ? "SuccessMessage" : "WarningMessage"] = ahp.IsConsistent
                ? $"Group AIJ consensus aggregated from {aggregated.SubmittedEvaluatorCount} evaluators (Group CR = {ahp.CRValue:0.0000} ≤ 0.10, Consensus = {aggregated.GroupCalculation.ConsensusScorePercent:0.0}%)."
                : $"Group AIJ consensus aggregated (Group CR = {ahp.CRValue:0.0000} > 0.10). Review high-disagreement pairs (σ > 1.5) with the committee.";

            try
            {
                await _auditLogService.LogAsync(
                    userId.Value,
                    AuditLogService.Actions.AggregateGroupAHP,
                    "AHPPairwiseComparisons",
                    batchId,
                    null,
                    JsonSerializer.Serialize(new
                    {
                        BatchId = batchId,
                        SubmittedEvaluators = aggregated.SubmittedEvaluatorCount,
                        GroupCR = ahp.CRValue,
                        ahp.IsConsistent,
                        MeanSigma = aggregated.GroupCalculation.MeanGeometricStdDev,
                        ConsensusPercent = aggregated.GroupCalculation.ConsensusScorePercent
                    }),
                    $"Aggregated AIJ Group AHP consensus from {aggregated.SubmittedEvaluatorCount} evaluators for Batch #{batchId}. Group CR = {ahp.CRValue:0.0000}.");
            }
            catch
            {
                // Audit log failure must not fail consensus aggregation
            }
        }
        catch (BusinessRuleException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error aggregating Group AHP consensus for batch {BatchId}.", batchId);
            TempData["ErrorMessage"] = "An error occurred while aggregating the committee AHP consensus.";
        }

        return RedirectToAction(nameof(Index), new { batchId });
    }


    // =========================================================
    // CALCULATE AHP
    // /EvaluationBatch/{batchId}/AHP/Calculate
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route(
        "EvaluationBatch/{batchId:int}/AHP/Calculate")]
    public async Task<IActionResult> Calculate(
        int batchId,
        string? rowVersion = null)
    {
        if (batchId <= 0)
        {
            return NotFound();
        }


        // =====================================================
        // CURRENT USER
        // =====================================================

        var userId = User.GetUserId();
        if (!userId.HasValue)
        {
            return Unauthorized();
        }
        var calculatedBy = userId.Value;


        try
        {
            // =================================================
            // CALCULATE
            // =================================================

            var result =
                await _ahpService
                    .CalculateAsync(
                        batchId,
                        rowVersion);


            // =================================================
            // AUDIT LOG
            // =================================================

            try
            {
                var newValue =
                    JsonSerializer.Serialize(
                        new
                        {
                            result.BatchId,
                            result.CriteriaCount,
                            result.LambdaMax,
                            result.CIValue,
                            result.RIValue,
                            result.CRValue,
                            result.IsConsistent,
                            result.CalculatedAt
                        });


                var description =
                    result.IsConsistent
                        ? $"AHP calculation for Batch #{batchId} completed successfully. " +
                          $"CR = {result.CRValue:0.0000}. " +
                          "Matrix is consistent."
                        : $"AHP calculation for Batch #{batchId} completed, but " +
                          $"matrix is inconsistent. " +
                          $"CR = {result.CRValue:0.0000}.";


                await _auditLogService
                    .LogAsync(
                        calculatedBy,
                        AuditLogService
                            .Actions
                            .CalculateAHP,
                        "AHPResults",
                        batchId,
                        null,
                        newValue,
                        description);
            }
            catch
            {
                // Audit không được làm hỏng
                // thao tác Calculate AHP đã thành công.
            }


            if (result.IsConsistent)
            {
                TempData["SuccessMessage"] =
                    $"AHP calculated successfully. " +
                    $"CR = {result.CRValue:0.0000}. " +
                    "The matrix is consistent.";
            }
            else
            {
                TempData["ErrorMessage"] =
                    $"AHP calculated, but the matrix " +
                    $"is inconsistent. " +
                    $"CR = {result.CRValue:0.0000}. " +
                    "Please review the pairwise comparisons.";
            }
        }
        catch (
            BusinessRuleException ex)
        {
            TempData["ErrorMessage"] =
                ex.Message;
        }
        catch (
            ArgumentException ex)
        {
            TempData["ErrorMessage"] =
                ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Lỗi khi tính toán AHP cho đợt {BatchId}.",
                batchId);
            TempData["ErrorMessage"] =
                "An error occurred during AHP calculation. Please try again later.";
        }


        return RedirectToAction(
            nameof(Index),
            new
            {
                batchId
            });
    }


    // =========================================================
    // SNAPSHOT COMPARISON MATRIX
    // =========================================================

    private static string?
        CreateComparisonSnapshot(
            AHPComparisonViewModel? model)
    {
        if (model == null)
        {
            return null;
        }


        var values =
            model.Values
                .OrderBy(
                    x =>
                        x.Key)
                .ToDictionary(
                    x =>
                        x.Key,
                    x =>
                        x.Value);


        return JsonSerializer.Serialize(
            new
            {
                model.BatchId,
                model.BatchCode,
                model.BatchName,
                Criteria =
                    model.Criteria
                        .OrderBy(
                            x =>
                                x.CriteriaCode)
                        .Select(
                            x =>
                                new
                                {
                                    x.CriteriaId,
                                    x.CriteriaCode,
                                    x.CriteriaName
                                })
                        .ToList(),
                Values =
                    values
            });
    }


    // =========================================================
    // NON-DIAGONAL COMPARISON
    // =========================================================

    private static bool
        IsNonDiagonalComparison(
            string key,
            IReadOnlyCollection<
                AHPComparisonCriteriaViewModel>
                criteria)
    {
        var parts =
            key.Split(
                '_',
                StringSplitOptions.RemoveEmptyEntries);


        if (
            parts.Length != 2 ||
            !int.TryParse(
                parts[0],
                out var rowId) ||
            !int.TryParse(
                parts[1],
                out var colId))
        {
            return false;
        }


        return rowId != colId &&
               criteria.Any(
                   x =>
                       x.CriteriaId ==
                       rowId) &&
               criteria.Any(
                   x =>
                       x.CriteriaId ==
                       colId);
    }

    // =========================================================
    // AI AHP PRIORITY ELICITATION COPILOT (JSON)
    // /EvaluationBatch/{batchId}/AHP/AiSuggest
    // =========================================================

    [HttpPost]
    [ValidateAntiForgeryToken]
    [Route("EvaluationBatch/{batchId:int}/AHP/AiSuggest")]
    public async Task<IActionResult> AiSuggest(
        int batchId,
        string? objectivePrompt,
        CancellationToken cancellationToken = default)
    {
        if (batchId <= 0)
        {
            return BadRequest(new { message = "Invalid evaluation batch identifier." });
        }

        var model = await _ahpService.GetComparisonMatrixAsync(batchId, User.GetUserId());
        if (model == null)
        {
            return NotFound(new { message = "Evaluation batch not found." });
        }

        if (string.Equals(model.Status, BatchStatus.Completed, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(model.Status, BatchStatus.Cancelled, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "AHP matrix is locked for completed or cancelled batches." });
        }

        if (model.Criteria.Count < 2)
        {
            return BadRequest(new { message = "At least 2 criteria are required to suggest an AHP matrix." });
        }

        try
        {
            var copilot = _aiCopilotService ?? AiCopilotService.CreateOfflineDefault();
            var suggestion = await copilot.SuggestAhpMatrixAsync(model, objectivePrompt, cancellationToken);

            var userId = User.GetUserId();
            if (userId.HasValue)
            {
                try
                {
                    await _auditLogService.LogAsync(
                        userId.Value,
                        AuditLogService.Actions.SuggestAiAhpMatrix,
                        "EvaluationBatches",
                        batchId,
                        null,
                        JsonSerializer.Serialize(new
                        {
                            suggestion.ProviderLabel,
                            suggestion.UsedFallback,
                            suggestion.WasRepairedForConsistency,
                            suggestion.ProjectedCR,
                            PairCount = suggestion.Pairs.Count
                        }),
                        $"Generated AI AHP priority elicitation draft (CR = {suggestion.ProjectedCR:0.0000}) for Batch #{batchId}.");
                }
                catch
                {
                    // Audit failures must not block advisory elicitation drafts.
                }
            }

            return Ok(suggestion);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error generating AI AHP suggestion for batch {BatchId}.", batchId);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Unable to generate AI AHP draft." });
        }
    }
}
