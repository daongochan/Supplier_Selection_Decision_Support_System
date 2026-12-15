using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Infrastructure.Health;

public sealed record DatabaseReadinessSubsystems(
    string Database,
    string AiCopilot,
    string Webhooks,
    string MultiInstance);

public sealed record DatabaseReadinessResult(
    bool IsReady,
    string Status,
    string Reason,
    int MissingTablesCount,
    DatabaseReadinessSubsystems Subsystems);

public class DatabaseReadinessProbe : IHealthCheck
{
    public static readonly string[] RequiredTables =
    {
        "Users",
        "ProductGroups",
        "Suppliers",
        "SupplierGroups",
        "Criteria",
        "EvaluationBatches",
        "BatchSuppliers",
        "BatchCriteria",
        "EvaluationScores",
        "AHPPairwiseComparisons",
        "AHPResults",
        "AHPCriteriaWeights",
        "AHPEvaluatorAssignments",
        "AHPEvaluatorComparisons",
        "TopsisIdealSolutions",
        "TopsisResults",
        "Approvals",
        "Reports",
        "AuditLogs",
        "BatchRoundSnapshots",
        "ContractAwardDeliveries",
        "PostContractReviews",
        "WebhookOutboxMessages",
        "IntegrationApiClients",
        "AuthLoginAttempts",
        "DataProtectionKeys"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ApplicationDbContext _context;
    private readonly IOptions<AiCopilotOptions> _aiOptions;
    private readonly IOptions<WebhookOptions> _webhookOptions;
    private readonly IConfiguration _configuration;
    private readonly ILogger<DatabaseReadinessProbe> _logger;

    public DatabaseReadinessProbe(
        ApplicationDbContext context,
        IOptions<AiCopilotOptions> aiOptions,
        IOptions<WebhookOptions> webhookOptions,
        IConfiguration configuration,
        ILogger<DatabaseReadinessProbe> logger)
    {
        _context = context;
        _aiOptions = aiOptions;
        _webhookOptions = webhookOptions;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<DatabaseReadinessResult> CheckReadinessAsync(CancellationToken cancellationToken = default)
    {
        var aiCfg = _aiOptions.Value;
        var aiMode = (aiCfg.AllowExternalProviders && !string.Equals(aiCfg.Provider, "Offline", StringComparison.OrdinalIgnoreCase))
            ? aiCfg.Provider
            : "Offline";
        var webhookState = _webhookOptions.Value.Enabled ? "Enabled" : "Disabled";
        var multiState = _configuration.GetValue<bool>("MultiInstance:Enabled") ? "Enabled" : "SingleNode";

        if (!_context.Database.IsRelational())
        {
            return new DatabaseReadinessResult(
                IsReady: true,
                Status: "Healthy",
                Reason: "In-memory database store active.",
                MissingTablesCount: 0,
                Subsystems: new DatabaseReadinessSubsystems("Ready", aiMode, webhookState, multiState));
        }

        var rawConnStr = _context.Database.GetConnectionString();
        if (string.IsNullOrWhiteSpace(rawConnStr))
        {
            return new DatabaseReadinessResult(
                IsReady: false,
                Status: "Unhealthy",
                Reason: "Database connection configuration is unavailable.",
                MissingTablesCount: RequiredTables.Length,
                Subsystems: new DatabaseReadinessSubsystems("Unavailable", aiMode, webhookState, multiState));
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            var csb = new SqlConnectionStringBuilder(rawConnStr)
            {
                ConnectTimeout = 3
            };

            await using var conn = new SqlConnection(csb.ConnectionString);
            await conn.OpenAsync(timeoutCts.Token);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT [name] FROM sys.tables WHERE SCHEMA_NAME(schema_id) = N'dbo';";
            cmd.CommandTimeout = 3;

            var existingTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var reader = await cmd.ExecuteReaderAsync(timeoutCts.Token);
            while (await reader.ReadAsync(timeoutCts.Token))
            {
                existingTables.Add(reader.GetString(0));
            }

            var missingCount = RequiredTables.Count(t => !existingTables.Contains(t));
            if (missingCount > 0)
            {
                _logger.LogWarning("Readiness probe failed: {MissingTablesCount} required schema tables missing.", missingCount);
                return new DatabaseReadinessResult(
                    IsReady: false,
                    Status: "Unhealthy",
                    Reason: "Required database schema is incomplete.",
                    MissingTablesCount: missingCount,
                    Subsystems: new DatabaseReadinessSubsystems("SchemaIncomplete", aiMode, webhookState, multiState));
            }

            return new DatabaseReadinessResult(
                IsReady: true,
                Status: "Healthy",
                Reason: "Database connectivity and required schema verified.",
                MissingTablesCount: 0,
                Subsystems: new DatabaseReadinessSubsystems("Ready", aiMode, webhookState, multiState));
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Readiness probe timed out after 3 seconds.");
            return new DatabaseReadinessResult(
                IsReady: false,
                Status: "Unhealthy",
                Reason: "Database readiness probe timed out.",
                MissingTablesCount: RequiredTables.Length,
                Subsystems: new DatabaseReadinessSubsystems("Unavailable", aiMode, webhookState, multiState));
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Readiness probe failed ({ExceptionType}).", ex.GetType().Name);
            return new DatabaseReadinessResult(
                IsReady: false,
                Status: "Unhealthy",
                Reason: "Database dependency is unavailable.",
                MissingTablesCount: RequiredTables.Length,
                Subsystems: new DatabaseReadinessSubsystems("Unavailable", aiMode, webhookState, multiState));
        }
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var result = await CheckReadinessAsync(cancellationToken);
        var data = new Dictionary<string, object>
        {
            ["database"] = result.Subsystems.Database,
            ["missingTablesCount"] = result.MissingTablesCount,
            ["subsystems"] = result.Subsystems
        };

        return result.IsReady
            ? HealthCheckResult.Healthy(result.Reason, data)
            : HealthCheckResult.Unhealthy(result.Reason, data: data);
    }

    public static Task WriteLivenessResponseAsync(HttpContext context, HealthReport _)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = new
        {
            status = "Alive",
            version = "1.9.0",
            timestampUtc = DateTime.UtcNow
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonOptions));
    }

    public static Task WriteHealthResponseAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var entry = report.Entries.Values.FirstOrDefault();
        object? subsystems = null;
        if (entry.Data != null && entry.Data.TryGetValue("subsystems", out var subObj))
        {
            subsystems = subObj;
        }

        var payload = new
        {
            status = report.Status == HealthStatus.Healthy ? "Healthy" : "Unhealthy",
            version = "1.9.0",
            database = report.Status == HealthStatus.Healthy ? "Ready" : "Unavailable",
            reason = entry.Description ?? (report.Status == HealthStatus.Healthy ? "Ready" : "Unavailable"),
            subsystems,
            timestampUtc = DateTime.UtcNow
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonOptions));
    }
}
