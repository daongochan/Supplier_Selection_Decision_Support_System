using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class BusinessWorkflowHardeningTests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public BusinessWorkflowHardeningTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(databaseName: "WorkflowHardening_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    private DecisionResultService CreateDecisionResultService()
    {
        var calc = new TOPSISCalculationService();
        var sensitivity = new SensitivityAnalysisService(calc);
        var topsisService = new TOPSISService(_context, calc, sensitivity);
        return new DecisionResultService(_context, topsisService, NullLogger<DecisionResultService>.Instance);
    }

    private async Task SeedReadyApprovalBatchAsync(
        int batchId,
        string batchCode,
        string batchName,
        int managerUserId,
        (int SupplierId, string Code, string Name, int Rank, decimal Cc) firstSupplier,
        (int SupplierId, string Code, string Name, int Rank, decimal Cc) secondSupplier)
    {
        if (await _context.Users.FindAsync(managerUserId) == null)
        {
            _context.Users.Add(new User
            {
                UserId = managerUserId,
                Username = $"mgr_{managerUserId}",
                PasswordHash = "hash",
                FullName = $"Manager {managerUserId}",
                Role = UserRole.Manager,
                Status = EntityStatus.Active,
                CreatedAt = DateTime.UtcNow
            });
        }

        var c1Id = batchId * 10 + 1;
        var c2Id = batchId * 10 + 2;
        var c1 = new Criterion { CriteriaId = c1Id, CriteriaCode = $"C{batchId}1", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = c2Id, CriteriaCode = $"C{batchId}2", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Score", Status = EntityStatus.Active };

        var sup1 = new Supplier { SupplierId = firstSupplier.SupplierId, SupplierCode = firstSupplier.Code, SupplierName = firstSupplier.Name, Status = EntityStatus.Active };
        var sup2 = new Supplier { SupplierId = secondSupplier.SupplierId, SupplierCode = secondSupplier.Code, SupplierName = secondSupplier.Name, Status = EntityStatus.Active };

        var batch = new EvaluationBatch
        {
            BatchId = batchId,
            BatchCode = batchCode,
            BatchName = batchName,
            Status = BatchStatus.Evaluating,
            CreatedBy = managerUserId,
            CreatedAt = DateTime.UtcNow
        };
        batch.Suppliers.Add(sup1);
        batch.Suppliers.Add(sup2);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);

        _context.Criteria.AddRange(c1, c2);
        _context.Suppliers.AddRange(sup1, sup2);
        _context.EvaluationBatches.Add(batch);

        var scores = new List<EvaluationScore>
        {
            new() { BatchId = batchId, SupplierId = sup1.SupplierId, CriteriaId = c1Id, ScoreValue = 100m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow },
            new() { BatchId = batchId, SupplierId = sup1.SupplierId, CriteriaId = c2Id, ScoreValue = 9m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow },
            new() { BatchId = batchId, SupplierId = sup2.SupplierId, CriteriaId = c1Id, ScoreValue = 120m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow },
            new() { BatchId = batchId, SupplierId = sup2.SupplierId, CriteriaId = c2Id, ScoreValue = 8m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow }
        };
        _context.EvaluationScores.AddRange(scores);

        var pairs = new List<AhppairwiseComparison>
        {
            new() { BatchId = batchId, CriteriaRowId = c1Id, CriteriaColId = c1Id, ComparisonValue = 1m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow },
            new() { BatchId = batchId, CriteriaRowId = c2Id, CriteriaColId = c2Id, ComparisonValue = 1m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow },
            new() { BatchId = batchId, CriteriaRowId = c1Id, CriteriaColId = c2Id, ComparisonValue = 1m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow },
            new() { BatchId = batchId, CriteriaRowId = c2Id, CriteriaColId = c1Id, ComparisonValue = 1m, EvaluatedBy = managerUserId, EvaluatedAt = DateTime.UtcNow }
        };
        _context.AhppairwiseComparisons.AddRange(pairs);

        var (_, ahpInputFp) = DecisionLineageHelper.ComputeAhpInputFingerprint(
            batch.Criteria,
            pairs,
            Array.Empty<AhpevaluatorAssignment>(),
            Array.Empty<AhpevaluatorComparison>());

        var ahpResult = new Ahpresult
        {
            BatchId = batchId,
            LambdaMax = 2m,
            Civalue = 0m,
            Rivalue = 0m,
            Crvalue = 0m,
            IsConsistent = true,
            N = 2,
            CalculatedAt = DateTime.UtcNow,
            AhpMode = DecisionLineageHelper.ModeSingle,
            InputFingerprint = ahpInputFp
        };
        _context.Ahpresults.Add(ahpResult);

        var weights = new List<AhpcriteriaWeight>
        {
            new() { BatchId = batchId, CriteriaId = c1Id, WeightValue = 0.5m },
            new() { BatchId = batchId, CriteriaId = c2Id, WeightValue = 0.5m }
        };
        _context.AhpcriteriaWeights.AddRange(weights);

        var ahpOutputFp = DecisionLineageHelper.ComputeAhpOutputFingerprint(
            DecisionLineageHelper.ModeSingle,
            ahpInputFp,
            ahpResult,
            batch.Criteria,
            weights);
        var scoresFp = DecisionLineageHelper.ComputeScoresFingerprint(batch.Suppliers, batch.Criteria, scores);
        var topsisFp = DecisionLineageHelper.ComputeTopsisInputFingerprint(scoresFp, ahpOutputFp);

        _context.TopsisIdealSolutions.AddRange(
            new TopsisIdealSolution { BatchId = batchId, CriteriaId = c1Id, Pisvalue = 0.30m, Nisvalue = 0.40m },
            new TopsisIdealSolution { BatchId = batchId, CriteriaId = c2Id, Pisvalue = 0.40m, Nisvalue = 0.30m }
        );

        _context.TopsisResults.AddRange(
            new TopsisResult
            {
                BatchId = batchId,
                SupplierId = sup1.SupplierId,
                RankNo = firstSupplier.Rank,
                DistanceToPis = 0.10m,
                DistanceToNis = 0.50m,
                ClosenessCoefficient = firstSupplier.Cc,
                CalculatedAt = DateTime.UtcNow,
                InputFingerprint = topsisFp
            },
            new TopsisResult
            {
                BatchId = batchId,
                SupplierId = sup2.SupplierId,
                RankNo = secondSupplier.Rank,
                DistanceToPis = 0.30m,
                DistanceToNis = 0.25m,
                ClosenessCoefficient = secondSupplier.Cc,
                CalculatedAt = DateTime.UtcNow,
                InputFingerprint = topsisFp
            }
        );

        await _context.SaveChangesAsync();
    }

    // =========================================================
    // C4: APPROVAL WORKFLOW — REQUIRE REASON FOR NON-RANK-1
    // =========================================================

    [Fact]
    public async Task ApproveAsync_NonRank1SupplierWithoutReason_ThrowsBusinessRuleException()
    {
        // Arrange
        await SeedReadyApprovalBatchAsync(
            101,
            "B101",
            "Đợt thử nghiệm",
            99,
            (1, "S01", "Nhà cung cấp 1", 1, 0.85m),
            (2, "S02", "Nhà cung cấp 2", 2, 0.72m));

        var service = CreateDecisionResultService();

        // Act
        var actEmpty = () => service.ApproveAsync(101, 2, 99, "");
        var actWhitespace = () => service.ApproveAsync(101, 2, 99, "   ");
        var actNull = () => service.ApproveAsync(101, 2, 99, null);

        // Assert
        await actEmpty.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*không phải Hạng 1*Bắt buộc phải nhập lý do*");
        await actWhitespace.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*không phải Hạng 1*Bắt buộc phải nhập lý do*");
        await actNull.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*không phải Hạng 1*Bắt buộc phải nhập lý do*");
    }

    [Fact]
    public async Task ApproveAsync_NonRank1SupplierWithReason_Succeeds()
    {
        // Arrange
        await SeedReadyApprovalBatchAsync(
            102,
            "B102",
            "Đợt thử nghiệm 2",
            99,
            (11, "S11", "Nhà cung cấp 11", 1, 0.88m),
            (12, "S12", "Nhà cung cấp 12", 2, 0.75m));

        var service = CreateDecisionResultService();

        // Act
        var approvalId = await service.ApproveAsync(102, 12, 99, "NCC #2 có năng lực bảo hành vượt trội theo cam kết thực địa.");

        // Assert
        approvalId.Should().BeGreaterThan(0);
        var approval = await _context.Approvals.FindAsync(approvalId);
        approval.Should().NotBeNull();
        approval!.SelectedSupplierId.Should().Be(12);
        approval.Notes.Should().Contain("năng lực bảo hành");
    }

    [Fact]
    public async Task ApproveAsync_Rank1SupplierWithoutReason_Succeeds()
    {
        // Arrange
        await SeedReadyApprovalBatchAsync(
            103,
            "B103",
            "Đợt thử nghiệm 3",
            99,
            (21, "S21", "Nhà cung cấp 21", 1, 0.92m),
            (22, "S22", "Nhà cung cấp 22", 2, 0.65m));

        var service = CreateDecisionResultService();

        // Act
        var approvalId = await service.ApproveAsync(103, 21, 99, null);

        // Assert
        approvalId.Should().BeGreaterThan(0);
        var approval = await _context.Approvals.FindAsync(approvalId);
        approval.Should().NotBeNull();
        approval!.SelectedSupplierId.Should().Be(21);
    }

    // =========================================================
    // C6: CRITERIA WORKFLOW — PREVENT EDITING UNIT IN USE
    // =========================================================

    [Fact]
    public async Task CriteriaService_UpdateAsync_WhenUnitChangedOnInUseCriterion_ThrowsInvalidOperationException()
    {
        // Arrange
        var criterion = new Criterion
        {
            CriteriaId = 501,
            CriteriaCode = "C501",
            CriteriaName = "Thời gian giao hàng",
            CriteriaType = "Cost",
            Unit = "Ngày",
            Status = EntityStatus.Active
        };
        _context.Criteria.Add(criterion);

        // Criterion is used in an evaluation score
        _context.EvaluationScores.Add(new EvaluationScore
        {
            ScoreId = 1,
            BatchId = 1,
            SupplierId = 1,
            CriteriaId = 501,
            ScoreValue = 5,
            EvaluatedBy = 1,
            EvaluatedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync();

        var service = new CriteriaService(_context);

        // Act: attempt to change Unit from "Ngày" to "Giờ"
        var updated = new Criterion
        {
            CriteriaId = 501,
            CriteriaCode = "C501",
            CriteriaName = "Thời gian giao hàng",
            CriteriaType = "Cost",
            Unit = "Giờ",
            Status = EntityStatus.Active
        };

        var act = () => service.UpdateAsync(updated);

        // Assert
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*measurement unit*already used*");
    }

    [Fact]
    public async Task CriteriaService_UpdateAsync_WhenUnitUnchangedOrUnused_Succeeds()
    {
        // Arrange: unused criterion
        var criterion = new Criterion
        {
            CriteriaId = 502,
            CriteriaCode = "C502",
            CriteriaName = "Mức độ dịch vụ",
            CriteriaType = "Benefit",
            Unit = "Điểm",
            Status = EntityStatus.Active
        };
        _context.Criteria.Add(criterion);
        await _context.SaveChangesAsync();

        var service = new CriteriaService(_context);

        // Act: update Unit on unused criterion
        var updated = new Criterion
        {
            CriteriaId = 502,
            CriteriaCode = "C502",
            CriteriaName = "Mức độ dịch vụ",
            CriteriaType = "Benefit",
            Unit = "%",
            Status = EntityStatus.Active
        };

        await service.UpdateAsync(updated);

        // Assert
        var saved = await _context.Criteria.FindAsync(502);
        saved!.Unit.Should().Be("%");
    }

    // =========================================================
    // C2: DOWNSTREAM INVALIDATION ON SCORE SAVE
    // =========================================================

    [Fact]
    public async Task EvaluationService_SaveAsync_InvalidatesStalePendingApprovals()
    {
        // Arrange
        var batch = new EvaluationBatch
        {
            BatchId = 201,
            BatchCode = "B201",
            BatchName = "Đợt đánh giá invalidation",
            Status = BatchStatus.Evaluating
        };

        var sup = new Supplier { SupplierId = 31, SupplierCode = "S31", SupplierName = "Nhà cung cấp 31", Status = EntityStatus.Active };
        var crit = new Criterion { CriteriaId = 601, CriteriaCode = "C601", CriteriaName = "Giá", CriteriaType = "Cost", Unit = "VND", Status = EntityStatus.Active };

        batch.Suppliers.Add(sup);
        batch.Criteria.Add(crit);
        _context.EvaluationBatches.Add(batch);

        // Existing non-final rejection record in decision history
        _context.Approvals.Add(new Approval
        {
            ApprovalId = 10,
            BatchId = 201,
            SelectedSupplierId = 31,
            Status = ApprovalStatus.Rejected,
            IsFinal = false,
            ApprovalDate = DateTime.UtcNow
        });

        // Existing TOPSIS result
        _context.TopsisResults.Add(new TopsisResult
        {
            BatchId = 201,
            SupplierId = 31,
            RankNo = 1,
            ClosenessCoefficient = 0.8m
        });

        await _context.SaveChangesAsync();

        var service = new EvaluationService(_context);

        var model = new EvaluationScoreInputViewModel
        {
            BatchId = 201,
            Rows = new List<EvaluationScoreInputRowViewModel>
            {
                new()
                {
                    SupplierId = 31,
                    Scores = new Dictionary<int, decimal?> { { 601, 1500000m } }
                }
            }
        };

        // Act: Save modified evaluation score
        await service.SaveAsync(model, 1);

        // Assert: TOPSIS results are invalidated, while append-only decision history (Approvals) is preserved and marked superseded
        var approvals = await _context.Approvals.Where(x => x.BatchId == 201).ToListAsync();
        approvals.Should().ContainSingle();
        approvals[0].Status.Should().Be(ApprovalStatus.Rejected);

        var topsis = await _context.TopsisResults.Where(x => x.BatchId == 201).ToListAsync();
        topsis.Should().BeEmpty();

        var decisionService = CreateDecisionResultService();
        var decisionVm = await decisionService.GetResultAsync(201);
        decisionVm.Should().NotBeNull();
        decisionVm!.HasApproval.Should().BeFalse();
        decisionVm.DecisionHistory.Should().ContainSingle();
        decisionVm.DecisionHistory[0].IsSuperseded.Should().BeTrue();
    }

    // =========================================================
    // C1: BATCH ROUND SNAPSHOTS (FINAL APPROVAL & REEVALUATION)
    // =========================================================

    [Fact]
    public async Task ApproveAsync_FinalApproval_CreatesBatchRoundSnapshot()
    {
        // Arrange
        await SeedReadyApprovalBatchAsync(
            301,
            "B301",
            "Đợt snapshot phê duyệt",
            1,
            (41, "S41", "Nhà cung cấp 41", 1, 0.95m),
            (42, "S42", "Nhà cung cấp 42", 2, 0.65m));

        var service = CreateDecisionResultService();

        // Act: Approve rank 1 supplier
        var approvalId = await service.ApproveAsync(301, 41, 1, "Chọn nhà cung cấp tốt nhất");

        // Assert
        approvalId.Should().BeGreaterThan(0);
        var snapshot = await _context.BatchRoundSnapshots
            .FirstOrDefaultAsync(s => s.BatchId == 301 && s.SnapshotType == "FinalApproval");

        snapshot.Should().NotBeNull();
        snapshot!.SnapshotData.Should().Contain("41");
        snapshot.SnapshotData.Should().Contain("0.95");
    }

    [Fact]
    public async Task RequestReevaluationAsync_CreatesSnapshotBeforeClearingOldData()
    {
        // Arrange
        _context.Users.Add(new User
        {
            UserId = 1,
            Username = "mgr_302",
            PasswordHash = "hash",
            FullName = "Manager 302",
            Role = UserRole.Manager,
            Status = EntityStatus.Active,
            CreatedAt = DateTime.UtcNow
        });

        var crit = new Criterion
        {
            CriteriaId = 1,
            CriteriaCode = "C1",
            CriteriaName = "Cost",
            CriteriaType = CriteriaType.Cost,
            Unit = "USD",
            Status = EntityStatus.Active
        };

        var batch = new EvaluationBatch
        {
            BatchId = 302,
            BatchCode = "B302",
            BatchName = "Đợt đánh giá lại",
            Status = BatchStatus.Evaluating
        };

        var sup1 = new Supplier { SupplierId = 51, SupplierCode = "S51", SupplierName = "Nhà cung cấp 51", Status = EntityStatus.Active };
        batch.Suppliers.Add(sup1);
        batch.Criteria.Add(crit);

        _context.Criteria.Add(crit);
        _context.EvaluationBatches.Add(batch);
        _context.EvaluationScores.Add(new EvaluationScore
        {
            BatchId = 302,
            SupplierId = 51,
            CriteriaId = 1,
            ScoreValue = 100m
        });
        _context.TopsisResults.Add(new TopsisResult
        {
            BatchId = 302,
            SupplierId = 51,
            RankNo = 1,
            ClosenessCoefficient = 0.88m
        });
        await _context.SaveChangesAsync();

        var service = CreateDecisionResultService();

        // Act: Request re-evaluation
        var approvalId = await service.RequestReevaluationAsync(302, "Cần khảo sát lại giá", 1);

        // Assert
        approvalId.Should().BeGreaterThan(0);

        // Active scores and topsis should be cleared for fresh round
        var activeScores = await _context.EvaluationScores.Where(x => x.BatchId == 302).ToListAsync();
        activeScores.Should().BeEmpty();
        var activeTopsis = await _context.TopsisResults.Where(x => x.BatchId == 302).ToListAsync();
        activeTopsis.Should().BeEmpty();

        // Snapshot must exist and preserve the old round data
        var snapshot = await _context.BatchRoundSnapshots
            .FirstOrDefaultAsync(s => s.BatchId == 302 && s.SnapshotType == "Reevaluation");

        snapshot.Should().NotBeNull();
        snapshot!.SnapshotData.Should().Contain("100");
        snapshot.SnapshotData.Should().Contain("0.88");
        snapshot.SnapshotData.Should().Contain("Cần khảo sát lại giá");
    }
}
