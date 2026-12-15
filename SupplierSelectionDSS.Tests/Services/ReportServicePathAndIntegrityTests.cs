using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class ReportServicePathAndIntegrityTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _customReportsDir;
    private readonly string _dbName;

    public ReportServicePathAndIntegrityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "dss-f04-test-" + Guid.NewGuid().ToString("N")[..8]);
        _customReportsDir = Path.Combine(Path.GetTempPath(), "dss-f04-custom-reports-" + Guid.NewGuid().ToString("N")[..8]) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(Path.Combine(_tempRoot, "wwwroot", "images"));
        _dbName = "ReportF04Db_" + Guid.NewGuid().ToString("N");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true);
            if (Directory.Exists(_customReportsDir)) Directory.Delete(_customReportsDir, true);
        }
        catch
        {
            // Ignore temp cleanup lock
        }
    }

    private sealed class TestWebHostEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "SupplierSelectionDSS";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public string EnvironmentName { get; set; } = "Production";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(_dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        return new ApplicationDbContext(options);
    }

    private static async Task<(int BatchId, int ManagerId)> SeedCompletedBatchAsync(ApplicationDbContext db)
    {
        var manager = new User
        {
            UserId = 1,
            Username = "mgr",
            FullName = "Manager",
            PasswordHash = "hash",
            Role = UserRole.Manager,
            Status = EntityStatus.Active
        };
        var group = new ProductGroup { GroupId = 1, GroupCode = "PG1", GroupName = "Packaging", Status = EntityStatus.Active };
        var s1 = new Supplier { SupplierId = 10, SupplierCode = "S10", SupplierName = "Alpha", Status = EntityStatus.Active };
        var s2 = new Supplier { SupplierId = 20, SupplierCode = "S20", SupplierName = "Beta", Status = EntityStatus.Active };
        var c1 = new Criterion { CriteriaId = 100, CriteriaCode = "C01", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 200, CriteriaCode = "C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Pts", Status = EntityStatus.Active };

        var batch = new EvaluationBatch
        {
            BatchId = 500,
            BatchCode = "F04-B01",
            BatchName = "F04 Report Test",
            GroupId = 1,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 1, 0, 0, 0, 0, 0, 0, 1 }
        };
        batch.Suppliers.Add(s1);
        batch.Suppliers.Add(s2);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);

        db.Users.Add(manager);
        db.ProductGroups.Add(group);
        db.Suppliers.AddRange(s1, s2);
        db.Criteria.AddRange(c1, c2);
        db.EvaluationBatches.Add(batch);
        await db.SaveChangesAsync();

        var evalSvc = new EvaluationService(db);
        await evalSvc.SaveAsync(new EvaluationScoreInputViewModel
        {
            BatchId = 500,
            Rows = new List<EvaluationScoreInputRowViewModel>
            {
                new() { SupplierId = 10, Scores = new Dictionary<int, decimal?> { { 100, 100m }, { 200, 9m } } },
                new() { SupplierId = 20, Scores = new Dictionary<int, decimal?> { { 100, 120m }, { 200, 8m } } }
            }
        }, 1);

        var ahpSvc = new AHPService(db, new AHPCalculationService());
        await ahpSvc.SaveComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = 500,
            Comparisons = new List<AHPComparisonInputItemViewModel>
            {
                new() { CriteriaRowId = 100, CriteriaColId = 200, ScaleCode = "3" }
            }
        }, 1);
        await ahpSvc.CalculateAsync(500);

        var topsisCalc = new TOPSISCalculationService();
        var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
        await topsisSvc.CalculateAsync(500);

        var decisionSvc = new DecisionResultService(db, topsisSvc, NullLogger<DecisionResultService>.Instance);
        await decisionSvc.ApproveAsync(500, 10, 1, "Approved S10");

        return (500, 1);
    }

    private ReportService CreateReportService(ApplicationDbContext db, string? reportsDir)
    {
        var env = new TestWebHostEnvironment
        {
            ContentRootPath = _tempRoot,
            WebRootPath = Path.Combine(_tempRoot, "wwwroot")
        };
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Reports:Directory"] = reportsDir
            })
            .Build();
        var topsisCalc = new TOPSISCalculationService();
        var topsisSvc = new TOPSISService(db, topsisCalc, new SensitivityAnalysisService(topsisCalc));
        return new ReportService(db, env, new AuditLogService(db), cfg, NullLogger<ReportService>.Instance, topsisSvc);
    }

    [Fact]
    public async Task GenerateAndDownload_WithCustomReportsDirectory_ReturnsMatchingPdfAndExcelHashes()
    {
        int batchId, managerId;
        await using (var db = CreateContext())
        {
            (batchId, managerId) = await SeedCompletedBatchAsync(db);
        }

        int excelId, pdfId;
        byte[] excelWrittenHash, pdfWrittenHash;
        await using (var db = CreateContext())
        {
            var svc = CreateReportService(db, _customReportsDir);
            var excelGen = await svc.GenerateExcelAsync(batchId, managerId);
            var pdfGen = await svc.GeneratePdfAsync(batchId, managerId);

            excelId = excelGen.ReportId;
            pdfId = pdfGen.ReportId;

            excelWrittenHash = SHA256.HashData(await File.ReadAllBytesAsync(excelGen.AbsolutePath));
            pdfWrittenHash = SHA256.HashData(await File.ReadAllBytesAsync(pdfGen.AbsolutePath));
        }

        // Simulate restart with fresh DbContext and fresh ReportService reading the same custom directory
        await using (var db = CreateContext())
        {
            var svc = CreateReportService(db, _customReportsDir);
            var excelDownload = await svc.GetDownloadAsync(excelId);
            var pdfDownload = await svc.GetDownloadAsync(pdfId);

            excelDownload.Should().NotBeNull("custom Reports:Directory must be resolved identically on read and write");
            pdfDownload.Should().NotBeNull("custom Reports:Directory PDF must be downloadable");

            var excelReadHash = SHA256.HashData(await File.ReadAllBytesAsync(excelDownload!.FilePath));
            var pdfReadHash = SHA256.HashData(await File.ReadAllBytesAsync(pdfDownload!.FilePath));

            excelReadHash.Should().Equal(excelWrittenHash);
            pdfReadHash.Should().Equal(pdfWrittenHash);
        }
    }

    [Fact]
    public async Task GenerateAndDownload_WithDefaultDirectory_AndSameSecondDualGeneration_PreservesUniqueFilesAndHashes()
    {
        int batchId, managerId;
        await using (var db = CreateContext())
        {
            (batchId, managerId) = await SeedCompletedBatchAsync(db);
        }

        await using (var db = CreateContext())
        {
            var svc = CreateReportService(db, reportsDir: null);
            var pdf1 = await svc.GeneratePdfAsync(batchId, managerId);
            var pdf2 = await svc.GeneratePdfAsync(batchId, managerId);
            var xls1 = await svc.GenerateExcelAsync(batchId, managerId);
            var xls2 = await svc.GenerateExcelAsync(batchId, managerId);

            pdf1.FileName.Should().NotBe(pdf2.FileName);
            xls1.FileName.Should().NotBe(xls2.FileName);
            File.Exists(pdf1.AbsolutePath).Should().BeTrue();
            File.Exists(pdf2.AbsolutePath).Should().BeTrue();
            File.Exists(xls1.AbsolutePath).Should().BeTrue();
            File.Exists(xls2.AbsolutePath).Should().BeTrue();

            var dl1 = await svc.GetDownloadAsync(pdf1.ReportId);
            var dl2 = await svc.GetDownloadAsync(xls2.ReportId);
            dl1.Should().NotBeNull();
            dl2.Should().NotBeNull();
            SHA256.HashData(await File.ReadAllBytesAsync(dl1!.FilePath))
                .Should().Equal(SHA256.HashData(await File.ReadAllBytesAsync(pdf1.AbsolutePath)));
            SHA256.HashData(await File.ReadAllBytesAsync(dl2!.FilePath))
                .Should().Equal(SHA256.HashData(await File.ReadAllBytesAsync(xls2.AbsolutePath)));
        }
    }

    [Fact]
    public async Task GetDownloadAsync_SupportsLegacyAllowedPaths_AndBlocksTraversalOutsideAllowedRoots()
    {
        int batchId, managerId;
        await using (var db = CreateContext())
        {
            (batchId, managerId) = await SeedCompletedBatchAsync(db);

            var legacyAppDataDir = Path.Combine(_tempRoot, "App_Data", "reports");
            var legacyWwwDir = Path.Combine(_tempRoot, "wwwroot", "reports");
            var outsideFile = Path.Combine(_tempRoot, "outside-secret.pdf");
            Directory.CreateDirectory(legacyAppDataDir);
            Directory.CreateDirectory(legacyWwwDir);
            await File.WriteAllTextAsync(Path.Combine(legacyAppDataDir, "legacy_app.pdf"), "legacy-app");
            await File.WriteAllTextAsync(Path.Combine(legacyWwwDir, "legacy_www.xlsx"), "legacy-www");
            await File.WriteAllTextAsync(outsideFile, "secret-outside");

            var rApp = new Report { BatchId = batchId, ReportType = ReportTypes.Pdf, GeneratedBy = managerId, GeneratedAt = DateTime.UtcNow, FilePath = "App_Data/reports/legacy_app.pdf" };
            var rWww = new Report { BatchId = batchId, ReportType = ReportTypes.Excel, GeneratedBy = managerId, GeneratedAt = DateTime.UtcNow, FilePath = "reports/legacy_www.xlsx" };
            var rTrav = new Report { BatchId = batchId, ReportType = ReportTypes.Pdf, GeneratedBy = managerId, GeneratedAt = DateTime.UtcNow, FilePath = "../outside-secret.pdf" };
            var rAbsOut = new Report { BatchId = batchId, ReportType = ReportTypes.Pdf, GeneratedBy = managerId, GeneratedAt = DateTime.UtcNow, FilePath = outsideFile };

            db.Reports.AddRange(rApp, rWww, rTrav, rAbsOut);
            await db.SaveChangesAsync();

            var customNoTrailing = _customReportsDir.TrimEnd(Path.DirectorySeparatorChar);
            var svc = CreateReportService(db, customNoTrailing);

            (await svc.GetDownloadAsync(rApp.ReportId)).Should().NotBeNull();
            (await svc.GetDownloadAsync(rWww.ReportId)).Should().NotBeNull();
            (await svc.GetDownloadAsync(rTrav.ReportId)).Should().BeNull("path traversal must remain blocked");
            (await svc.GetDownloadAsync(rAbsOut.ReportId)).Should().BeNull("rooted path outside allowed roots must remain blocked");
        }
    }

    [Fact]
    public async Task GenerateReport_WhenDatabaseSaveFails_DeletesNewlyCreatedOrphanAndKeepsExistingFiles()
    {
        int batchId, managerId;
        await using (var db = CreateContext())
        {
            (batchId, managerId) = await SeedCompletedBatchAsync(db);
        }

        Directory.CreateDirectory(_customReportsDir);
        var preExistingFile = Path.Combine(_customReportsDir, "keep-existing.pdf");
        await File.WriteAllTextAsync(preExistingFile, "keep-me");

        await using (var db = CreateContext())
        {
            db.SavingChanges += (_, _) =>
            {
                if (db.ChangeTracker.Entries<Report>().Any(e => e.State == EntityState.Added))
                {
                    throw new DbUpdateException("Simulated DB failure while persisting Report metadata.");
                }
            };

            var svc = CreateReportService(db, _customReportsDir);

            await FluentActions.Invoking(() => svc.GeneratePdfAsync(batchId, managerId))
                .Should().ThrowAsync<DbUpdateException>();
            await FluentActions.Invoking(() => svc.GenerateExcelAsync(batchId, managerId))
                .Should().ThrowAsync<DbUpdateException>();
        }

        var remainingFiles = Directory.GetFiles(_customReportsDir);
        remainingFiles.Should().ContainSingle(f => Path.GetFileName(f) == "keep-existing.pdf");
    }
}
