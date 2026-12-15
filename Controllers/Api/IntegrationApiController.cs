using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SupplierSelectionDSS.Constants;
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
    private readonly SupplierSelectionDSS.Infrastructure.Health.DatabaseReadinessProbe? _readinessProbe;

    public IntegrationApiController(
        ApplicationDbContext context,
        DecisionResultService decisionService,
        SupplierService supplierService,
        IConfiguration configuration,
        SupplierSelectionDSS.Infrastructure.Health.DatabaseReadinessProbe? readinessProbe = null)
    {
        _context = context;
        _decisionService = decisionService;
        _supplierService = supplierService;
        _configuration = configuration;
        _readinessProbe = readinessProbe;
    }

    [HttpGet("health")]
    [AllowAnonymous]
    public async Task<IActionResult> Health(CancellationToken cancellationToken)
    {
        if (_readinessProbe == null)
        {
            return Ok(new
            {
                status = "Healthy",
                version = "1.9.1",
                timestampUtc = DateTime.UtcNow
            });
        }

        var readiness = await _readinessProbe.CheckReadinessAsync(cancellationToken);
        var payload = new
        {
            status = readiness.Status,
            version = "1.9.1",
            database = readiness.IsReady ? "Ready" : "Unavailable",
            reason = readiness.Reason,
            subsystems = readiness.Subsystems,
            timestampUtc = DateTime.UtcNow
        };

        return readiness.IsReady
            ? Ok(payload)
            : StatusCode(StatusCodes.Status503ServiceUnavailable, payload);
    }

    [HttpGet("batches")]
    [AllowAnonymous]
    public async Task<IActionResult> GetBatches(CancellationToken cancellationToken)
    {
        var auth = await AuthorizeRequestAsync(IntegrationApiScopes.BatchesRead, cancellationToken);
        if (!auth.IsAuthorized)
        {
            return StatusCode(auth.FailureStatusCode, new { error = auth.ErrorMessage });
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
            .ToListAsync(cancellationToken);

        return Ok(batches);
    }

    [HttpGet("batches/{batchId:int}/summary")]
    [AllowAnonymous]
    public async Task<IActionResult> GetBatchSummary(int batchId, CancellationToken cancellationToken)
    {
        var auth = await AuthorizeRequestAsync(IntegrationApiScopes.DecisionsRead, cancellationToken);
        if (!auth.IsAuthorized)
        {
            return StatusCode(auth.FailureStatusCode, new { error = auth.ErrorMessage });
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
            result.IsStaleOrIncomplete,
            result.StaleReason,
            result.NeedsReconciliation,
            result.ReconciliationNotice,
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
    public async Task<IActionResult> GetSupplierScorecard(int supplierId, CancellationToken cancellationToken)
    {
        var auth = await AuthorizeRequestAsync(IntegrationApiScopes.SuppliersScorecard, cancellationToken);
        if (!auth.IsAuthorized)
        {
            return StatusCode(auth.FailureStatusCode, new { error = auth.ErrorMessage });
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
            scorecard.IsReferenceIndicatorOnly,
            scorecard.MethodologyDisclaimer,
            scorecard.OlsTrendSlope,
            scorecard.PredictedNextCloseness,
            scorecard.ClosenessStdDev,
            scorecard.PostContractReviewCount,
            scorecard.AveragePostContractKpi
        });
    }

    private sealed record ApiAuthorizationResult(bool IsAuthorized, int FailureStatusCode, string? ErrorMessage)
    {
        public static ApiAuthorizationResult Allow() => new(true, StatusCodes.Status200OK, null);
        public static ApiAuthorizationResult Unauthorized(string message) => new(false, StatusCodes.Status401Unauthorized, message);
        public static ApiAuthorizationResult Forbidden(string message) => new(false, StatusCodes.Status403Forbidden, message);
    }

    private async Task<ApiAuthorizationResult> AuthorizeRequestAsync(string requiredScope, CancellationToken cancellationToken)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return ApiAuthorizationResult.Allow();
        }

        if (!Request.Headers.TryGetValue("X-Api-Key", out var providedValues))
        {
            return ApiAuthorizationResult.Unauthorized("Authentication or valid X-Api-Key header is required.");
        }

        var provided = providedValues.FirstOrDefault()?.Trim();
        if (string.IsNullOrEmpty(provided))
        {
            return ApiAuthorizationResult.Unauthorized("Authentication or valid X-Api-Key header is required.");
        }

        var providedHash = IntegrationApiScopes.ComputeApiKeyHashHex(provided);
        var providedHashBytes = Encoding.UTF8.GetBytes(providedHash);

        var clients = await _context.IntegrationApiClients.ToListAsync(cancellationToken);
        foreach (var client in clients)
        {
            if (string.IsNullOrWhiteSpace(client.ApiKeyHash))
            {
                continue;
            }

            var storedHashBytes = Encoding.UTF8.GetBytes(client.ApiKeyHash.Trim().ToLowerInvariant());
            if (storedHashBytes.Length != providedHashBytes.Length ||
                !CryptographicOperations.FixedTimeEquals(storedHashBytes, providedHashBytes))
            {
                continue;
            }

            if (!string.Equals(client.Status, EntityStatus.Active, StringComparison.OrdinalIgnoreCase) ||
                client.RevokedAtUtc.HasValue)
            {
                return ApiAuthorizationResult.Unauthorized("API client key has been revoked or deactivated.");
            }

            if (!IntegrationApiScopes.HasRequiredScope(client.AllowedScopes, requiredScope))
            {
                return ApiAuthorizationResult.Forbidden($"API client lacks required scope '{requiredScope}'.");
            }

            client.LastUsedAtUtc = DateTime.UtcNow;
            await _context.SaveChangesAsync(cancellationToken);
            return ApiAuthorizationResult.Allow();
        }

        // Legacy fallback when explicitly configured in environment/configuration
        var configuredKey = _configuration["IntegrationApi:ApiKey"]?.Trim();
        if (string.IsNullOrEmpty(configuredKey))
        {
            configuredKey = Environment.GetEnvironmentVariable("DSS_INTEGRATION_API_KEY")?.Trim();
        }

        if (!string.IsNullOrEmpty(configuredKey))
        {
            var expectedBytes = Encoding.UTF8.GetBytes(configuredKey);
            var actualBytes = Encoding.UTF8.GetBytes(provided);
            if (expectedBytes.Length == actualBytes.Length &&
                CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
            {
                return ApiAuthorizationResult.Allow();
            }
        }

        return ApiAuthorizationResult.Unauthorized("Authentication or valid X-Api-Key header is required.");
    }
}
