using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Integration;

[Collection("SqlServer")]
public class MultiInstanceReadinessTests
{
    [Fact]
    public void MultiInstance_StartupFailsFast_WhenSharedReportsOrDbKeysAreMissing()
    {
        var server = Environment.GetEnvironmentVariable("DSS_TEST_SQL_SERVER") ?? ".";
        var dummyConnStr = $"Server={server};Database=master;Trusted_Connection=True;TrustServerCertificate=True;";

        var missingDbKeys = () =>
        {
            using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Production");
                    builder.UseSetting("ConnectionStrings:DefaultConnection", dummyConnStr);
                    builder.UseSetting("MultiInstance:Enabled", "true");
                    builder.UseSetting("MultiInstance:UseDatabaseDataProtectionKeys", "false");
                    builder.UseSetting("MultiInstance:SharedReportsDirectory", Path.GetTempPath());
                });
            factory.CreateClient();
        };

        missingDbKeys.Should().Throw<InvalidOperationException>()
            .WithMessage("*UseDatabaseDataProtectionKeys*");

        var missingSharedReports = () =>
        {
            using var factory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Production");
                    builder.UseSetting("ConnectionStrings:DefaultConnection", dummyConnStr);
                    builder.UseSetting("MultiInstance:Enabled", "true");
                    builder.UseSetting("MultiInstance:UseDatabaseDataProtectionKeys", "true");
                    builder.UseSetting("MultiInstance:SharedReportsDirectory", "relative/path/only");
                    builder.UseSetting("Reports:Directory", "");
                });
            factory.CreateClient();
        };

        missingSharedReports.Should().Throw<InvalidOperationException>()
            .WithMessage("*SharedReportsDirectory*");
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    public async Task TwoIndependentInstances_ShareAuthSession_AtomicLockout_AndGeneratedReports()
    {
        var dbName = $"SupplierSelectionDSS_F11_{Guid.NewGuid():N}"[..36];
        var (masterConnStr, dbConnStr) = ResolveSqlConnStrings(dbName);
        var sharedReportsDir = Path.Combine(Path.GetTempPath(), $"dss_f11_reports_{Guid.NewGuid():N}");
        Directory.CreateDirectory(sharedReportsDir);

        await ProvisionFreshDatabaseAsync(masterConnStr, dbConnStr, dbName);

        try
        {
            const string adminUsername = "mi.admin";
            const string adminPassword = "MultiNode@2026!Strong";
            var completedBatchId = await SeedMultiInstanceScenarioAsync(dbConnStr, adminUsername, adminPassword);

            using var nodeA = CreateNodeFactory(dbConnStr, sharedReportsDir);
            using var nodeB = CreateNodeFactory(dbConnStr, sharedReportsDir);

            // 1. Sign in on Node A -> DataProtection key persisted in SQL -> Node B accepts cookie for GET /Dashboard
            var clientA = nodeA.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            var clientB = nodeB.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = false
            });

            var authCookieHeader = await SignInAndGetAuthCookieAsync(clientA, adminUsername, adminPassword);
            authCookieHeader.Should().Contain("SupplierSelectionDSS.Auth=");

            await using (var db = CreateSqlContext(dbConnStr))
            {
                (await db.DataProtectionKeys.CountAsync()).Should().BeGreaterThan(0,
                    "multi-instance DataProtection keys must persist in dbo.DataProtectionKeys");
            }

            var nodeBDashboardReq = new HttpRequestMessage(HttpMethod.Get, "/Dashboard");
            nodeBDashboardReq.Headers.Add("Cookie", authCookieHeader);
            var nodeBDashboardResp = await clientB.SendAsync(nodeBDashboardReq);
            nodeBDashboardResp.StatusCode.Should().Be(HttpStatusCode.OK,
                "Node B must decrypt the authentication cookie signed by Node A via shared SQL DataProtection keys");

            // 2. Generate PDF & Excel on Node A -> Download via Node B -> identical SHA-256
            var reportCsrf = await GetCsrfTokenAsync(clientA, $"/EvaluationBatch/{completedBatchId}/Report");

            var pdfReq = new HttpRequestMessage(HttpMethod.Post, $"/EvaluationBatch/{completedBatchId}/Report/GeneratePdf")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = reportCsrf
                })
            };
            var pdfGenResp = await clientA.SendAsync(pdfReq);
            pdfGenResp.StatusCode.Should().Be(HttpStatusCode.Redirect);

            var excelReq = new HttpRequestMessage(HttpMethod.Post, $"/EvaluationBatch/{completedBatchId}/Report/GenerateExcel")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = reportCsrf
                })
            };
            var excelGenResp = await clientA.SendAsync(excelReq);
            excelGenResp.StatusCode.Should().Be(HttpStatusCode.Redirect);

            List<Report> generatedReports;
            await using (var db = CreateSqlContext(dbConnStr))
            {
                generatedReports = await db.Reports
                    .AsNoTracking()
                    .Where(r => r.BatchId == completedBatchId)
                    .OrderBy(r => r.ReportId)
                    .ToListAsync();
            }

            generatedReports.Should().HaveCount(2);
            foreach (var report in generatedReports)
            {
                var diskFile = Path.Combine(sharedReportsDir, Path.GetFileName(report.FilePath ?? string.Empty));
                File.Exists(diskFile).Should().BeTrue();
                var diskSha = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(diskFile)));

                var downloadReq = new HttpRequestMessage(HttpMethod.Get, $"/Report/Download/{report.ReportId}");
                downloadReq.Headers.Add("Cookie", authCookieHeader);
                var downloadResp = await clientB.SendAsync(downloadReq);
                downloadResp.StatusCode.Should().Be(HttpStatusCode.OK);

                var downloadedBytes = await downloadResp.Content.ReadAsByteArrayAsync();
                var downloadedSha = Convert.ToHexStringLower(SHA256.HashData(downloadedBytes));
                downloadedSha.Should().Be(diskSha, "Node B must serve the exact file generated by Node A");
            }

            // 3. Split 5 failed logins across Node A (3x) and Node B (2x) -> atomic SQL lockout enforced by both nodes
            var failClientA = nodeA.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            var failClientB = nodeB.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                AllowAutoRedirect = false,
                HandleCookies = true
            });

            for (var i = 0; i < 3; i++)
            {
                await PostLoginAsync(failClientA, adminUsername, "WrongPassword!A");
            }

            for (var i = 0; i < 2; i++)
            {
                await PostLoginAsync(failClientB, adminUsername, "WrongPassword!B");
            }

            await using (var db = CreateSqlContext(dbConnStr))
            {
                var attemptRow = await db.AuthLoginAttempts.AsNoTracking().SingleAsync();
                attemptRow.LockoutUntilUtc.Should().NotBeNull();
                attemptRow.LockoutUntilUtc!.Value.Should().BeAfter(DateTime.UtcNow);
            }

            // Valid password on EITHER node must now be blocked due to cross-node lockout
            var lockedOutOnB = await PostLoginAsync(failClientB, adminUsername, adminPassword);
            lockedOutOnB.StatusCode.Should().Be(HttpStatusCode.OK);
            (await lockedOutOnB.Content.ReadAsStringAsync()).Should().Contain("Account temporarily locked");

            var lockedOutOnA = await PostLoginAsync(failClientA, adminUsername, adminPassword);
            lockedOutOnA.StatusCode.Should().Be(HttpStatusCode.OK);
            (await lockedOutOnA.Content.ReadAsStringAsync()).Should().Contain("Account temporarily locked");
        }
        finally
        {
            await DropDatabaseIfExistsAsync(masterConnStr, dbName);
            if (Directory.Exists(sharedReportsDir))
            {
                try { Directory.Delete(sharedReportsDir, recursive: true); } catch { }
            }
        }
    }

    private static WebApplicationFactory<Program> CreateNodeFactory(string dbConnStr, string sharedReportsDir)
    {
        return new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Production");
                builder.UseSetting("ConnectionStrings:DefaultConnection", dbConnStr);
                builder.UseSetting("AiCopilot:Provider", "Offline");
                builder.UseSetting("AiCopilot:AllowExternalProviders", "false");
                builder.UseSetting("Webhooks:Enabled", "false");
                builder.UseSetting("MultiInstance:Enabled", "true");
                builder.UseSetting("MultiInstance:UseDatabaseDataProtectionKeys", "true");
                builder.UseSetting("MultiInstance:SharedReportsDirectory", sharedReportsDir);
                builder.UseSetting("Reports:Directory", sharedReportsDir);
            });
    }

    private static ApplicationDbContext CreateSqlContext(string dbConnStr) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(dbConnStr).Options);

    private static async Task<string> SignInAndGetAuthCookieAsync(HttpClient client, string username, string password)
    {
        var resp = await PostLoginAsync(client, username, password);
        resp.StatusCode.Should().Be(HttpStatusCode.Redirect);
        resp.Headers.TryGetValues("Set-Cookie", out var setCookies).Should().BeTrue();
        var rawCookie = setCookies!.First(c => c.StartsWith("SupplierSelectionDSS.Auth=", StringComparison.Ordinal));
        return rawCookie.Split(';', 2)[0];
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(HttpClient client, string username, string password)
    {
        var csrf = await GetCsrfTokenAsync(client, "/Account/Login");
        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = csrf,
            ["Username"] = username,
            ["Password"] = password,
            ["RememberMe"] = "false"
        });
        return await client.PostAsync("/Account/Login", form);
    }

    private static async Task<string> GetCsrfTokenAsync(HttpClient client, string url)
    {
        var resp = await client.GetAsync(url);
        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await resp.Content.ReadAsStringAsync();
        var match = Regex.Match(html, @"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""");
        match.Success.Should().BeTrue($"expected antiforgery token on {url}");
        return match.Groups[1].Value;
    }

    private static async Task<int> SeedMultiInstanceScenarioAsync(string dbConnStr, string adminUsername, string adminPassword)
    {
        await using var db = CreateSqlContext(dbConnStr);
        var admin = new User
        {
            Username = adminUsername,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminPassword, workFactor: 11),
            FullName = "Multi Instance Admin",
            Email = "mi.admin@example.test",
            Role = UserRole.Administrator,
            Status = EntityStatus.Active,
            CreatedAt = DateTime.UtcNow
        };
        var grp = new ProductGroup { GroupCode = "MI-PG01", GroupName = "Shared Infra Materials", Status = EntityStatus.Active };
        var s1 = new Supplier { SupplierCode = "MI-S01", SupplierName = "Alpha Shared", Status = EntityStatus.Active };
        var s2 = new Supplier { SupplierCode = "MI-S02", SupplierName = "Beta Shared", Status = EntityStatus.Active };
        var c1 = new Criterion { CriteriaCode = "MI-C01", CriteriaName = "Cost", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaCode = "MI-C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Điểm", Status = EntityStatus.Active };
        s1.Groups.Add(grp);
        s2.Groups.Add(grp);

        db.Users.Add(admin);
        db.ProductGroups.Add(grp);
        db.Suppliers.AddRange(s1, s2);
        db.Criteria.AddRange(c1, c2);
        await db.SaveChangesAsync();

        var batch = new EvaluationBatch
        {
            BatchCode = "MI-B01",
            BatchName = "Multi-Instance Shared Report Batch",
            GroupId = grp.GroupId,
            Status = BatchStatus.Evaluating,
            CreatedBy = admin.UserId,
            CreatedAt = DateTime.UtcNow
        };
        batch.Suppliers.Add(s1);
        batch.Suppliers.Add(s2);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);
        db.EvaluationBatches.Add(batch);
        await db.SaveChangesAsync();

        db.EvaluationScores.AddRange(
            new EvaluationScore { BatchId = batch.BatchId, SupplierId = s1.SupplierId, CriteriaId = c1.CriteriaId, ScoreValue = 1000m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = batch.BatchId, SupplierId = s1.SupplierId, CriteriaId = c2.CriteriaId, ScoreValue = 9m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = batch.BatchId, SupplierId = s2.SupplierId, CriteriaId = c1.CriteriaId, ScoreValue = 1200m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow },
            new EvaluationScore { BatchId = batch.BatchId, SupplierId = s2.SupplierId, CriteriaId = c2.CriteriaId, ScoreValue = 8m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow });
        db.AhppairwiseComparisons.AddRange(
            new AhppairwiseComparison { BatchId = batch.BatchId, CriteriaRowId = c1.CriteriaId, CriteriaColId = c1.CriteriaId, ComparisonValue = 1m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { BatchId = batch.BatchId, CriteriaRowId = c1.CriteriaId, CriteriaColId = c2.CriteriaId, ComparisonValue = 2m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { BatchId = batch.BatchId, CriteriaRowId = c2.CriteriaId, CriteriaColId = c1.CriteriaId, ComparisonValue = 0.5m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { BatchId = batch.BatchId, CriteriaRowId = c2.CriteriaId, CriteriaColId = c2.CriteriaId, ComparisonValue = 1m, EvaluatedBy = admin.UserId, EvaluatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var rv = await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batch.BatchId).Select(b => b.RowVersion).SingleAsync();
        await new AHPService(db, new AHPCalculationService()).CalculateAsync(batch.BatchId, BatchConcurrencyHelper.ToBase64(rv));

        rv = await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batch.BatchId).Select(b => b.RowVersion).SingleAsync();
        var topsisCalc = new TOPSISCalculationService();
        var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
        await topsisSvc.CalculateAsync(batch.BatchId, BatchConcurrencyHelper.ToBase64(rv));

        rv = await db.EvaluationBatches.AsNoTracking().Where(b => b.BatchId == batch.BatchId).Select(b => b.RowVersion).SingleAsync();
        await new DecisionResultService(db, topsisSvc).ApproveAsync(batch.BatchId, s1.SupplierId, admin.UserId, "Approved MI-B01", BatchConcurrencyHelper.ToBase64(rv));

        return batch.BatchId;
    }

    private static (string MasterConnStr, string DbConnStr) ResolveSqlConnStrings(string dbName)
    {
        var baseConnStr = Environment.GetEnvironmentVariable("DSS_TEST_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(baseConnStr))
        {
            var formatted = baseConnStr.Contains("{0}") ? string.Format(baseConnStr, dbName) : baseConnStr;
            var builder = new SqlConnectionStringBuilder(formatted) { ConnectTimeout = 30, InitialCatalog = "master" };
            var master = builder.ConnectionString;
            builder.InitialCatalog = dbName;
            return (master, builder.ConnectionString);
        }

        var server = Environment.GetEnvironmentVariable("DSS_TEST_SQL_SERVER") ?? ".";
        return (
            $"Server={server};Database=master;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30",
            $"Server={server};Database={dbName};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30");
    }

    private static async Task ProvisionFreshDatabaseAsync(string masterConnStr, string dbConnStr, string dbName)
    {
        await using (var masterConn = new SqlConnection(masterConnStr))
        {
            await masterConn.OpenAsync();
            await using var cmd = masterConn.CreateCommand();
            cmd.CommandText = $"CREATE DATABASE [{dbName}];";
            await cmd.ExecuteNonQueryAsync();
        }

        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var schemaSql = await File.ReadAllTextAsync(Path.Combine(repoRoot, "database", "01_schema.sql"));
        var batches = Regex.Split(schemaSql, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

        await using var conn = new SqlConnection(dbConnStr);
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

    private static async Task DropDatabaseIfExistsAsync(string masterConnStr, string dbName)
    {
        SqlConnection.ClearAllPools();
        await using var conn = new SqlConnection(masterConnStr);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
IF DB_ID(N'{dbName}') IS NOT NULL
BEGIN
    ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE [{dbName}];
END";
        await cmd.ExecuteNonQueryAsync();
    }
}
