using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Services;

namespace SupplierSelectionDSS.Controllers.Api;

[ApiController]
[Route("api/v1")]
public class IntegrationApiController : ControllerBase
{
    private readonly ApplicationDbContext _context;
    private readonly DecisionResultService _decisionService;
    private readonly SupplierService _supplierService;
    private readonly IConfiguration _configuration;

    public IntegrationApiController(
        ApplicationDbContext context,
        DecisionResultService decisionService,
        SupplierService supplierService,
        IConfiguration configuration)
    {
        _context = context;
        _decisionService = decisionService;
        _supplierService = supplierService;
        _configuration = configuration;
    }

    [HttpGet("health")]
    [AllowAnonymous]
    public IActionResult Health()
    {
        return Ok(new
        {
            status = "Healthy",
            version = "1.9.0",
            timestampUtc = DateTime.UtcNow
        });
    }

    [HttpGet("batches")]
    [AllowAnonymous]
    public async Task<IActionResult> GetBatches()
    {
        if (!IsAuthorizedRequest())
        {
            return Unauthorized(new { error = "Authentication or valid X-Api-Key header is required." });
        }

        var batches = await _context.EvaluationBatches
            .AsNoTracking()
            .Include(b => b.Group)
            .OrderByDescending(b => b.CreatedAt)
            .Take(50)
            .Select(b => new
            {
                b.BatchId,
                b.BatchCode,
                b.BatchName,
                b.Status,
                GroupCode = b.Group != null ? b.Group.GroupCode : null,
                GroupName = b.Group != null ? b.Group.GroupName : null,
                SupplierCount = b.Suppliers.Count,
                CriteriaCount = b.Criteria.Count,
                b.CreatedAt,
                b.CompletedAt
            })
            .ToListAsync();

        return Ok(batches);
    }

    [HttpGet("batches/{batchId:int}/summary")]
    [AllowAnonymous]
    public async Task<IActionResult> GetBatchSummary(int batchId)
    {
        if (!IsAuthorizedRequest())
        {
            return Unauthorized(new { error = "Authentication or valid X-Api-Key header is required." });
        }

        if (batchId <= 0)
        {
            return BadRequest(new { error = "Invalid batch identifier." });
        }

        var result = await _decisionService.GetResultAsync(batchId);
        if (result == null)
        {
            return NotFound(new { error = $"Batch #{batchId} not found." });
        }

        return Ok(new
        {
            result.BatchId,
            result.BatchCode,
            result.BatchName,
            result.BatchStatus,
            result.CurrentRoundNumber,
            result.IsFrozenFromSnapshot,
            result.SnapshotMethodVersion,
            result.HasApproval,
            result.ApprovalStatus,
            result.SelectedSupplierId,
            result.SelectedSupplierCode,
            result.SelectedSupplierName,
            Ranking = result.Ranking.Select(r => new
            {
                r.RankNo,
                r.SupplierId,
                r.SupplierCode,
                r.SupplierName,
                r.ClosenessCoefficient,
                r.DistanceToPIS,
                r.DistanceToNIS
            }),
            PostContractReviewsCount = result.PostContractReviews.Count
        });
    }

    [HttpGet("suppliers/{supplierId:int}/scorecard")]
    [AllowAnonymous]
    public async Task<IActionResult> GetSupplierScorecard(int supplierId)
    {
        if (!IsAuthorizedRequest())
        {
            return Unauthorized(new { error = "Authentication or valid X-Api-Key header is required." });
        }

        if (supplierId <= 0)
        {
            return BadRequest(new { error = "Invalid supplier identifier." });
        }

        var scorecard = await _supplierService.GetScorecardAsync(supplierId);
        if (scorecard == null)
        {
            return NotFound(new { error = $"Supplier #{supplierId} not found." });
        }

        return Ok(new
        {
            scorecard.SupplierId,
            scorecard.SupplierCode,
            scorecard.SupplierName,
            scorecard.Status,
            scorecard.TotalBatchesParticipated,
            scorecard.RankedBatchCount,
            scorecard.ApprovedWinsCount,
            scorecard.WinRatePercent,
            scorecard.AverageRank,
            scorecard.AverageCloseness,
            scorecard.LatestCloseness,
            scorecard.TrendDirection,
            scorecard.RiskScore,
            scorecard.RiskBand,
            scorecard.OlsTrendSlope,
            scorecard.PredictedNextCloseness,
            scorecard.ClosenessStdDev,
            scorecard.PostContractReviewCount,
            scorecard.AveragePostContractKpi
        });
    }

    private bool IsAuthorizedRequest()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return true;
        }

        var configuredKey = _configuration["IntegrationApi:ApiKey"]?.Trim();
        if (string.IsNullOrEmpty(configuredKey))
        {
            configuredKey = Environment.GetEnvironmentVariable("DSS_INTEGRATION_API_KEY")?.Trim();
        }

        if (string.IsNullOrEmpty(configuredKey) ||
            !Request.Headers.TryGetValue("X-Api-Key", out var providedValues))
        {
            return false;
        }

        var provided = providedValues.FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(provided))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(configuredKey);
        var actualBytes = Encoding.UTF8.GetBytes(provided);
        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
