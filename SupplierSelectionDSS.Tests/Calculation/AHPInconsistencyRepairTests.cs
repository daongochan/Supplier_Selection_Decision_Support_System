using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Calculation;

public class AHPInconsistencyRepairTests : IDisposable
{
    private readonly ApplicationDbContext _context;
    private readonly AHPCalculationService _calc = new();

    public AHPInconsistencyRepairTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("AhpRepairDb_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    [Fact]
    public void AnalyzeInconsistencies_ConsistentAnd2x2Matrices_ReturnsEmpty()
    {
        var m2 = new double[,]
        {
            { 1.0, 3.0 },
            { 1.0 / 3.0, 1.0 }
        };
        var calc2 = _calc.Calculate(m2);
        _calc.AnalyzeInconsistencies(m2, calc2).Should().BeEmpty();

        var m3Consistent = new double[,]
        {
            { 1.0, 2.0, 4.0 },
            { 0.5, 1.0, 2.0 },
            { 0.25, 0.5, 1.0 }
        };
        var calc3 = _calc.Calculate(m3Consistent);
        calc3.IsConsistent.Should().BeTrue();
        _calc.AnalyzeInconsistencies(m3Consistent, calc3).Should().BeEmpty();
    }

    [Fact]
    public void AnalyzeInconsistencies_Inconsistent3x3Matrix_SuggestsAdjustmentReducingCR()
    {
        // Intransitive cycle: A > B (9), B > C (7), C > A (9) -> high CR
        var matrix = new double[,]
        {
            { 1.0,    9.0,    1.0/9.0 },
            { 1.0/9.0, 1.0,   7.0     },
            { 9.0,    1.0/7.0, 1.0    }
        };

        var calc = _calc.Calculate(matrix);
        calc.IsConsistent.Should().BeFalse();
        calc.CRValue.Should().BeGreaterThan(0.10);

        var suggestions = _calc.AnalyzeInconsistencies(matrix, calc);
        suggestions.Should().NotBeEmpty();
        suggestions.Count.Should().BeLessThanOrEqualTo(3);

        var top = suggestions[0];
        top.ProjectedCR.Should().BeLessThan(calc.CRValue);

        var repaired = (double[,])matrix.Clone();
        repaired[top.RowIndex, top.ColIndex] = (double)top.SuggestedValue;
        repaired[top.ColIndex, top.RowIndex] = (double)SaatyScale.GetReciprocalDecimal(top.SuggestedValue);

        var recalculated = _calc.Calculate(repaired);
        recalculated.CRValue.Should().BeApproximately(top.ProjectedCR, 1e-6);
        recalculated.CRValue.Should().BeLessThan(calc.CRValue);
    }

    [Fact]
    public void AnalyzeInconsistencies_Inconsistent4x4Matrix_OrderedByLowestProjectedCR()
    {
        // Mostly consistent 4x4 (ideal ratio 0 vs 3 is 8) with one outlier at (0, 3) = 1
        var matrix = new double[,]
        {
            { 1.0,  2.0, 4.0, 1.0 },
            { 0.5,  1.0, 2.0, 4.0 },
            { 0.25, 0.5, 1.0, 2.0 },
            { 1.0, 0.25, 0.5, 1.0 }
        };

        var calc = _calc.Calculate(matrix);
        calc.IsConsistent.Should().BeFalse();

        var suggestions = _calc.AnalyzeInconsistencies(matrix, calc, maxSuggestions: 3);
        suggestions.Should().NotBeEmpty();
        suggestions.Should().BeInAscendingOrder(s => s.ProjectedCR);

        // Fixing the outlier pair (0, 3) makes the 4x4 matrix consistent
        suggestions[0].RowIndex.Should().Be(0);
        suggestions[0].ColIndex.Should().Be(3);
        suggestions[0].ProjectedIsConsistent.Should().BeTrue();
        suggestions[0].ProjectedCR.Should().BeLessThanOrEqualTo(0.10);
    }

    [Fact]
    public async Task AHPService_Templates_DiscoverCompatibleConsistentBatches_AndInvertReversedPairs()
    {
        var grp = new ProductGroup { GroupId = 1, GroupCode = "G1", GroupName = "Group", Status = EntityStatus.Active };
        var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Cost", CriteriaType = CriteriaType.Cost, Status = EntityStatus.Active };
        var c3 = new Criterion { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Delivery", CriteriaType = CriteriaType.Cost, Status = EntityStatus.Active };
        var c4 = new Criterion { CriteriaId = 4, CriteriaCode = "C04", CriteriaName = "Service", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Active };

        var sourceBatch = new EvaluationBatch
        {
            BatchId = 10,
            BatchCode = "SRC-01",
            BatchName = "Consistent Source",
            GroupId = 1,
            Status = BatchStatus.Completed,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }
        };
        sourceBatch.Criteria.Add(c1);
        sourceBatch.Criteria.Add(c2);
        sourceBatch.Criteria.Add(c3);

        var targetBatch = new EvaluationBatch
        {
            BatchId = 20,
            BatchCode = "TGT-01",
            BatchName = "Target Evaluating",
            GroupId = 1,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 1, 2, 3, 4, 5, 6, 7, 9 }
        };
        targetBatch.Criteria.Add(c1);
        targetBatch.Criteria.Add(c2);
        targetBatch.Criteria.Add(c3);
        targetBatch.Criteria.Add(c4);

        _context.ProductGroups.Add(grp);
        _context.Criteria.AddRange(c1, c2, c3, c4);
        _context.EvaluationBatches.AddRange(sourceBatch, targetBatch);
        _context.Ahpresults.Add(new Ahpresult
        {
            AhpresultId = 1,
            BatchId = 10,
            LambdaMax = 3.0m,
            Civalue = 0.0m,
            Rivalue = 0.58m,
            Crvalue = 0.0m,
            IsConsistent = true,
            N = 3,
            CalculatedAt = DateTime.UtcNow
        });

        // Deliberately store reversed orientation (col, row) for (C02, C01) = 1/3 -> target (C01, C02) should invert to "3"
        _context.AhppairwiseComparisons.AddRange(
            new AhppairwiseComparison { ComparisonId = 1, BatchId = 10, CriteriaRowId = 2, CriteriaColId = 1, ComparisonValue = 0.3333m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { ComparisonId = 2, BatchId = 10, CriteriaRowId = 1, CriteriaColId = 3, ComparisonValue = 6.0000m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow },
            new AhppairwiseComparison { ComparisonId = 3, BatchId = 10, CriteriaRowId = 2, CriteriaColId = 3, ComparisonValue = 2.0000m, EvaluatedBy = 1, EvaluatedAt = DateTime.UtcNow }
        );
        await _context.SaveChangesAsync();

        var ahpService = new AHPService(_context, _calc);
        var templates = await ahpService.GetCompatibleTemplateBatchesAsync(20);
        templates.Should().ContainSingle(t => t.BatchId == 10 && t.MatchingPairCount == 3 && t.TotalPairCount == 6);

        var mapped = await ahpService.GetTemplateComparisonsAsync(20, 10);
        mapped.SourceBatchCode.Should().Be("SRC-01");
        mapped.AppliedCount.Should().Be(3);
        mapped.Pairs["1_2"].Should().Be("3");
        mapped.Pairs["1_3"].Should().Be("6");
        mapped.Pairs["2_3"].Should().Be("2");
    }
}
