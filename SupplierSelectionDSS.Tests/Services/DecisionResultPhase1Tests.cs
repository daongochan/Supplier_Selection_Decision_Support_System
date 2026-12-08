using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class DecisionResultPhase1Tests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public DecisionResultPhase1Tests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("DecisionPhase1Db_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    [Fact]
    public async Task DecisionResult_PopulatesMethodVersion_WhatIfData_AndComparableRounds_AcrossRoundsAndFrozenState()
    {
        var user = new User
        {
            UserId = 1,
            Username = "mgr",
            FullName = "Decision Manager",
            Role = UserRole.Manager,
            Status = EntityStatus.Active,
            PasswordHash = "hash"
        };
        var grp = new ProductGroup { GroupId = 1, GroupCode = "GRP", GroupName = "Materials", Status = EntityStatus.Active };
        var sup1 = new Supplier { SupplierId = 10, SupplierCode = "S01", SupplierName = "Original Alpha", Status = EntityStatus.Active };
        var sup2 = new Supplier { SupplierId = 20, SupplierCode = "S02", SupplierName = "Original Beta", Status = EntityStatus.Active };
        var c1 = new Criterion { CriteriaId = 100, CriteriaCode = "C01", CriteriaName = "Original Cost", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 200, CriteriaCode = "C02", CriteriaName = "Original Quality", CriteriaType = CriteriaType.Benefit, Unit = "Pts", Status = EntityStatus.Active };

        var batch = new EvaluationBatch
        {
            BatchId = 700,
            BatchCode = "P1-BATCH",
            BatchName = "Phase 1 Decision Test",
            GroupId = 1,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 1, 0, 0, 0, 0, 0, 0, 1 }
        };
        batch.Suppliers.Add(sup1);
        batch.Suppliers.Add(sup2);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);

        _context.Users.Add(user);
        _context.ProductGroups.Add(grp);
        _context.Suppliers.AddRange(sup1, sup2);
        _context.Criteria.AddRange(c1, c2);
        _context.EvaluationBatches.Add(batch);
        await _context.SaveChangesAsync();

        var evalService = new EvaluationService(_context);
        var ahpService = new AHPService(_context, new AHPCalculationService());
        var topsisCalc = new TOPSISCalculationService();
        var topsisService = new TOPSISService(_context, topsisCalc, new SensitivityAnalysisService(topsisCalc));
        var decisionService = new DecisionResultService(_context, topsisService, NullLogger<DecisionResultService>.Instance);

        // Round 1
        await evalService.SaveAsync(new EvaluationScoreInputViewModel
        {
            BatchId = 700,
            Rows = new List<EvaluationScoreInputRowViewModel>
            {
                new() { SupplierId = 10, Scores = new Dictionary<int, decimal?> { { 100, 180m }, { 200, 82m } } },
                new() { SupplierId = 20, Scores = new Dictionary<int, decimal?> { { 100, 160m }, { 200, 90m } } }
            }
        }, 1);
        await ahpService.SaveComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = 700,
            Comparisons = new List<AHPComparisonInputItemViewModel>
            {
                new() { CriteriaRowId = 100, CriteriaColId = 200, Value = 1m }
            }
        }, 1);
        await ahpService.CalculateAsync(700);
        await topsisService.CalculateAsync(700);

        var round1Result = await decisionService.GetResultAsync(700);
        round1Result.Should().NotBeNull();
        round1Result!.WhatIfData.Should().NotBeNull();
        round1Result.WhatIfData!.Criteria.Should().HaveCount(2);
        round1Result.WhatIfData.Suppliers.Should().HaveCount(2);
        round1Result.ComparableRounds.Should().HaveCount(1);

        // Request Re-evaluation -> Round 2
        await decisionService.RequestReevaluationAsync(700, "Round 2 quote update", 1);

        await evalService.SaveAsync(new EvaluationScoreInputViewModel
        {
            BatchId = 700,
            Rows = new List<EvaluationScoreInputRowViewModel>
            {
                new() { SupplierId = 10, Scores = new Dictionary<int, decimal?> { { 100, 140m }, { 200, 95m } } },
                new() { SupplierId = 20, Scores = new Dictionary<int, decimal?> { { 100, 170m }, { 200, 85m } } }
            }
        }, 1);
        await ahpService.SaveComparisonsAsync(new AHPComparisonInputViewModel
        {
            BatchId = 700,
            Comparisons = new List<AHPComparisonInputItemViewModel>
            {
                new() { CriteriaRowId = 100, CriteriaColId = 200, Value = 3m }
            }
        }, 1);
        await ahpService.CalculateAsync(700);
        await topsisService.CalculateAsync(700);

        var round2Evaluating = await decisionService.GetResultAsync(700);
        round2Evaluating!.ComparableRounds.Should().HaveCount(2);
        round2Evaluating.ComparableRounds[0].RoundNumber.Should().Be(1);
        round2Evaluating.ComparableRounds[1].RoundKey.Should().Be("live");
        round2Evaluating.ComparableRounds[1].RoundNumber.Should().Be(2);

        // Final Approve -> Completed
        await decisionService.ApproveAsync(700, 10, 1, "Final selection");

        var snapshotRow = await _context.BatchRoundSnapshots
            .AsNoTracking()
            .FirstAsync(s => s.BatchId == 700 && s.SnapshotType == "FinalApproval");
        var snapPayload = JsonSerializer.Deserialize<BatchSnapshotPayload>(snapshotRow.SnapshotData);
        snapPayload!.MethodVersion.Should().Be(BatchSnapshotPayload.CurrentMethodVersion);

        // Rename master data after completion to verify frozen What-If and ComparableRounds
        sup1.SupplierName = "MUTATED SUPPLIER";
        c1.CriteriaName = "MUTATED CRITERION";
        await _context.SaveChangesAsync();

        var finalResult = await decisionService.GetResultAsync(700);
        finalResult!.IsFrozenFromSnapshot.Should().BeTrue();
        finalResult.SnapshotMethodVersion.Should().Be(BatchSnapshotPayload.CurrentMethodVersion);
        finalResult.WhatIfData.Should().NotBeNull();
        finalResult.WhatIfData!.Criteria.First(c => c.CriteriaId == 100).CriteriaName.Should().Be("Original Cost");
        finalResult.WhatIfData.Suppliers.First(s => s.SupplierId == 10).SupplierName.Should().Be("Original Alpha");
        finalResult.ComparableRounds.Should().HaveCount(2);
        finalResult.ComparableRounds[0].SnapshotType.Should().Be("Reevaluation");
        finalResult.ComparableRounds[1].SnapshotType.Should().Be("FinalApproval");
    }
}
