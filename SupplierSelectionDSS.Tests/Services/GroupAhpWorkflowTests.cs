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

public class GroupAhpWorkflowTests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public GroupAhpWorkflowTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("GroupAhpWorkflowDb_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);
    }

    public void Dispose()
    {
        _context.Dispose();
    }

    private (EvaluationBatch Batch, List<Criterion> Criteria, User Admin, User Expert1, User Expert2, User Staff, User Manager) SeedScenario()
    {
        var admin = new User { UserId = 1, Username = "admin", FullName = "System Admin", Role = UserRole.Administrator, Status = EntityStatus.Active, PasswordHash = "hash" };
        var expert1 = new User { UserId = 2, Username = "exp1", FullName = "Dr. Alice", Role = UserRole.Expert, Status = EntityStatus.Active, PasswordHash = "hash" };
        var expert2 = new User { UserId = 3, Username = "exp2", FullName = "Dr. Bob", Role = UserRole.Expert, Status = EntityStatus.Active, PasswordHash = "hash" };
        var staff = new User { UserId = 4, Username = "staff1", FullName = "Purchasing Staff", Role = UserRole.PurchasingStaff, Status = EntityStatus.Active, PasswordHash = "hash" };
        var manager = new User { UserId = 5, Username = "mgr1", FullName = "Decision Manager", Role = UserRole.Manager, Status = EntityStatus.Active, PasswordHash = "hash" };

        var group = new ProductGroup { GroupId = 1, GroupCode = "GRP-AHP", GroupName = "Electronic Components", Status = EntityStatus.Active };
        var sup1 = new Supplier { SupplierId = 10, SupplierCode = "SUP-01", SupplierName = "Alpha Precision", Status = EntityStatus.Active };
        var sup2 = new Supplier { SupplierId = 20, SupplierCode = "SUP-02", SupplierName = "Beta Micro", Status = EntityStatus.Active };

        var c1 = new Criterion { CriteriaId = 101, CriteriaCode = "C01", CriteriaName = "Unit Cost", CriteriaType = CriteriaType.Cost, Unit = "USD", Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 102, CriteriaCode = "C02", CriteriaName = "Defect Rate", CriteriaType = CriteriaType.Cost, Unit = "%", Status = EntityStatus.Active };
        var c3 = new Criterion { CriteriaId = 103, CriteriaCode = "C03", CriteriaName = "Technical Support", CriteriaType = CriteriaType.Benefit, Unit = "Pts", Status = EntityStatus.Active };

        var batch = new EvaluationBatch
        {
            BatchId = 900,
            BatchCode = "GAHP-01",
            BatchName = "Group AHP Committee Verification",
            GroupId = 1,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 1, 0, 0, 0, 0, 0, 0, 9 }
        };
        batch.Suppliers.Add(sup1);
        batch.Suppliers.Add(sup2);
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);
        batch.Criteria.Add(c3);

        _context.Users.AddRange(admin, expert1, expert2, staff, manager);
        _context.ProductGroups.Add(group);
        _context.Suppliers.AddRange(sup1, sup2);
        _context.Criteria.AddRange(c1, c2, c3);
        _context.EvaluationBatches.Add(batch);
        _context.SaveChanges();

        return (batch, new List<Criterion> { c1, c2, c3 }, admin, expert1, expert2, staff, manager);
    }

    [Fact]
    public async Task SingleExpertMode_RemainsDefault_WhenNoCommitteeAssigned()
    {
        var (batch, _, _, expert1, _, _, _) = SeedScenario();
        var service = new GroupAHPService(_context, new AHPCalculationService());

        var ws = await service.GetGroupWorkspaceAsync(batch.BatchId, expert1.UserId);

        ws.SchemaAvailable.Should().BeTrue();
        ws.IsCommitteeMode.Should().BeFalse();
        ws.Assignments.Should().BeEmpty();
        ws.EligibleExperts.Select(e => e.Role).Should().OnlyContain(r => r == UserRole.Administrator || r == UserRole.Expert);
    }

    [Fact]
    public async Task SaveCommitteeAsync_RejectsFewerThanTwoEvaluators_OrIneligibleRoles()
    {
        var (batch, _, admin, expert1, _, staff, _) = SeedScenario();
        var service = new GroupAHPService(_context, new AHPCalculationService());
        var rv = Convert.ToBase64String(batch.RowVersion);

        // Single evaluator rejected
        Func<Task> singleMemberAct = () => service.SaveCommitteeAsync(batch.BatchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = expert1.UserId, ExpertWeight = 1m }
        }, rv);
        await singleMemberAct.Should().ThrowAsync<BusinessRuleException>();

        // Ineligible PurchasingStaff role rejected
        Func<Task> wrongRoleAct = () => service.SaveCommitteeAsync(batch.BatchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = expert1.UserId, ExpertWeight = 1m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = staff.UserId, ExpertWeight = 1m }
        }, rv);
        await wrongRoleAct.Should().ThrowAsync<BusinessRuleException>();

        // Clearing committee works cleanly
        await service.SaveCommitteeAsync(batch.BatchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = admin.UserId, ExpertWeight = 1m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = expert1.UserId, ExpertWeight = 2m }
        }, rv);

        var updatedBatch = await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId);
        await service.SaveCommitteeAsync(batch.BatchId, Array.Empty<GroupAHPCommitteeMemberInput>(), Convert.ToBase64String(updatedBatch.RowVersion));

        var clearedWs = await service.GetGroupWorkspaceAsync(batch.BatchId, expert1.UserId);
        clearedWs.IsCommitteeMode.Should().BeFalse();
    }

    [Fact]
    public async Task FullGroupAhpLifecycle_Draft_Submit_Aggregate_AndReevaluationReset()
    {
        var (batch, criteria, admin, expert1, expert2, _, manager) = SeedScenario();
        var ahpCalc = new AHPCalculationService();
        var groupService = new GroupAHPService(_context, ahpCalc);
        var evalService = new EvaluationService(_context);
        var topsisCalc = new TOPSISCalculationService();
        var topsisService = new TOPSISService(_context, topsisCalc, new SensitivityAnalysisService(topsisCalc));
        var decisionService = new DecisionResultService(_context, topsisService, NullLogger<DecisionResultService>.Instance);

        var rv = Convert.ToBase64String(batch.RowVersion);
        await groupService.SaveCommitteeAsync(batch.BatchId, new[]
        {
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = expert1.UserId, ExpertWeight = 2.0m },
            new GroupAHPCommitteeMemberInput { Selected = true, UserId = expert2.UserId, ExpertWeight = 1.0m }
        }, rv);

        // Expert 1 saves inconsistent matrix as Draft (allowed), cannot Submit (CR > 0.10)
        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        var inconsistentInput = new AHPComparisonInputViewModel
        {
            BatchId = batch.BatchId,
            RowVersion = rv,
            Comparisons = new List<AHPComparisonInputItemViewModel>
            {
                new() { CriteriaRowId = criteria[0].CriteriaId, CriteriaColId = criteria[1].CriteriaId, ScaleCode = "9" },
                new() { CriteriaRowId = criteria[0].CriteriaId, CriteriaColId = criteria[2].CriteriaId, ScaleCode = "1" },
                new() { CriteriaRowId = criteria[1].CriteriaId, CriteriaColId = criteria[2].CriteriaId, ScaleCode = "9" }
            }
        };

        var draftRes = await groupService.SaveExpertComparisonsAsync(inconsistentInput, expert1.UserId, submitFinal: false);
        draftRes.Status.Should().Be(GroupAHPService.StatusDraft);
        draftRes.Calculation.IsConsistent.Should().BeFalse();

        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        inconsistentInput.RowVersion = rv;
        Func<Task> submitBadAct = () => groupService.SaveExpertComparisonsAsync(inconsistentInput, expert1.UserId, submitFinal: true);
        await submitBadAct.Should().ThrowAsync<BusinessRuleException>();

        // Aggregating before >= 2 consistent submissions must fail
        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        Func<Task> earlyAggAct = () => groupService.AggregateConsensusAsync(batch.BatchId, admin.UserId, rv);
        await earlyAggAct.Should().ThrowAsync<BusinessRuleException>();

        // Expert 1 submits strongly favoring C01 (consistent: 5, 9, 2 -> CR ~ 0.004)
        var exp1Valid = new AHPComparisonInputViewModel
        {
            BatchId = batch.BatchId,
            RowVersion = rv,
            Comparisons = new List<AHPComparisonInputItemViewModel>
            {
                new() { CriteriaRowId = criteria[0].CriteriaId, CriteriaColId = criteria[1].CriteriaId, ScaleCode = "5" },
                new() { CriteriaRowId = criteria[0].CriteriaId, CriteriaColId = criteria[2].CriteriaId, ScaleCode = "9" },
                new() { CriteriaRowId = criteria[1].CriteriaId, CriteriaColId = criteria[2].CriteriaId, ScaleCode = "2" }
            }
        };
        var exp1Sub = await groupService.SaveExpertComparisonsAsync(exp1Valid, expert1.UserId, submitFinal: true);
        exp1Sub.Status.Should().Be(GroupAHPService.StatusSubmitted);
        exp1Sub.Calculation.IsConsistent.Should().BeTrue();

        // Expert 2 submits reversed preference on (C01, C02) = 1/3 while still consistent (1/3, 2, 6 -> CR ~ 0.00)
        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        var exp2Valid = new AHPComparisonInputViewModel
        {
            BatchId = batch.BatchId,
            RowVersion = rv,
            Comparisons = new List<AHPComparisonInputItemViewModel>
            {
                new() { CriteriaRowId = criteria[0].CriteriaId, CriteriaColId = criteria[1].CriteriaId, ScaleCode = "1/3" },
                new() { CriteriaRowId = criteria[0].CriteriaId, CriteriaColId = criteria[2].CriteriaId, ScaleCode = "2" },
                new() { CriteriaRowId = criteria[1].CriteriaId, CriteriaColId = criteria[2].CriteriaId, ScaleCode = "6" }
            }
        };
        var exp2Sub = await groupService.SaveExpertComparisonsAsync(exp2Valid, expert2.UserId, submitFinal: true);
        exp2Sub.Status.Should().Be(GroupAHPService.StatusSubmitted);
        exp2Sub.Calculation.IsConsistent.Should().BeTrue();

        // Preview consensus detects high disagreement on C01 vs C02 (sigma > 1.5 between 5 and 1/3)
        var wsBeforeAgg = await groupService.GetGroupWorkspaceAsync(batch.BatchId, admin.UserId);
        wsBeforeAgg.ConsensusPreview.Should().NotBeNull();
        wsBeforeAgg.ConsensusPreview!.CanAggregate.Should().BeTrue();
        wsBeforeAgg.ConsensusPreview.HighDisagreementCount.Should().BeGreaterThanOrEqualTo(1);
        wsBeforeAgg.ConsensusPreview.PairConsensus.Should().Contain(p =>
            p.CriteriaRowId == criteria[0].CriteriaId &&
            p.CriteriaColId == criteria[1].CriteriaId &&
            p.IsHighDisagreement &&
            p.GeometricStdDev > 1.5);

        // AggregateConsensusAsync writes AIJ consensus matrix & batch weights
        rv = Convert.ToBase64String((await _context.EvaluationBatches.AsNoTracking().FirstAsync(b => b.BatchId == batch.BatchId)).RowVersion);
        var agg = await groupService.AggregateConsensusAsync(batch.BatchId, admin.UserId, rv);
        agg.SubmittedEvaluatorCount.Should().Be(2);
        agg.AhpResult.IsConsistent.Should().BeTrue();

        (await _context.AhpcriteriaWeights.CountAsync(w => w.BatchId == batch.BatchId)).Should().Be(3);
        (await _context.AhppairwiseComparisons.CountAsync(c => c.BatchId == batch.BatchId)).Should().Be(9);

        // Audit action constant verification
        AuditActions.ManageAHPCommittee.Should().Be("Manage AHP Committee");
        AuditActions.SaveExpertAHP.Should().Be("Save Expert AHP");
        AuditActions.SubmitExpertAHP.Should().Be("Submit Expert AHP");
        AuditActions.AggregateGroupAHP.Should().Be("Aggregate Group AHP");
        AuditActions.ImportEvaluation.Should().Be("Import Evaluation");
        AuditActions.All.Should().Contain(new[]
        {
            AuditActions.ManageAHPCommittee,
            AuditActions.SaveExpertAHP,
            AuditActions.SubmitExpertAHP,
            AuditActions.AggregateGroupAHP,
            AuditActions.ImportEvaluation
        });

        // Save scores, run TOPSIS, and trigger Re-evaluation round reset
        await evalService.SaveAsync(new EvaluationScoreInputViewModel
        {
            BatchId = batch.BatchId,
            Rows = new List<EvaluationScoreInputRowViewModel>
            {
                new() { SupplierId = 10, Scores = new Dictionary<int, decimal?> { { 101, 100m }, { 102, 1.5m }, { 103, 9m } } },
                new() { SupplierId = 20, Scores = new Dictionary<int, decimal?> { { 101, 120m }, { 102, 2.5m }, { 103, 8m } } }
            }
        }, expert1.UserId);
        await topsisService.CalculateAsync(batch.BatchId);

        await decisionService.RequestReevaluationAsync(batch.BatchId, "New quotes arrived", manager.UserId);

        var resetAssignments = await _context.AhpevaluatorAssignments
            .Where(a => a.BatchId == batch.BatchId)
            .ToListAsync();
        resetAssignments.Should().OnlyContain(a =>
            a.Status == GroupAHPService.StatusAssigned &&
            a.SubmittedAt == null &&
            a.IndividualCr == null &&
            a.IsConsistent == null);
        (await _context.AhpevaluatorComparisons.CountAsync(c => c.BatchId == batch.BatchId)).Should().Be(0);
    }
}
