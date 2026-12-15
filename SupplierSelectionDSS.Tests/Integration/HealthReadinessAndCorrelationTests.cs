using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace SupplierSelectionDSS.Tests.Integration;

[Collection("SqlServer")]
public class HealthReadinessAndCorrelationTests
{
    private static string ResolveMasterConnString(string dbName, out string dbConnString)
    {
        var baseConnStr = Environment.GetEnvironmentVariable("DSS_TEST_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(baseConnStr))
        {
            var formatted = baseConnStr.Contains("{0}") ? string.Format(baseConnStr, dbName) : baseConnStr;
            var builder = new SqlConnectionStringBuilder(formatted) { ConnectTimeout = 30 };
            builder.InitialCatalog = "master";
            var master = builder.ConnectionString;
            builder.InitialCatalog = dbName;
            dbConnString = builder.ConnectionString;
            return master;
        }

        var server = Environment.GetEnvironmentVariable("DSS_TEST_SQL_SERVER") ?? @"(localdb)\DSSAudit20261215";
        dbConnString = $"Server={server};Database={dbName};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30";
        return $"Server={server};Database=master;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30";
    }

    private static async Task ApplyFullSchemaAsync(string dbConnString)
    {
        var baseDir = AppContext.BaseDirectory;
        var repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
        var schemaPath = Path.Combine(repoRoot, "database", "01_schema.sql");
        var sqlContent = await File.ReadAllTextAsync(schemaPath);

        var batches = Regex.Split(sqlContent, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        await using var conn = new SqlConnection(dbConnString);
        await conn.OpenAsync();

        foreach (var rawBatch in batches)
        {
            var batch = rawBatch.Trim();
            if (string.IsNullOrWhiteSpace(batch) ||
                Regex.IsMatch(batch, @"\bUSE\s+master\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"\bSET\s+NOEXEC\s+ON\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"\bALTER\s+DATABASE\s+SupplierSelectionDSS\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"\bCREATE\s+DATABASE\b", RegexOptions.IgnoreCase) ||
                Regex.IsMatch(batch, @"^\s*USE\s+\[?SupplierSelectionDSS\]?\s*;?\s*$", RegexOptions.IgnoreCase))
            {
                continue;
            }

            batch = Regex.Replace(batch, @"^\s*USE\s+\[?SupplierSelectionDSS\]?\s*;?", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Multiline).Trim();
            if (string.IsNullOrWhiteSpace(batch))
            {
                continue;
            }

            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 180;
            cmd.CommandText = batch;
            await cmd.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task HealthEndpoints_Return503_InProduction_WhenDatabaseIsMissing_AndPropagateCorrelationId()
    {
        var server = Environment.GetEnvironmentVariable("DSS_TEST_SQL_SERVER") ?? @"(localdb)\DSSAudit20261215";
        var missingDbName = "DSS_MissingDb_" + Guid.NewGuid().ToString("N")[..10];
        var missingConnStr = $"Server={server};Database={missingDbName};Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=2";

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("ConnectionStrings:DefaultConnection", missingConnStr);
                builder.UseSetting("AiCopilot:Provider", "Offline");
                builder.UseSetting("Webhooks:Enabled", "false");
            });

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var liveReq = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        liveReq.Headers.Add("X-Correlation-Id", "audit-corr-f05-live");
        var liveResp = await client.SendAsync(liveReq);
        liveResp.StatusCode.Should().Be(HttpStatusCode.OK, "liveness endpoint must remain 200 regardless of DB outage");
        liveResp.Headers.TryGetValues("X-Correlation-Id", out var liveCorrValues).Should().BeTrue();
        liveCorrValues!.First().Should().Be("audit-corr-f05-live");

        var readyResp = await client.GetAsync("/health");
        var readyAliasResp = await client.GetAsync("/health/ready");
        var apiHealthResp = await client.GetAsync("/api/v1/health");

        readyResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "/health readiness must return 503 when SQL database does not exist");
        readyAliasResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        apiHealthResp.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "/api/v1/health must return 503 when SQL database does not exist");

        apiHealthResp.Headers.Contains("X-Correlation-Id").Should().BeTrue("missing request X-Correlation-Id must auto-generate one on response");

        var readyBody = await readyResp.Content.ReadAsStringAsync();
        var apiBody = await apiHealthResp.Content.ReadAsStringAsync();
        readyBody.Should().NotContain(missingDbName, "readiness endpoint must not leak connection details");
        readyBody.Should().NotContain("Trusted_Connection", "readiness endpoint must not leak connection string");
        apiBody.Should().NotContain(missingDbName);
        apiBody.Should().Contain("\"status\":\"Unhealthy\"");

        using var doc = JsonDocument.Parse(apiBody);
        doc.RootElement.GetProperty("version").GetString().Should().Be("1.9.1");
        doc.RootElement.GetProperty("subsystems").GetProperty("aiCopilot").GetString().Should().Be("Offline");
        doc.RootElement.GetProperty("subsystems").GetProperty("webhooks").GetString().Should().Be("Disabled");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task HealthReadiness_TransitionsFrom503PartialSchema_To200Ready_AfterFullSchemaApplied()
    {
        var dbName = "DSS_HealthProbe_" + Guid.NewGuid().ToString("N")[..10];
        var masterConnStr = ResolveMasterConnString(dbName, out var dbConnStr);

        await using (var masterConn = new SqlConnection(masterConnStr))
        {
            await masterConn.OpenAsync();
            await using var cmd = masterConn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{dbName}];";
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            // Seed an incomplete partial schema (only 1 table out of 26)
            await using (var dbConn = new SqlConnection(dbConnStr))
            {
                await dbConn.OpenAsync();
                await using var cmd = dbConn.CreateCommand();
                cmd.CommandText = "CREATE TABLE dbo.Users (UserId INT NOT NULL PRIMARY KEY);";
                await cmd.ExecuteNonQueryAsync();
            }

            using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Production");
                    builder.UseSetting("ConnectionStrings:DefaultConnection", dbConnStr);
                    builder.UseSetting("AiCopilot:Provider", "Offline");
                    builder.UseSetting("Webhooks:Enabled", "false");
                });

            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

            // Liveness 200 while readiness/API report 503 due to incomplete schema
            (await client.GetAsync("/health/live")).StatusCode.Should().Be(HttpStatusCode.OK);
            (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await client.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            (await client.GetAsync("/api/v1/health")).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);

            // Drop partial stub and provision all 26 schema objects
            await using (var dbConn = new SqlConnection(dbConnStr))
            {
                await dbConn.OpenAsync();
                await using var cmd = dbConn.CreateCommand();
                cmd.CommandText = "DROP TABLE dbo.Users;";
                await cmd.ExecuteNonQueryAsync();
            }

            await ApplyFullSchemaAsync(dbConnStr);

            var recoveredReady = await client.GetAsync("/health");
            var recoveredReadyAlias = await client.GetAsync("/health/ready");
            var recoveredApi = await client.GetAsync("/api/v1/health");

            recoveredReady.StatusCode.Should().Be(HttpStatusCode.OK);
            recoveredReadyAlias.StatusCode.Should().Be(HttpStatusCode.OK);
            recoveredApi.StatusCode.Should().Be(HttpStatusCode.OK);

            var apiJson = await recoveredApi.Content.ReadAsStringAsync();
            apiJson.Should().Contain("\"status\":\"Healthy\"");
            apiJson.Should().Contain("\"database\":\"Ready\"");
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await using var masterConn = new SqlConnection(masterConnStr);
            await masterConn.OpenAsync();
            await using var cmd = masterConn.CreateCommand();
            cmd.CommandText = $@"
IF DB_ID(N'{dbName}') IS NOT NULL
BEGIN
    ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE [{dbName}];
END";
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
