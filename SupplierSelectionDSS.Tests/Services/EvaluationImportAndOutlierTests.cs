using System.Text;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class EvaluationImportAndOutlierTests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public EvaluationImportAndOutlierTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("EvalImportDb_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    private (EvaluationBatch Batch, List<Supplier> Suppliers, List<Criterion> Criteria) SeedEvaluatingBatch(string status = BatchStatus.Evaluating)
    {
        var user = new User { UserId = 1, Username = "exp", FullName = "Evaluator", Role = UserRole.Expert, Status = EntityStatus.Active, PasswordHash = "hash" };
        var grp = new ProductGroup { GroupId = 1, GroupCode = "G1", GroupName = "Packaging", Status = EntityStatus.Active };

        var sup1 = new Supplier { SupplierId = 10, SupplierCode = "SUP01", SupplierName = "Alpha Box", Status = EntityStatus.Active };
        var sup2 = new Supplier { SupplierId = 20, SupplierCode = "SUP02", SupplierName = "Beta Pack", Status = EntityStatus.Active };
        var sup3 = new Supplier { SupplierId = 30, SupplierCode = "SUP03", SupplierName = "Gamma Carton", Status = EntityStatus.Active };

        var c1 = new Criterion { CriteriaId = 100, CriteriaCode = "C01", CriteriaName = "Unit Cost", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 200, CriteriaCode = "C02", CriteriaName = "Quality Rating", CriteriaType = CriteriaType.Benefit, Unit = "Rating", Status = EntityStatus.Active };

        var batch = new EvaluationBatch
        {
            BatchId = 500,
            BatchCode = "IMP-2026",
            BatchName = "Excel Import Test Batch",
            GroupId = 1,
            Status = status,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 0, 0, 0, 0, 0, 0, 1, 1 }
        };
        batch.Suppliers.Add(sup1);
        batch.Suppliers.Add(sup2);
        batch.Suppliers.Add(sup3);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);

        _context.Users.Add(user);
        _context.ProductGroups.Add(grp);
        _context.Suppliers.AddRange(sup1, sup2, sup3);
        _context.Criteria.AddRange(c1, c2);
        _context.EvaluationBatches.Add(batch);
        _context.SaveChanges();

        return (batch, new List<Supplier> { sup1, sup2, sup3 }, new List<Criterion> { c1, c2 });
    }

    [Fact]
    public async Task BuildExcelTemplateBytesAsync_GeneratesValidXlsxWithHeadersAndExistingScores()
    {
        var (batch, suppliers, criteria) = SeedEvaluatingBatch();
        _context.EvaluationScores.Add(new EvaluationScore
        {
            BatchId = batch.BatchId,
            SupplierId = suppliers[0].SupplierId,
            CriteriaId = criteria[0].CriteriaId,
            ScoreValue = 245.5m,
            EvaluatedBy = 1,
            EvaluatedAt = DateTime.UtcNow
        });
        await _context.SaveChangesAsync();

        var service = new EvaluationService(_context);
        var (bytes, fileName) = await service.BuildExcelTemplateBytesAsync(batch.BatchId);

        fileName.Should().Contain(batch.BatchCode).And.EndWith(".xlsx");
        bytes.Length.Should().BeGreaterThan(100);

        using var ms = new MemoryStream(bytes);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet("Evaluation Scores");

        ws.Cell(1, 1).GetString().Should().Be("Supplier Code");
        ws.Cell(1, 2).GetString().Should().Be("Supplier Name");
        ws.Cell(1, 3).GetString().Should().StartWith("C01");
        ws.Cell(1, 4).GetString().Should().StartWith("C02");
        ws.Cell(2, 1).GetString().Should().Be("SUP01");
        ws.Cell(2, 3).GetDouble().Should().BeApproximately(245.5, 1e-6);
    }

    [Fact]
    public async Task PreviewAndImport_SupportsXlsxCsvTsv_AndRejectsInvalidDataOrNonEvaluatingBatch()
    {
        var (batch, _, _) = SeedEvaluatingBatch();
        var service = new EvaluationService(_context);
        var rv = Convert.ToBase64String(batch.RowVersion);

        // 1. Valid CSV import
        var csv = "Supplier Code,C01,C02\nSUP01,120.5,8\nSUP02,115.0,9\nSUP03,130.0,7\n";
        using (var csvStream = new MemoryStream(Encoding.UTF8.GetBytes(csv)))
        {
            var preview = await service.PreviewImportAsync(batch.BatchId, csvStream, "scores.csv");
            preview.ErrorCount.Should().Be(0);
            preview.ValidCellCount.Should().Be(6);

            csvStream.Position = 0;
            await service.ImportAndSaveAsync(batch.BatchId, csvStream, "scores.csv", rv, 1);
        }

        (await _context.EvaluationScores.CountAsync(s => s.BatchId == batch.BatchId)).Should().Be(6);

        // 2. Round-trip XLSX modification & TSV import
        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        var (templateBytes, _) = await service.BuildExcelTemplateBytesAsync(batch.BatchId);
        using (var modStream = new MemoryStream())
        {
            using (var wb = new XLWorkbook(new MemoryStream(templateBytes)))
            {
                var ws = wb.Worksheet("Evaluation Scores");
                ws.Cell(2, 3).Value = 110.25;
                wb.SaveAs(modStream);
            }

            modStream.Position = 0;
            await service.ImportAndSaveAsync(batch.BatchId, modStream, "updated.xlsx", rv, 1);
        }

        var updatedScore = await _context.EvaluationScores
            .FirstAsync(s => s.BatchId == batch.BatchId && s.SupplierId == 10 && s.CriteriaId == 100);
        updatedScore.ScoreValue.Should().Be(110.25m);

        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        var tsv = "Supplier Code\tC01\tC02\nSUP01\t105\t9\nSUP02\t110\t8\nSUP03\t125\t7\n";
        using (var tsvStream = new MemoryStream(Encoding.UTF8.GetBytes(tsv)))
        {
            await service.ImportAndSaveAsync(batch.BatchId, tsvStream, "paste.tsv", rv, 1);
        }

        // 3. Invalid negative / non-numeric payload rejected
        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        var badCsv = "Supplier Code,C01,C02\nSUP01,-5,abc\nSUP02,110,8\nSUP03,125,7\n";
        using (var badStream = new MemoryStream(Encoding.UTF8.GetBytes(badCsv)))
        {
            var badPreview = await service.PreviewImportAsync(batch.BatchId, badStream, "bad.csv");
            badPreview.ErrorCount.Should().BeGreaterThanOrEqualTo(2);

            badStream.Position = 0;
            Func<Task> importBadAct = () => service.ImportAndSaveAsync(batch.BatchId, badStream, "bad.csv", rv, 1);
            await importBadAct.Should().ThrowAsync<BusinessRuleException>();
        }

        // 4. Non-Evaluating batch rejected
        var batchEntity = await _context.EvaluationBatches.FirstAsync(b => b.BatchId == batch.BatchId);
        batchEntity.Status = BatchStatus.Completed;
        await _context.SaveChangesAsync();

        using var closedStream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        Func<Task> completedAct = () => service.ImportAndSaveAsync(batch.BatchId, closedStream, "scores.csv", rv, 1);
        await completedAct.Should().ThrowAsync<BusinessRuleException>();
    }

    [Fact]
    public void DetectColumnOutliers_FlagsExtremeRatioZeroAndModifiedZ_SkipsRatingCriteria()
    {
        var spikeColumn = new List<(int, string, decimal)>
        {
            (1, "S1", 100m),
            (2, "S2", 104m),
            (3, "S3", 98m),
            (4, "S4", 950m)
        };

        var warnings = EvaluationService.DetectColumnOutliers(spikeColumn, isRating: false);
        warnings.Should().ContainSingle(w => w.SupplierCode == "S4");

        // Rating criteria skip statistical outlier warnings
        EvaluationService.DetectColumnOutliers(spikeColumn, isRating: true).Should().BeEmpty();

        // Intentional zero against positive cluster triggers check warning
        var zeroColumn = new List<(int, string, decimal)>
        {
            (1, "S1", 50m),
            (2, "S2", 52m),
            (3, "S3", 48m),
            (4, "S4", 0m)
        };
        EvaluationService.DetectColumnOutliers(zeroColumn, isRating: false)
            .Should().ContainSingle(w => w.SupplierCode == "S4" && w.Value == 0m);

        // Tight normal cluster produces no warnings
        var normalColumn = new List<(int, string, decimal)>
        {
            (1, "S1", 100m),
            (2, "S2", 102m),
            (3, "S3", 99m),
            (4, "S4", 101m)
        };
        EvaluationService.DetectColumnOutliers(normalColumn, isRating: false).Should().BeEmpty();
    }
}
