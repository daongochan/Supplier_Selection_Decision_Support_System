using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Controllers;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Infrastructure.Webhooks;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;
using Xunit.Abstractions;

namespace SupplierSelectionDSS.Tests.Integration;

[Collection("SqlServer")]
public class SqlServerDecisionIntegrityTests : IAsyncLifetime
{
    private readonly ITestOutputHelper _output;
    private readonly string _dbName = "SupplierSelectionDSS_F01Test_" + Guid.NewGuid().ToString("N")[..12];
    private string _masterConnString = string.Empty;
    private string _testConnString = string.Empty;
    private bool _databaseCreated;

    public SqlServerDecisionIntegrityTests(ITestOutputHelper output)
    {
        _output = output;
    }

    public async Task InitializeAsync()
    {
        var baseConnStr = Environment.GetEnvironmentVariable("DSS_TEST_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(baseConnStr))
        {
            var formatted = baseConnStr.Contains("{0}") ? string.Format(baseConnStr, _dbName) : baseConnStr;
            var builder = new SqlConnectionStringBuilder(formatted)
            {
                ConnectTimeout = 30,
                InitialCatalog = "master"
            };
            _masterConnString = builder.ConnectionString;
            builder.InitialCatalog = _dbName;
            _testConnString = builder.ConnectionString;
        }
        else
        {
            var baseServer = Environment.GetEnvironmentVariable("DSS_TEST_SQL_SERVER") ?? ".";
            if (baseServer.StartsWith("np:", StringComparison.OrdinalIgnoreCase))
            {
                baseServer = "np:" + Regex.Replace(baseServer[3..], @"\\+", @"\");
                if (baseServer.StartsWith(@"np:\.\", StringComparison.OrdinalIgnoreCase))
                {
                    baseServer = @"np:\\.\" + baseServer[6..];
                }
            }
            _masterConnString = $"Server={baseServer};Database=master;Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30";
            _testConnString = $"Server={baseServer};Database={_dbName};Trusted_Connection=True;TrustServerCertificate=True;MultipleActiveResultSets=True;Connect Timeout=30";
        }

        try
        {
            await using (var conn = new SqlConnection(_masterConnString))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandTimeout = 180;
                cmd.CommandText = $"CREATE DATABASE [{_dbName}];";
                await cmd.ExecuteNonQueryAsync();
            }

            _databaseCreated = true;
            await ApplySchemaToTestDatabaseAsync();
        }
        catch (Exception ex)
        {
            if (_databaseCreated)
            {
                try
                {
                    await TryDropDatabaseAsync();
                    _databaseCreated = false;
                }
                catch (Exception cleanupEx)
                {
                    _output.WriteLine($"[WARNING] Failed to cleanup test database '{_dbName}': {cleanupEx.Message}");
                }
            }

            throw new InvalidOperationException($"SQL Server test database initialization failed for '{_dbName}': {ex.Message}", ex);
        }
    }

    public async Task DisposeAsync()
    {
        if (!_databaseCreated)
        {
            return;
        }

        try
        {
            await TryDropDatabaseAsync();
            _databaseCreated = false;
        }
        catch (Exception ex)
        {
            _output.WriteLine($"[WARNING] Failed to drop disposable test database '{_dbName}': {ex.Message}");
        }
    }

    private async Task TryDropDatabaseAsync()
    {
        SqlConnection.ClearAllPools();
        await using var conn = new SqlConnection(_masterConnString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 180;
        cmd.CommandText = $@"
IF DB_ID(N'{_dbName}') IS NOT NULL
BEGIN
    ALTER DATABASE [{_dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE [{_dbName}];
END";
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task ApplySchemaToTestDatabaseAsync()
    {
        var baseDir = AppContext.BaseDirectory;
        var repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
        var schemaPath = Path.Combine(repoRoot, "database", "01_schema.sql");
        var sqlContent = await File.ReadAllTextAsync(schemaPath);

        var batches = Regex.Split(sqlContent, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        await using var conn = new SqlConnection(_testConnString);
        await conn.OpenAsync();

        foreach (var rawBatch in batches)
        {
            var batch = rawBatch.Trim();
            if (string.IsNullOrWhiteSpace(batch))
            {
                continue;
            }

            if (Regex.IsMatch(batch, @"\bUSE\s+master\b", RegexOptions.IgnoreCase) ||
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

    private ApplicationDbContext CreateSqlContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(_testConnString)
            .Options;
        return new ApplicationDbContext(options);
    }

    private async Task<string> GetFreshRowVersionAsync(int batchId)
    {
        await using var db = CreateSqlContext();
        var batch = await db.EvaluationBatches.AsNoTracking().FirstAsync(x => x.BatchId == batchId);
        return BatchConcurrencyHelper.ToBase64(batch.RowVersion);
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    [Trait("Category", "Integration")]
    public async Task SqlServer_F01_DemoB03_WeightSwap_InvalidatesStaleTopsis_And_BlocksStaleApproval()
    {
        int batchId;
        int adminId, staffId, expertId, managerId;
        int s03Id, s09Id, s10Id;
        int c01Id, c02Id, c03Id, c06Id;

        await using (var db = CreateSqlContext())
        {
            var admin = new User { Username = "demo.admin", PasswordHash = "hash", FullName = "Demo Administrator", Role = UserRole.Administrator, Status = EntityStatus.Active };
            var staff = new User { Username = "demo.staff", PasswordHash = "hash", FullName = "Demo Purchasing Staff", Role = UserRole.PurchasingStaff, Status = EntityStatus.Active };
            var expert = new User { Username = "demo.expert", PasswordHash = "hash", FullName = "Demo Evaluation Expert", Role = UserRole.Expert, Status = EntityStatus.Active };
            var manager = new User { Username = "demo.manager", PasswordHash = "hash", FullName = "Demo Procurement Manager", Role = UserRole.Manager, Status = EntityStatus.Active };
            db.Users.AddRange(admin, staff, expert, manager);

            var group = new ProductGroup { GroupCode = "DEMO-PG03", GroupName = "Logistics & Warehouse Services", Status = EntityStatus.Active };
            db.ProductGroups.Add(group);

            var s03 = new Supplier { SupplierCode = "DEMO-S03", SupplierName = "Tan Phu Vinh", Status = EntityStatus.Active };
            var s09 = new Supplier { SupplierCode = "DEMO-S09", SupplierName = "Viettel Post", Status = EntityStatus.Active };
            var s10 = new Supplier { SupplierCode = "DEMO-S10", SupplierName = "Giao Hang Tiet Kiem", Status = EntityStatus.Active };
            db.Suppliers.AddRange(s03, s09, s10);

            var c01 = new Criterion { CriteriaCode = "DEMO-C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
            var c02 = new Criterion { CriteriaCode = "DEMO-C02", CriteriaName = "Product Quality", CriteriaType = CriteriaType.Benefit, Unit = "Score", Status = EntityStatus.Active };
            var c03 = new Criterion { CriteriaCode = "DEMO-C03", CriteriaName = "Lead Time", CriteriaType = CriteriaType.Cost, Unit = "Days", Status = EntityStatus.Active };
            var c06 = new Criterion { CriteriaCode = "DEMO-C06", CriteriaName = "Payment Terms", CriteriaType = CriteriaType.Benefit, Unit = "Days", Status = EntityStatus.Active };
            db.Criteria.AddRange(c01, c02, c03, c06);

            await db.SaveChangesAsync();

            adminId = admin.UserId;
            staffId = staff.UserId;
            expertId = expert.UserId;
            managerId = manager.UserId;
            s03Id = s03.SupplierId;
            s09Id = s09.SupplierId;
            s10Id = s10.SupplierId;
            c01Id = c01.CriteriaId;
            c02Id = c02.CriteriaId;
            c03Id = c03.CriteriaId;
            c06Id = c06.CriteriaId;

            var batch = new EvaluationBatch
            {
                BatchCode = "DEMO-B03",
                BatchName = "F01 DEMO-B03 Integrity Test",
                GroupId = group.GroupId,
                Status = BatchStatus.Evaluating,
                CreatedBy = staffId,
                CreatedAt = DateTime.UtcNow
            };
            batch.Suppliers.Add(s03);
            batch.Suppliers.Add(s09);
            batch.Suppliers.Add(s10);
            batch.Criteria.Add(c01);
            batch.Criteria.Add(c02);
            batch.Criteria.Add(c03);
            batch.Criteria.Add(c06);
            db.EvaluationBatches.Add(batch);
            await db.SaveChangesAsync();
            batchId = batch.BatchId;
        }

        // Seed 12 scores matching DEMO-B03
        await using (var db = CreateSqlContext())
        {
            var evalSvc = new EvaluationService(db);
            var rv = await GetFreshRowVersionAsync(batchId);
            await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
            {
                BatchId = batchId,
                RowVersion = rv,
                Rows = new List<EvaluationScoreInputRowViewModel>
                {
                    new() { SupplierId = s09Id, Scores = new Dictionary<int, decimal?> { { c01Id, 45_000_000m }, { c02Id, 9.0m }, { c03Id, 2m }, { c06Id, 45m } } },
                    new() { SupplierId = s10Id, Scores = new Dictionary<int, decimal?> { { c01Id, 42_000_000m }, { c02Id, 8.5m }, { c03Id, 3m }, { c06Id, 30m } } },
                    new() { SupplierId = s03Id, Scores = new Dictionary<int, decimal?> { { c01Id, 48_000_000m }, { c02Id, 8.8m }, { c03Id, 2m }, { c06Id, 60m } } }
                }
            }, staffId);
        }

        // Step A: Weights (9, 1) + ballots -> AIJ + TOPSIS -> DEMO-S09 Rank #1 (~0.547051), DEMO-S03 Rank #3
        await using (var db = CreateSqlContext())
        {
            var groupSvc = new GroupAHPService(db, new AHPCalculationService());
            await groupSvc.SaveCommitteeAsync(batchId, new[]
            {
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = adminId, ExpertWeight = 9m },
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = expertId, ExpertWeight = 1m }
            }, await GetFreshRowVersionAsync(batchId));

            // Evaluator 1 (admin): prioritizes C01 at 9, others equal
            await groupSvc.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = new List<AHPComparisonInputItemViewModel>
                {
                    new() { CriteriaRowId = c01Id, CriteriaColId = c02Id, ScaleCode = "9" },
                    new() { CriteriaRowId = c01Id, CriteriaColId = c03Id, ScaleCode = "9" },
                    new() { CriteriaRowId = c01Id, CriteriaColId = c06Id, ScaleCode = "9" },
                    new() { CriteriaRowId = c02Id, CriteriaColId = c03Id, ScaleCode = "1" },
                    new() { CriteriaRowId = c02Id, CriteriaColId = c06Id, ScaleCode = "1" },
                    new() { CriteriaRowId = c03Id, CriteriaColId = c06Id, ScaleCode = "1" }
                }
            }, adminId, submitFinal: true);

            // Evaluator 2 (expert): prioritizes C06 at 9, others equal
            await groupSvc.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = new List<AHPComparisonInputItemViewModel>
                {
                    new() { CriteriaRowId = c01Id, CriteriaColId = c02Id, ScaleCode = "1" },
                    new() { CriteriaRowId = c01Id, CriteriaColId = c03Id, ScaleCode = "1" },
                    new() { CriteriaRowId = c01Id, CriteriaColId = c06Id, ScaleCode = "1/9" },
                    new() { CriteriaRowId = c02Id, CriteriaColId = c03Id, ScaleCode = "1" },
                    new() { CriteriaRowId = c02Id, CriteriaColId = c06Id, ScaleCode = "1/9" },
                    new() { CriteriaRowId = c03Id, CriteriaColId = c06Id, ScaleCode = "1/9" }
                }
            }, expertId, submitFinal: true);

            await groupSvc.AggregateConsensusAsync(batchId, adminId, await GetFreshRowVersionAsync(batchId));

            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));

            var resultsA = await db.TopsisResults.AsNoTracking().Where(r => r.BatchId == batchId).ToListAsync();
            var s09RankA = resultsA.Single(r => r.SupplierId == s09Id);
            var s03RankA = resultsA.Single(r => r.SupplierId == s03Id);
            s09RankA.RankNo.Should().Be(1);
            s09RankA.ClosenessCoefficient.Should().BeApproximately(0.547051m, 0.001m);
            s03RankA.RankNo.Should().Be(3);
        }

        // Step B: Change weights to (1, 9), aggregate + recalculate TOPSIS -> DEMO-S03 Rank #1 (~0.965370)
        await using (var db = CreateSqlContext())
        {
            var groupSvc = new GroupAHPService(db, new AHPCalculationService());
            await groupSvc.SaveCommitteeAsync(batchId, new[]
            {
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = adminId, ExpertWeight = 1m },
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = expertId, ExpertWeight = 9m }
            }, await GetFreshRowVersionAsync(batchId));

            await groupSvc.AggregateConsensusAsync(batchId, adminId, await GetFreshRowVersionAsync(batchId));

            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));

            var resultsB = await db.TopsisResults.AsNoTracking().Where(r => r.BatchId == batchId).ToListAsync();
            var s03RankB = resultsB.Single(r => r.SupplierId == s03Id);
            s03RankB.RankNo.Should().Be(1);
            s03RankB.ClosenessCoefficient.Should().BeApproximately(0.965370m, 0.001m);
        }

        // Step C: Revert weights to (9, 1) and ONLY save committee -> ranking B must become invalid/stale!
        await using (var db = CreateSqlContext())
        {
            var groupSvc = new GroupAHPService(db, new AHPCalculationService());
            await groupSvc.SaveCommitteeAsync(batchId, new[]
            {
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = adminId, ExpertWeight = 9m },
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = expertId, ExpertWeight = 1m }
            }, await GetFreshRowVersionAsync(batchId));

            var readinessSvc = new BatchWorkflowReadinessService(db);
            var readiness = await readinessSvc.GetReadinessAsync(batchId);
            readiness.Should().NotBeNull();
            readiness!.IsAhpReady.Should().BeFalse("committee weights changed without re-aggregating AIJ");
            readiness.IsTopsisComplete.Should().BeFalse("stale TOPSIS ranking B must be invalidated after committee weight change");

            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            var decisionSvc = new DecisionResultService(db, topsisSvc, NullLogger<DecisionResultService>.Instance);
            var vm = await decisionSvc.GetResultAsync(batchId);
            vm.Should().NotBeNull();
            vm!.Ranking.Should().BeEmpty("UI and API must not treat stale Step B ranking as current");
        }

        // Step D: Direct approval of DEMO-S03 with fresh RowVersion (both without and with notes) MUST be rejected
        var webhookMock = new Mock<IWebhookDispatcher>();
        await using (var db = CreateSqlContext())
        {
            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            var decisionSvc = new DecisionResultService(db, topsisSvc, NullLogger<DecisionResultService>.Instance, webhookDispatcher: webhookMock.Object);

            var rvD1 = await GetFreshRowVersionAsync(batchId);
            var actNoNotes = () => decisionSvc.ApproveAsync(batchId, s03Id, managerId, null, rvD1);
            await actNoNotes.Should().ThrowAsync<BusinessRuleException>();

            var rvD2 = await GetFreshRowVersionAsync(batchId);
            var actWithNotes = () => decisionSvc.ApproveAsync(batchId, s03Id, managerId, "Attempt to approve stale ranking", rvD2);
            await actWithNotes.Should().ThrowAsync<BusinessRuleException>();

            (await db.Approvals.CountAsync(a => a.BatchId == batchId)).Should().Be(0);
            (await db.BatchRoundSnapshots.CountAsync(s => s.BatchId == batchId)).Should().Be(0);
            var batchAfterD = await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batchId);
            batchAfterD.Status.Should().Be(BatchStatus.Evaluating);
            webhookMock.Verify(w => w.DispatchAsync(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        // Step E: Re-aggregate + recalculate TOPSIS with (9, 1) -> restores Step A; approving DEMO-S03 requires justification & Manager/Admin role
        await using (var db = CreateSqlContext())
        {
            var groupSvc = new GroupAHPService(db, new AHPCalculationService());
            await groupSvc.AggregateConsensusAsync(batchId, adminId, await GetFreshRowVersionAsync(batchId));

            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));

            var resultsE = await db.TopsisResults.AsNoTracking().Where(r => r.BatchId == batchId).ToListAsync();
            resultsE.Single(r => r.SupplierId == s09Id).RankNo.Should().Be(1);
            resultsE.Single(r => r.SupplierId == s09Id).ClosenessCoefficient.Should().BeApproximately(0.547051m, 0.001m);
            resultsE.Single(r => r.SupplierId == s03Id).RankNo.Should().Be(3);

            var decisionSvc = new DecisionResultService(db, topsisSvc, NullLogger<DecisionResultService>.Instance);

            var rvE1 = await GetFreshRowVersionAsync(batchId);
            var actMissingReason = () => decisionSvc.ApproveAsync(batchId, s03Id, managerId, null, rvE1);
            await actMissingReason.Should().ThrowAsync<BusinessRuleException>();

            var rvE2 = await GetFreshRowVersionAsync(batchId);
            var actWrongRole = () => decisionSvc.ApproveAsync(batchId, s03Id, staffId, "Staff lacks approval authority", rvE2);
            await actWrongRole.Should().ThrowAsync<BusinessRuleException>();

            var approvalId = await decisionSvc.ApproveAsync(batchId, s03Id, managerId, "Approved Rank #3 DEMO-S03 for strategic payment terms after full recalculation.", await GetFreshRowVersionAsync(batchId));
            approvalId.Should().BeGreaterThan(0);

            var completedBatch = await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batchId);
            completedBatch.Status.Should().Be(BatchStatus.Completed);
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    [Trait("Category", "Integration")]
    public async Task SqlServer_F02_DemoB01_NonAwardedSupplierKpi_MustBeBlocked_And_PreserveRiskScore()
    {
        int batchId, staffId, managerId, s01Id, s02Id, s03Id, s04Id;

        await using (var db = CreateSqlContext())
        {
            var staff = new User { Username = "demo.staff.f02", PasswordHash = "hash", FullName = "Demo Staff", Role = UserRole.PurchasingStaff, Status = EntityStatus.Active };
            var manager = new User { Username = "demo.manager.f02", PasswordHash = "hash", FullName = "Demo Manager", Role = UserRole.Manager, Status = EntityStatus.Active };
            db.Users.AddRange(staff, manager);

            var group = new ProductGroup { GroupCode = "DEMO-PG01", GroupName = "Packaging Materials", Status = EntityStatus.Active };
            db.ProductGroups.Add(group);

            var s01 = new Supplier { SupplierCode = "DEMO-S01", SupplierName = "Hong Ha", Status = EntityStatus.Active };
            var s02 = new Supplier { SupplierCode = "DEMO-S02", SupplierName = "Thien Long", Status = EntityStatus.Active };
            var s03 = new Supplier { SupplierCode = "DEMO-S03", SupplierName = "Tan Phu Vinh", Status = EntityStatus.Active };
            var s04 = new Supplier { SupplierCode = "DEMO-S04", SupplierName = "Bao Bi Sai Gon", Status = EntityStatus.Active };
            db.Suppliers.AddRange(s01, s02, s03, s04);

            var c01 = new Criterion { CriteriaCode = "DEMO-C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
            var c02 = new Criterion { CriteriaCode = "DEMO-C02", CriteriaName = "Product Quality", CriteriaType = CriteriaType.Benefit, Unit = "Score", Status = EntityStatus.Active };
            var c03 = new Criterion { CriteriaCode = "DEMO-C03", CriteriaName = "Lead Time", CriteriaType = CriteriaType.Cost, Unit = "Days", Status = EntityStatus.Active };
            var c05 = new Criterion { CriteriaCode = "DEMO-C05", CriteriaName = "After-Sales Service", CriteriaType = CriteriaType.Benefit, Unit = "Score", Status = EntityStatus.Active };
            db.Criteria.AddRange(c01, c02, c03, c05);
            await db.SaveChangesAsync();

            staffId = staff.UserId;
            managerId = manager.UserId;
            s01Id = s01.SupplierId;
            s02Id = s02.SupplierId;
            s03Id = s03.SupplierId;
            s04Id = s04.SupplierId;

            var batch = new EvaluationBatch
            {
                BatchCode = "DEMO-B01",
                BatchName = "F02 DEMO-B01 Completed Batch",
                GroupId = group.GroupId,
                Status = BatchStatus.Evaluating,
                CreatedBy = staffId,
                CreatedAt = DateTime.UtcNow
            };
            batch.Suppliers.Add(s01);
            batch.Suppliers.Add(s02);
            batch.Suppliers.Add(s03);
            batch.Suppliers.Add(s04);
            batch.Criteria.Add(c01);
            batch.Criteria.Add(c02);
            batch.Criteria.Add(c03);
            batch.Criteria.Add(c05);
            db.EvaluationBatches.Add(batch);
            await db.SaveChangesAsync();
            batchId = batch.BatchId;

            var evalSvc = new EvaluationService(db);
            await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Rows = new List<EvaluationScoreInputRowViewModel>
                {
                    new() { SupplierId = s01Id, Scores = new Dictionary<int, decimal?> { { c01.CriteriaId, 145_000m }, { c02.CriteriaId, 9.2m }, { c03.CriteriaId, 3m }, { c05.CriteriaId, 8.8m } } },
                    new() { SupplierId = s02Id, Scores = new Dictionary<int, decimal?> { { c01.CriteriaId, 152_000m }, { c02.CriteriaId, 9.5m }, { c03.CriteriaId, 4m }, { c05.CriteriaId, 9.2m } } },
                    new() { SupplierId = s03Id, Scores = new Dictionary<int, decimal?> { { c01.CriteriaId, 138_000m }, { c02.CriteriaId, 8.0m }, { c03.CriteriaId, 5m }, { c05.CriteriaId, 8.0m } } },
                    new() { SupplierId = s04Id, Scores = new Dictionary<int, decimal?> { { c01.CriteriaId, 160_000m }, { c02.CriteriaId, 8.5m }, { c03.CriteriaId, 6m }, { c05.CriteriaId, 7.5m } } }
                }
            }, staffId);

            var ahpSvc = new AHPService(db, new AHPCalculationService());
            await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = new List<AHPComparisonInputItemViewModel>
                {
                    new() { CriteriaRowId = c01.CriteriaId, CriteriaColId = c02.CriteriaId, ScaleCode = "1/2" },
                    new() { CriteriaRowId = c01.CriteriaId, CriteriaColId = c03.CriteriaId, ScaleCode = "3" },
                    new() { CriteriaRowId = c01.CriteriaId, CriteriaColId = c05.CriteriaId, ScaleCode = "4" },
                    new() { CriteriaRowId = c02.CriteriaId, CriteriaColId = c03.CriteriaId, ScaleCode = "4" },
                    new() { CriteriaRowId = c02.CriteriaId, CriteriaColId = c05.CriteriaId, ScaleCode = "5" },
                    new() { CriteriaRowId = c03.CriteriaId, CriteriaColId = c05.CriteriaId, ScaleCode = "2" }
                }
            }, managerId);
            await ahpSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));

            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));

            var decisionSvc = new DecisionResultService(db, topsisSvc, NullLogger<DecisionResultService>.Instance);
            await decisionSvc.ApproveAsync(batchId, s01Id, managerId, "Approved Rank #1 DEMO-S01", await GetFreshRowVersionAsync(batchId));
        }

        await using (var db = CreateSqlContext())
        {
            var supplierSvc = new SupplierService(db, new SupplierRiskScoringService());
            var baselineScorecard = await supplierSvc.GetScorecardAsync(s02Id);
            baselineScorecard.Should().NotBeNull();
            var baselineRisk = baselineScorecard!.RiskScore;
            baselineRisk.Should().Be(21);

            var baselineS03Risk = (await supplierSvc.GetScorecardAsync(s03Id))!.RiskScore;

            var reviewSvc = new PostContractReviewService(db);

            // 1. Non-awarded DEMO-S02 cannot be confirmed by PurchasingStaff or without authorized split justification, and KPI recording fails
            var actUnauthSplit = () => reviewSvc.ConfirmContractDeliveryAsync(batchId, new ContractAwardDeliveryInputModel
            {
                SupplierId = s02Id,
                ContractReference = "PO-UNAUTH-01",
                DeliveryPeriod = "2026-Q1",
                EvidenceSource = "Unauthorized Claim",
                AwardedQuantity = 10m,
                IsAuthorizedSplitAward = true,
                SplitAwardJustification = "Attempt by staff"
            }, staffId);
            await actUnauthSplit.Should().ThrowAsync<BusinessRuleException>();

            var actNonAwarded = () => reviewSvc.RecordReviewAsync(batchId, new PostContractReviewInputModel
            {
                DeliveryId = 999999,
                SupplierId = s02Id,
                ReviewPeriod = "2026-Q1",
                EvidenceReference = "POD-FAKE",
                ClientRequestId = "REQ-FAKE-S02",
                OnTimeDeliveryRate = 40m,
                QualityAcceptanceRate = 40m,
                PriceComplianceRate = 40m,
                ServiceResponsivenessScore = 4m,
                ReviewNotes = "Attempt KPI on non-awarded supplier"
            }, managerId);

            await actNonAwarded.Should().ThrowAsync<BusinessRuleException>(
                "non-awarded supplier DEMO-S02 must be rejected from post-contract KPI recording");

            var afterScorecard = await supplierSvc.GetScorecardAsync(s02Id);
            afterScorecard!.RiskScore.Should().Be(baselineRisk, "rejected KPI must not raise supplier risk from 21 to 36");

            // 2. Confirm primary winner DEMO-S01 delivery -> audit logged -> concurrent same-request/period KPI counted ONCE
            var delivery = await reviewSvc.ConfirmContractDeliveryAsync(batchId, new ContractAwardDeliveryInputModel
            {
                SupplierId = s01Id,
                ContractReference = "PO-DEMO-B01-01",
                DeliveryPeriod = "2026-Q1",
                EvidenceSource = "ERP GRN #2026-01",
                AwardedQuantity = 100m
            }, staffId);

            (await db.AuditLogs.CountAsync(l => l.ActionType == AuditActions.ConfirmContractDelivery && l.TargetId == delivery.DeliveryId)).Should().Be(1);

            var sharedReqId = "REQ-CONC-" + Guid.NewGuid().ToString("N")[..8];
            var kpiTask1 = Task.Run(async () =>
            {
                await using var db1 = CreateSqlContext();
                var svc1 = new PostContractReviewService(db1);
                return await svc1.RecordReviewAsync(batchId, new PostContractReviewInputModel
                {
                    DeliveryId = delivery.DeliveryId,
                    SupplierId = s01Id,
                    ReviewPeriod = "2026-Q1",
                    EvidenceReference = "GRN-Q1-A",
                    ClientRequestId = sharedReqId,
                    OnTimeDeliveryRate = 95m,
                    QualityAcceptanceRate = 98m,
                    PriceComplianceRate = 100m,
                    ServiceResponsivenessScore = 9.0m
                }, managerId);
            });
            var kpiTask2 = Task.Run(async () =>
            {
                await using var db2 = CreateSqlContext();
                var svc2 = new PostContractReviewService(db2);
                return await svc2.RecordReviewAsync(batchId, new PostContractReviewInputModel
                {
                    DeliveryId = delivery.DeliveryId,
                    SupplierId = s01Id,
                    ReviewPeriod = "2026-Q1",
                    EvidenceReference = "GRN-Q1-A",
                    ClientRequestId = sharedReqId,
                    OnTimeDeliveryRate = 95m,
                    QualityAcceptanceRate = 98m,
                    PriceComplianceRate = 100m,
                    ServiceResponsivenessScore = 9.0m
                }, managerId);
            });

            var concReviews = await Task.WhenAll(kpiTask1, kpiTask2);
            concReviews.Select(r => r.ReviewId).Distinct().Should().ContainSingle("concurrent duplicate submit must idempotently resolve to a single review");
            (await db.PostContractReviews.CountAsync(r => r.DeliveryId == delivery.DeliveryId && r.ReviewPeriod == "2026-Q1")).Should().Be(1);

            // Duplicate period with DIFFERENT ClientRequestId must be rejected
            var actDupPeriod = () => reviewSvc.RecordReviewAsync(batchId, new PostContractReviewInputModel
            {
                DeliveryId = delivery.DeliveryId,
                SupplierId = s01Id,
                ReviewPeriod = "2026-Q1",
                EvidenceReference = "GRN-Q1-DUP",
                ClientRequestId = "REQ-DIFF-DUP",
                OnTimeDeliveryRate = 50m,
                QualityAcceptanceRate = 50m,
                PriceComplianceRate = 50m,
                ServiceResponsivenessScore = 5.0m
            }, managerId);
            await actDupPeriod.Should().ThrowAsync<BusinessRuleException>();

            // 3. Different valid period on same confirmed delivery succeeds
            var q2Review = await reviewSvc.RecordReviewAsync(batchId, new PostContractReviewInputModel
            {
                DeliveryId = delivery.DeliveryId,
                SupplierId = s01Id,
                ReviewPeriod = "2026-Q2",
                EvidenceReference = "GRN-Q2-VALID",
                ClientRequestId = "REQ-Q2-" + Guid.NewGuid().ToString("N")[..8],
                OnTimeDeliveryRate = 99m,
                QualityAcceptanceRate = 99m,
                PriceComplianceRate = 100m,
                ServiceResponsivenessScore = 9.5m
            }, managerId);
            q2Review.IsVerified.Should().BeTrue();
            (await db.PostContractReviews.CountAsync(r => r.DeliveryId == delivery.DeliveryId)).Should().Be(2);

            // 4. Legacy unverified row (IsVerified = 0, DeliveryID = NULL) stays visible for audit but MUST NOT alter RiskScore
            await db.Database.ExecuteSqlInterpolatedAsync($@"
INSERT INTO dbo.PostContractReviews
(BatchID, SupplierID, DeliveryID, ReviewedBy, ReviewPeriod, EvidenceReference, ClientRequestId, IsVerified, OnTimeDeliveryRate, QualityAcceptanceRate, PriceComplianceRate, ServiceResponsivenessScore, OverallKpiScore, ReviewNotes)
VALUES
({batchId}, {s03Id}, NULL, {managerId}, N'LEGACY-TEST', N'LEGACY-99', N'LEGACY-REQ-99', 0, 10.00, 10.00, 10.00, 1.00, 10.00, N'Unverified legacy row');");

            var s03CardAfterLegacy = await supplierSvc.GetScorecardAsync(s03Id);
            s03CardAfterLegacy!.UnverifiedPostContractReviewCount.Should().Be(1);
            s03CardAfterLegacy.PostContractReviewCount.Should().Be(0);
            s03CardAfterLegacy.RiskScore.Should().Be(baselineS03Risk, "unverified legacy KPI row must be isolated from RiskScore");
            s03CardAfterLegacy.PostContractReviews.Should().ContainSingle(r => !r.IsVerified && r.VerificationBadge.Contains("Excluded from Risk"));

            // 5. Manager authorized split-award delivery IS allowed with quantity + justification
            var splitDelivery = await reviewSvc.ConfirmContractDeliveryAsync(batchId, new ContractAwardDeliveryInputModel
            {
                SupplierId = s04Id,
                ContractReference = "PO-SPLIT-B01-02",
                DeliveryPeriod = "2026-Q1",
                EvidenceSource = "Executive Split Addendum #02",
                AwardedQuantity = 40m,
                IsAuthorizedSplitAward = true,
                SplitAwardJustification = "Approved 40% dual-source resilience split due to peak seasonal capacity constraint."
            }, managerId);
            splitDelivery.IsAuthorizedSplitAward.Should().BeTrue();
        }
    }

    private sealed class TestReportEnv : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "SupplierSelectionDSS";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Production";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    [Trait("Category", "Integration")]
    public async Task SqlServer_F01_ConcurrentApproveAndDoubleSubmit_OnlyOneDecisionCommits_And_AuditSnapshotAreTransactional()
    {
        int batchId, manager1Id, manager2Id, s1Id, s2Id, c1Id, c2Id;
        await using (var db = CreateSqlContext())
        {
            var m1 = new User { Username = "conc_mgr_1", PasswordHash = "hash", FullName = "Conc Manager 1", Role = UserRole.Manager, Status = EntityStatus.Active };
            var m2 = new User { Username = "conc_mgr_2", PasswordHash = "hash", FullName = "Conc Manager 2", Role = UserRole.Manager, Status = EntityStatus.Active };
            db.Users.AddRange(m1, m2);
            var grp = new ProductGroup { GroupCode = "CONC-PG", GroupName = "Conc Group", Status = EntityStatus.Active };
            db.ProductGroups.Add(grp);
            var s1 = new Supplier { SupplierCode = "CONC-S1", SupplierName = "Conc Supplier 1", Status = EntityStatus.Active };
            var s2 = new Supplier { SupplierCode = "CONC-S2", SupplierName = "Conc Supplier 2", Status = EntityStatus.Active };
            db.Suppliers.AddRange(s1, s2);
            var c1 = new Criterion { CriteriaCode = "CONC-C1", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
            var c2 = new Criterion { CriteriaCode = "CONC-C2", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Score", Status = EntityStatus.Active };
            db.Criteria.AddRange(c1, c2);
            await db.SaveChangesAsync();

            manager1Id = m1.UserId;
            manager2Id = m2.UserId;
            s1Id = s1.SupplierId;
            s2Id = s2.SupplierId;
            c1Id = c1.CriteriaId;
            c2Id = c2.CriteriaId;

            var batch = new EvaluationBatch
            {
                BatchCode = "CONC-B01",
                BatchName = "Concurrent Approval Batch",
                GroupId = grp.GroupId,
                Status = BatchStatus.Evaluating,
                CreatedBy = manager1Id,
                CreatedAt = DateTime.UtcNow
            };
            batch.Suppliers.Add(s1);
            batch.Suppliers.Add(s2);
            batch.Criteria.Add(c1);
            batch.Criteria.Add(c2);
            db.EvaluationBatches.Add(batch);
            await db.SaveChangesAsync();
            batchId = batch.BatchId;

            var evalSvc = new EvaluationService(db);
            await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Rows = new List<EvaluationScoreInputRowViewModel>
                {
                    new() { SupplierId = s1Id, Scores = new Dictionary<int, decimal?> { { c1Id, 100m }, { c2Id, 9.5m } } },
                    new() { SupplierId = s2Id, Scores = new Dictionary<int, decimal?> { { c1Id, 130m }, { c2Id, 8.0m } } }
                }
            }, manager1Id);

            var ahpSvc = new AHPService(db, new AHPCalculationService());
            await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = new List<AHPComparisonInputItemViewModel>
                {
                    new() { CriteriaRowId = c1Id, CriteriaColId = c2Id, ScaleCode = "3" }
                }
            }, manager1Id);
            await ahpSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));

            var topsisCalc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));
        }

        var sharedRv = await GetFreshRowVersionAsync(batchId);
        var t1 = Task.Run<Exception?>(async () =>
        {
            try
            {
                await using var db1 = CreateSqlContext();
                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db1, tc, new SensitivityAnalysisService(tc));
                var ds = new DecisionResultService(db1, ts, NullLogger<DecisionResultService>.Instance);
                await ds.ApproveAsync(batchId, s1Id, manager1Id, "Session 1 approves", sharedRv);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        });
        var t2 = Task.Run<Exception?>(async () =>
        {
            try
            {
                await using var db2 = CreateSqlContext();
                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db2, tc, new SensitivityAnalysisService(tc));
                var ds = new DecisionResultService(db2, ts, NullLogger<DecisionResultService>.Instance);
                await ds.ApproveAsync(batchId, s1Id, manager2Id, "Session 2 approves", sharedRv);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        });

        var outcomes = await Task.WhenAll(t1, t2);
        outcomes.Count(o => o == null).Should().Be(1, "exactly one concurrent approval session must commit");
        outcomes.Count(o => o is BusinessRuleException).Should().Be(1, "the second concurrent session must fail with BusinessRuleException");

        // Double-submit retry must also be rejected
        await using (var db = CreateSqlContext())
        {
            var tc = new TOPSISCalculationService();
            var ts = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
            var ds = new DecisionResultService(db, ts, NullLogger<DecisionResultService>.Instance);
            var freshRv = await GetFreshRowVersionAsync(batchId);
            var actDoubleSubmit = () => ds.ApproveAsync(batchId, s1Id, manager1Id, "Double submit", freshRv);
            await actDoubleSubmit.Should().ThrowAsync<BusinessRuleException>();

            var approvals = await db.Approvals.Where(a => a.BatchId == batchId).ToListAsync();
            approvals.Should().ContainSingle();
            var singleApproval = approvals[0];

            var snapshots = await db.BatchRoundSnapshots.Where(s => s.BatchId == batchId && s.SnapshotType == "FinalApproval").ToListAsync();
            snapshots.Should().ContainSingle();
            var payload = JsonSerializer.Deserialize<BatchSnapshotPayload>(snapshots[0].SnapshotData);
            payload.Should().NotBeNull();
            payload!.SchemaVersion.Should().Be(BatchSnapshotPayload.CurrentSchemaVersion);
            payload.ApprovalId.Should().Be(singleApproval.ApprovalId);
            payload.ActorUsername.Should().NotBeNullOrWhiteSpace();
            payload.ActorRole.Should().Be(UserRole.Manager);
            payload.DecidedAtUtc.Should().NotBeNull();

            var logs = await db.AuditLogs
                .Where(l => l.TargetTable == "Approvals" && l.TargetId == singleApproval.ApprovalId && l.ActionType == AuditActions.Approve)
                .ToListAsync();
            logs.Should().ContainSingle();
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    [Trait("Category", "Integration")]
    public async Task SqlServer_F01_CommitteeAndBallotRace_DraftVsSubmitVsNoOp_SingleGroupSwitch_And_ScoreEdit()
    {
        int batchId, adminId, exp1Id, exp2Id, exp3Id, managerId, s1Id, s2Id, c1Id, c2Id, c3Id;
        await using (var db = CreateSqlContext())
        {
            var admin = new User { Username = "grp_admin", PasswordHash = "hash", FullName = "Grp Admin", Role = UserRole.Administrator, Status = EntityStatus.Active };
            var exp1 = new User { Username = "grp_exp1", PasswordHash = "hash", FullName = "Expert 1", Role = UserRole.Expert, Status = EntityStatus.Active };
            var exp2 = new User { Username = "grp_exp2", PasswordHash = "hash", FullName = "Expert 2", Role = UserRole.Expert, Status = EntityStatus.Active };
            var exp3 = new User { Username = "grp_exp3", PasswordHash = "hash", FullName = "Expert 3", Role = UserRole.Expert, Status = EntityStatus.Active };
            var mgr = new User { Username = "grp_mgr", PasswordHash = "hash", FullName = "Grp Manager", Role = UserRole.Manager, Status = EntityStatus.Active };
            db.Users.AddRange(admin, exp1, exp2, exp3, mgr);
            var pg = new ProductGroup { GroupCode = "GRP-RACE", GroupName = "Race PG", Status = EntityStatus.Active };
            db.ProductGroups.Add(pg);
            var s1 = new Supplier { SupplierCode = "RACE-S1", SupplierName = "Race S1", Status = EntityStatus.Active };
            var s2 = new Supplier { SupplierCode = "RACE-S2", SupplierName = "Race S2", Status = EntityStatus.Active };
            db.Suppliers.AddRange(s1, s2);
            var c1 = new Criterion { CriteriaCode = "RC1", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
            var c2 = new Criterion { CriteriaCode = "RC2", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Score", Status = EntityStatus.Active };
            var c3 = new Criterion { CriteriaCode = "RC3", CriteriaName = "Lead", CriteriaType = CriteriaType.Cost, Unit = "Days", Status = EntityStatus.Active };
            db.Criteria.AddRange(c1, c2, c3);
            await db.SaveChangesAsync();

            adminId = admin.UserId;
            exp1Id = exp1.UserId;
            exp2Id = exp2.UserId;
            exp3Id = exp3.UserId;
            managerId = mgr.UserId;
            s1Id = s1.SupplierId;
            s2Id = s2.SupplierId;
            c1Id = c1.CriteriaId;
            c2Id = c2.CriteriaId;
            c3Id = c3.CriteriaId;

            var batch = new EvaluationBatch
            {
                BatchCode = "RACE-B01",
                BatchName = "Group Race & Switch",
                GroupId = pg.GroupId,
                Status = BatchStatus.Evaluating,
                CreatedBy = adminId,
                CreatedAt = DateTime.UtcNow
            };
            batch.Suppliers.Add(s1);
            batch.Suppliers.Add(s2);
            batch.Criteria.Add(c1);
            batch.Criteria.Add(c2);
            batch.Criteria.Add(c3);
            db.EvaluationBatches.Add(batch);
            await db.SaveChangesAsync();
            batchId = batch.BatchId;

            var evalSvc = new EvaluationService(db);
            await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Rows = new List<EvaluationScoreInputRowViewModel>
                {
                    new() { SupplierId = s1Id, Scores = new Dictionary<int, decimal?> { { c1Id, 100m }, { c2Id, 9m }, { c3Id, 3m } } },
                    new() { SupplierId = s2Id, Scores = new Dictionary<int, decimal?> { { c1Id, 120m }, { c2Id, 8m }, { c3Id, 5m } } }
                }
            }, adminId);
        }

        List<AHPComparisonInputItemViewModel> MakeBallot(string scale12) => new()
        {
            new() { CriteriaRowId = c1Id, CriteriaColId = c2Id, ScaleCode = scale12 },
            new() { CriteriaRowId = c1Id, CriteriaColId = c3Id, ScaleCode = scale12 },
            new() { CriteriaRowId = c2Id, CriteriaColId = c3Id, ScaleCode = "1" }
        };

        await using (var db = CreateSqlContext())
        {
            var ahpSvc = new AHPService(db, new AHPCalculationService());
            var groupSvc = new GroupAHPService(db, new AHPCalculationService());
            var tc = new TOPSISCalculationService();
            var topsisSvc = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
            var readinessSvc = new BatchWorkflowReadinessService(db);

            // 1. Setup 2-member committee & aggregate -> TOPSIS
            await groupSvc.SaveCommitteeAsync(batchId, new[]
            {
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = exp1Id, ExpertWeight = 1m },
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = exp2Id, ExpertWeight = 1m }
            }, await GetFreshRowVersionAsync(batchId));

            // Single AHP must be blocked while committee assignments exist
            var rvSingleSaveBlocked = await GetFreshRowVersionAsync(batchId);
            var singleSaveAct = () => ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = rvSingleSaveBlocked,
                Comparisons = MakeBallot("3")
            }, adminId);
            await singleSaveAct.Should().ThrowAsync<BusinessRuleException>()
                .WithMessage("*Group AHP*");

            await groupSvc.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = MakeBallot("3")
            }, exp1Id, submitFinal: true);

            await groupSvc.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = MakeBallot("1")
            }, exp2Id, submitFinal: true);

            await groupSvc.AggregateConsensusAsync(batchId, adminId, await GetFreshRowVersionAsync(batchId));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));

            // Single AHP Calculate must also be blocked while committee is active
            var rvSingleBlocked = await GetFreshRowVersionAsync(batchId);
            var singleCalcAct = () => ahpSvc.CalculateAsync(batchId, rvSingleBlocked);
            await singleCalcAct.Should().ThrowAsync<BusinessRuleException>()
                .WithMessage("*Group AHP*");

            // 2. Identical committee & ballot saves MUST be no-ops preserving RowVersion & TOPSIS
            var rvBeforeNoOp = await GetFreshRowVersionAsync(batchId);
            await groupSvc.SaveCommitteeAsync(batchId, new[]
            {
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = exp1Id, ExpertWeight = 1m },
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = exp2Id, ExpertWeight = 1m }
            }, rvBeforeNoOp);
            (await GetFreshRowVersionAsync(batchId)).Should().Be(rvBeforeNoOp);

            await groupSvc.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = rvBeforeNoOp,
                Comparisons = MakeBallot("3")
            }, exp1Id, submitFinal: true);
            (await GetFreshRowVersionAsync(batchId)).Should().Be(rvBeforeNoOp);
            (await readinessSvc.GetReadinessAsync(batchId))!.IsTopsisComplete.Should().BeTrue();

            // 3. Adding 3rd member MUST invalidate consensus & TOPSIS
            await groupSvc.SaveCommitteeAsync(batchId, new[]
            {
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = exp1Id, ExpertWeight = 1m },
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = exp2Id, ExpertWeight = 1m },
                new GroupAHPCommitteeMemberInput { Selected = true, UserId = exp3Id, ExpertWeight = 1m }
            }, await GetFreshRowVersionAsync(batchId));
            (await readinessSvc.GetReadinessAsync(batchId))!.IsTopsisComplete.Should().BeFalse();

            // Aggregate with 2 submitted + 1 Assigned, run TOPSIS
            await groupSvc.AggregateConsensusAsync(batchId, adminId, await GetFreshRowVersionAsync(batchId));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));
            (await readinessSvc.GetReadinessAsync(batchId))!.IsTopsisComplete.Should().BeTrue();

            // 4. Draft save for 3rd member (Assigned -> Draft) leaves consensus from 1&2 valid until submitted; submitting it invalidates consensus + TOPSIS!
            await groupSvc.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = MakeBallot("2")
            }, exp3Id, submitFinal: false);
            (await readinessSvc.GetReadinessAsync(batchId))!.IsTopsisComplete.Should().BeTrue();

            var rvBeforeBallotRace = await GetFreshRowVersionAsync(batchId);
            await groupSvc.SaveExpertComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = rvBeforeBallotRace,
                Comparisons = MakeBallot("2")
            }, exp3Id, submitFinal: true);
            (await readinessSvc.GetReadinessAsync(batchId))!.IsTopsisComplete.Should().BeFalse();

            // Approval using pre-ballot RowVersion MUST fail
            var ds = new DecisionResultService(db, topsisSvc, NullLogger<DecisionResultService>.Instance);
            var raceApproveAct = () => ds.ApproveAsync(batchId, s1Id, managerId, "Stale race approval", rvBeforeBallotRace);
            await raceApproveAct.Should().ThrowAsync<BusinessRuleException>();

            // 5. Switch Group -> Single by clearing committee -> unlocks Single AHP
            await groupSvc.SaveCommitteeAsync(batchId, Array.Empty<GroupAHPCommitteeMemberInput>(), await GetFreshRowVersionAsync(batchId));
            (await db.AhpevaluatorAssignments.CountAsync(a => a.BatchId == batchId)).Should().Be(0);

            await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Comparisons = MakeBallot("3")
            }, adminId);
            await ahpSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));
            await topsisSvc.CalculateAsync(batchId, await GetFreshRowVersionAsync(batchId));
            (await readinessSvc.GetReadinessAsync(batchId))!.IsTopsisComplete.Should().BeTrue();

            // 6. Score edit invalidates TOPSIS while keeping IsAhpReady == true
            var evalSvc = new EvaluationService(db);
            await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
            {
                BatchId = batchId,
                RowVersion = await GetFreshRowVersionAsync(batchId),
                Rows = new List<EvaluationScoreInputRowViewModel>
                {
                    new() { SupplierId = s1Id, Scores = new Dictionary<int, decimal?> { { c1Id, 95m }, { c2Id, 9m }, { c3Id, 3m } } },
                    new() { SupplierId = s2Id, Scores = new Dictionary<int, decimal?> { { c1Id, 120m }, { c2Id, 8m }, { c3Id, 5m } } }
                }
            }, adminId);

            var afterScoreEdit = await readinessSvc.GetReadinessAsync(batchId);
            afterScoreEdit!.IsAhpReady.Should().BeTrue("changing evaluation scores must preserve valid AHP weights");
            afterScoreEdit.IsTopsisComplete.Should().BeFalse("changing evaluation scores must invalidate TOPSIS");
        }
    }

    [SqlServerFact]
    [Trait("Category", "SqlServer")]
    [Trait("Category", "Integration")]
    public async Task SqlServer_F06_MissingRowVersionPost_HistoricalImmutableReports_CorruptSnapshot_MissingApproval_And_Rollback()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dss-f06-sql-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(Path.Combine(tempDir, "wwwroot", "images"));

        try
        {
            int batchId, missingAppBatchId, rollbackBatchId;
            int mgrId, s1Id, s2Id, c1Id, c2Id;

            async Task<(int BatchId, int S1Id, int S2Id, int C1Id, int C2Id)> SeedReadyBatch(ApplicationDbContext db, string code, int actorId, int groupId)
            {
                var sa = new Supplier { SupplierCode = $"{code}-S1", SupplierName = $"{code} Original Winner", Status = EntityStatus.Active };
                var sb = new Supplier { SupplierCode = $"{code}-S2", SupplierName = $"{code} Runner Up", Status = EntityStatus.Active };
                var ca = new Criterion { CriteriaCode = $"{code}-C1", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Unit = "VND", Status = EntityStatus.Active };
                var cb = new Criterion { CriteriaCode = $"{code}-C2", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Score", Status = EntityStatus.Active };
                db.Suppliers.AddRange(sa, sb);
                db.Criteria.AddRange(ca, cb);
                await db.SaveChangesAsync();

                var b = new EvaluationBatch
                {
                    BatchCode = code,
                    BatchName = $"Batch {code}",
                    GroupId = groupId,
                    Status = BatchStatus.Evaluating,
                    CreatedBy = actorId,
                    CreatedAt = DateTime.UtcNow
                };
                b.Suppliers.Add(sa);
                b.Suppliers.Add(sb);
                b.Criteria.Add(ca);
                b.Criteria.Add(cb);
                db.EvaluationBatches.Add(b);
                await db.SaveChangesAsync();

                var evalSvc = new EvaluationService(db);
                await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
                {
                    BatchId = b.BatchId,
                    RowVersion = await GetFreshRowVersionAsync(b.BatchId),
                    Rows = new List<EvaluationScoreInputRowViewModel>
                    {
                        new() { SupplierId = sa.SupplierId, Scores = new Dictionary<int, decimal?> { { ca.CriteriaId, 100m }, { cb.CriteriaId, 9.5m } } },
                        new() { SupplierId = sb.SupplierId, Scores = new Dictionary<int, decimal?> { { ca.CriteriaId, 140m }, { cb.CriteriaId, 7.5m } } }
                    }
                }, actorId);

                var ahpSvc = new AHPService(db, new AHPCalculationService());
                await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
                {
                    BatchId = b.BatchId,
                    RowVersion = await GetFreshRowVersionAsync(b.BatchId),
                    Comparisons = new List<AHPComparisonInputItemViewModel>
                    {
                        new() { CriteriaRowId = ca.CriteriaId, CriteriaColId = cb.CriteriaId, ScaleCode = "3" }
                    }
                }, actorId);
                await ahpSvc.CalculateAsync(b.BatchId, await GetFreshRowVersionAsync(b.BatchId));

                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
                await ts.CalculateAsync(b.BatchId, await GetFreshRowVersionAsync(b.BatchId));

                return (b.BatchId, sa.SupplierId, sb.SupplierId, ca.CriteriaId, cb.CriteriaId);
            }

            await using (var db = CreateSqlContext())
            {
                var mgr = new User { Username = "f06_mgr", PasswordHash = "hash", FullName = "F06 Manager", Role = UserRole.Manager, Status = EntityStatus.Active };
                var pg = new ProductGroup { GroupCode = "F06-PG", GroupName = "F06 Group", Status = EntityStatus.Active };
                db.Users.Add(mgr);
                db.ProductGroups.Add(pg);
                await db.SaveChangesAsync();
                mgrId = mgr.UserId;

                (batchId, s1Id, s2Id, c1Id, c2Id) = await SeedReadyBatch(db, "F06A", mgrId, pg.GroupId);
                (missingAppBatchId, _, _, _, _) = await SeedReadyBatch(db, "F06B", mgrId, pg.GroupId);
                (rollbackBatchId, _, _, _, _) = await SeedReadyBatch(db, "F06C", mgrId, pg.GroupId);
            }

            // 1. Missing RowVersion on Controller POST must be blocked before mutating state
            await using (var db = CreateSqlContext())
            {
                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
                var ds = new DecisionResultService(db, ts, NullLogger<DecisionResultService>.Instance);
                var auditSvc = new AuditLogService(db);
                var controller = new DecisionResultController(ds, auditSvc, NullLogger<DecisionResultController>.Instance);

                var identity = new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, mgrId.ToString()),
                    new Claim(ClaimTypes.Name, "f06_mgr"),
                    new Claim(ClaimTypes.Role, UserRole.Manager)
                }, "Test");
                var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
                controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
                controller.TempData = new TempDataDictionary(httpContext, Mock.Of<ITempDataProvider>());

                var resMissingApprove = await controller.Approve(batchId, s1Id, "No RV", null) as RedirectToActionResult;
                resMissingApprove.Should().NotBeNull();
                controller.TempData["ErrorMessage"]?.ToString().Should().Contain("RowVersion");

                var resBlankReject = await controller.Reject(batchId, "No RV", "   ") as RedirectToActionResult;
                resBlankReject.Should().NotBeNull();
                controller.TempData["ErrorMessage"]?.ToString().Should().Contain("RowVersion");

                var resBlankReeval = await controller.Reevaluate(batchId, "No RV", "") as RedirectToActionResult;
                resBlankReeval.Should().NotBeNull();
                controller.TempData["ErrorMessage"]?.ToString().Should().Contain("RowVersion");

                (await db.Approvals.CountAsync(a => a.BatchId == batchId)).Should().Be(0);
                (await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batchId)).Status.Should().Be(BatchStatus.Evaluating);
            }

            // 2. Approve cleanly -> rename SupplierName in DB -> verify frozen DecisionResult & PDF/Excel reports retain historical name
            await using (var db = CreateSqlContext())
            {
                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
                var ds = new DecisionResultService(db, ts, NullLogger<DecisionResultService>.Instance);
                await ds.ApproveAsync(batchId, s1Id, mgrId, "Approved official winner", await GetFreshRowVersionAsync(batchId));

                var sup = await db.Suppliers.FirstAsync(s => s.SupplierId == s1Id);
                sup.SupplierName = "MUTATED SUPPLIER NAME AFTER COMPLETION";
                await db.SaveChangesAsync();

                var decVm = await ds.GetResultAsync(batchId);
                decVm!.IsFrozenFromSnapshot.Should().BeTrue();
                decVm.NeedsReconciliation.Should().BeFalse();
                decVm.SelectedSupplierName.Should().Be("F06A Original Winner");

                var reportSvc = new ReportService(
                    db,
                    new TestReportEnv { ContentRootPath = tempDir, WebRootPath = Path.Combine(tempDir, "wwwroot") },
                    new AuditLogService(db),
                    new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Directory"] = tempDir }).Build(),
                    NullLogger<ReportService>.Instance,
                    ts);

                var ws = await reportSvc.GetWorkspaceAsync(batchId);
                ws!.CanGenerate.Should().BeTrue();
                ws.NeedsReconciliation.Should().BeFalse();

                var pdf = await reportSvc.GeneratePdfAsync(batchId, mgrId);
                var pdfBytes = await File.ReadAllBytesAsync(pdf.AbsolutePath);
                pdfBytes.Length.Should().BeGreaterThan(1000);
                Encoding.ASCII.GetString(pdfBytes, 0, 4).Should().Be("%PDF");

                var excel = await reportSvc.GenerateExcelAsync(batchId, mgrId);
                using var wb = new XLWorkbook(excel.AbsolutePath);
                var allWorkbookText = string.Join(" | ", wb.Worksheets.SelectMany(w => w.CellsUsed()).Select(c => c.GetString()));
                allWorkbookText.Should().Contain("F06A Original Winner");
                allWorkbookText.Should().NotContain("MUTATED SUPPLIER NAME AFTER COMPLETION");
            }

            // 3. Corrupt Snapshot JSON -> Decision & Report mark NeedsReconciliation and block exports without live-table fallback
            await using (var db = CreateSqlContext())
            {
                var snap = await db.BatchRoundSnapshots.FirstAsync(s => s.BatchId == batchId && s.SnapshotType == "FinalApproval");
                snap.SnapshotData = "{corrupted-json-payload";
                await db.SaveChangesAsync();

                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
                var ds = new DecisionResultService(db, ts, NullLogger<DecisionResultService>.Instance);
                var vm = await ds.GetResultAsync(batchId);
                vm!.NeedsReconciliation.Should().BeTrue();
                vm.IsFrozenFromSnapshot.Should().BeFalse();
                vm.Ranking.Should().BeEmpty();

                var reportSvc = new ReportService(
                    db,
                    new TestReportEnv { ContentRootPath = tempDir, WebRootPath = Path.Combine(tempDir, "wwwroot") },
                    new AuditLogService(db),
                    new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Directory"] = tempDir }).Build(),
                    NullLogger<ReportService>.Instance,
                    ts);

                var ws = await reportSvc.GetWorkspaceAsync(batchId);
                ws!.CanGenerate.Should().BeFalse();
                ws.NeedsReconciliation.Should().BeTrue();

                var actPdf = () => reportSvc.GeneratePdfAsync(batchId, mgrId);
                var actXlsx = () => reportSvc.GenerateExcelAsync(batchId, mgrId);
                await actPdf.Should().ThrowAsync<BusinessRuleException>();
                await actXlsx.Should().ThrowAsync<BusinessRuleException>();
            }

            // 4. Missing Approval record on Completed batch (via SQL delete) -> blocked with NeedsReconciliation
            await using (var db = CreateSqlContext())
            {
                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
                var ds = new DecisionResultService(db, ts, NullLogger<DecisionResultService>.Instance);
                var s1b = await db.EvaluationBatches.Where(b => b.BatchId == missingAppBatchId).SelectMany(b => b.Suppliers).FirstAsync();
                await ds.ApproveAsync(missingAppBatchId, s1b.SupplierId, mgrId, "Approved then approval missing", await GetFreshRowVersionAsync(missingAppBatchId));

                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.Approvals WHERE BatchID = {missingAppBatchId};");

                var vm = await ds.GetResultAsync(missingAppBatchId);
                vm!.NeedsReconciliation.Should().BeTrue();
                vm.Ranking.Should().BeEmpty();

                var reportSvc = new ReportService(
                    db,
                    new TestReportEnv { ContentRootPath = tempDir, WebRootPath = Path.Combine(tempDir, "wwwroot") },
                    new AuditLogService(db),
                    new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reports:Directory"] = tempDir }).Build(),
                    NullLogger<ReportService>.Instance,
                    ts);
                var actPdf = () => reportSvc.GeneratePdfAsync(missingAppBatchId, mgrId);
                await actPdf.Should().ThrowAsync<BusinessRuleException>();
            }

            // 5. Simulated failure during AuditLog write inside ApproveAsync -> full SQL transaction rollback (Status stays Evaluating, 0 Approval/Snapshot/AuditLog)
            await using (var conn = new SqlConnection(_testConnString))
            {
                await conn.OpenAsync();
                await using var createTrig = conn.CreateCommand();
                createTrig.CommandText = @"
CREATE OR ALTER TRIGGER dbo.TR_Test_AbortAuditLog
ON dbo.AuditLogs
AFTER INSERT
AS
BEGIN
    RAISERROR(N'Simulated audit persistence failure.', 16, 1);
END;";
                await createTrig.ExecuteNonQueryAsync();
            }

            try
            {
                await using var db = CreateSqlContext();
                var tc = new TOPSISCalculationService();
                var ts = new TOPSISService(db, tc, new SensitivityAnalysisService(tc));
                var ds = new DecisionResultService(db, ts, NullLogger<DecisionResultService>.Instance);
                var s1c = await db.EvaluationBatches.Where(b => b.BatchId == rollbackBatchId).SelectMany(b => b.Suppliers).FirstAsync();
                var rvRollback = await GetFreshRowVersionAsync(rollbackBatchId);
                var actRollback = () => ds.ApproveAsync(rollbackBatchId, s1c.SupplierId, mgrId, "Should roll back", rvRollback);
                await actRollback.Should().ThrowAsync<Exception>();
            }
            finally
            {
                await using var conn = new SqlConnection(_testConnString);
                await conn.OpenAsync();
                await using var dropTrig = conn.CreateCommand();
                dropTrig.CommandText = "DROP TRIGGER IF EXISTS dbo.TR_Test_AbortAuditLog;";
                await dropTrig.ExecuteNonQueryAsync();
            }

            await using (var db = CreateSqlContext())
            {
                var rolledBatch = await db.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == rollbackBatchId);
                rolledBatch.Status.Should().Be(BatchStatus.Evaluating);
                rolledBatch.CompletedAt.Should().BeNull();
                (await db.Approvals.CountAsync(a => a.BatchId == rollbackBatchId)).Should().Be(0);
                (await db.BatchRoundSnapshots.CountAsync(s => s.BatchId == rollbackBatchId)).Should().Be(0);
            }
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }
}
