using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Infrastructure.AI;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Calculation;

public class AhpElicitationAndBiasDetectionTests
{
    private sealed class FixedTransport : IAiCopilotTransport
    {
        private readonly string _jsonText;

        public FixedTransport(string jsonText)
        {
            _jsonText = jsonText;
        }

        public string DescribeConfiguredMode() => "Mocked LLM";

        public Task<AiTransportResponse> GenerateStructuredJsonAsync(
            AiTransportRequest request,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new AiTransportResponse
            {
                Success = true,
                ProviderName = "Mocked LLM",
                ModelName = "mock-model",
                JsonText = _jsonText
            });
        }
    }

    private static AHPComparisonViewModel CreateFourCriteriaAhpViewModel()
    {
        return new AHPComparisonViewModel
        {
            BatchId = 99,
            BatchCode = "BATCH-AHP-99",
            BatchName = "Packaging Sourcing",
            Status = BatchStatus.Evaluating,
            Criteria = new List<AHPComparisonCriteriaViewModel>
            {
                new() { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Unit Price" },
                new() { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Quality" },
                new() { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Delivery Lead Time" },
                new() { CriteriaId = 4, CriteriaCode = "C04", CriteriaName = "After-sales Service" }
            }
        };
    }

    [Theory]
    [InlineData("Prioritize zero-defect quality and urgent delivery time over raw unit price.")]
    [InlineData("Ưu tiên chất lượng sản phẩm và tiến độ giao hàng nhanh hơn chi phí đơn giá.")]
    public async Task SuggestAhpMatrixAsync_OfflineBilingualPrompts_ProduceConsistentMatrix(string prompt)
    {
        var copilot = AiCopilotService.CreateOfflineDefault();
        var model = CreateFourCriteriaAhpViewModel();

        var suggestion = await copilot.SuggestAhpMatrixAsync(model, prompt);

        suggestion.ProjectedIsConsistent.Should().BeTrue();
        suggestion.ProjectedCR.Should().BeLessThanOrEqualTo(0.10);
        suggestion.Pairs.Should().HaveCount(6);
        suggestion.ProjectedWeights.Should().HaveCount(4);
        suggestion.ProjectedWeights.Sum(w => w.WeightValue).Should().BeApproximately(1.0, 1e-4);
    }

    [Fact]
    public async Task SuggestAhpMatrixAsync_RepairsExtremeMockedLlmWeights_IntoConsistentSaatyMatrix()
    {
        var noisyLlmJson = """
        {
          "overallRationale": "Extreme weight emphasis",
          "criterionPriorities": [
            { "criteriaCode": "C01", "relativePriorityScore": 1.0, "rationale": "Low priority" },
            { "criteriaCode": "C02", "relativePriorityScore": 500.0, "rationale": "Dominant priority" },
            { "criteriaCode": "C03", "relativePriorityScore": 12.0, "rationale": "Secondary" },
            { "criteriaCode": "C04", "relativePriorityScore": 0.1, "rationale": "Minimal" }
          ]
        }
        """;

        var copilot = new AiCopilotService(new FixedTransport(noisyLlmJson), new AHPCalculationService());
        var suggestion = await copilot.SuggestAhpMatrixAsync(CreateFourCriteriaAhpViewModel(), "Maximize C02 quality");

        suggestion.UsedFallback.Should().BeFalse();
        suggestion.ProjectedIsConsistent.Should().BeTrue();
        suggestion.ProjectedCR.Should().BeLessThanOrEqualTo(0.10);
    }

    [Fact]
    public void DetectTransitivityCycles_FindsCircularTriadWithSevereLogDiscrepancy()
    {
        var calc = new AHPCalculationService();
        var circularMatrix = new double[,]
        {
            { 1.0, 5.0, 1.0 / 5.0 },
            { 1.0 / 5.0, 1.0, 5.0 },
            { 5.0, 1.0 / 5.0, 1.0 }
        };

        var criteria = new List<(int CriteriaId, string CriteriaCode, string CriteriaName)>
        {
            (1, "C01", "Price"),
            (2, "C02", "Quality"),
            (3, "C03", "Delivery")
        };

        var cycles = calc.DetectTransitivityCycles(circularMatrix, criteria);

        cycles.Should().NotBeEmpty();
        cycles[0].Severity.Should().Be("High");
        cycles[0].LogDiscrepancy.Should().BeGreaterThan(2.0);
        cycles[0].TripleLabel.Should().Contain("C01").And.Contain("C02").And.Contain("C03");
    }

    [Fact]
    public async Task GroupAHPService_IdentifiesRogueDivergentEvaluator_WhileAlignedPeersRemainAligned()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("GroupAhpBiasTest_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        await using var db = new ApplicationDbContext(options);

        var grp = new ProductGroup { GroupId = 1, GroupCode = "STL", GroupName = "Steel", Status = EntityStatus.Active };
        var batch = new EvaluationBatch
        {
            BatchId = 1,
            BatchCode = "GRP-01",
            BatchName = "Committee Test",
            GroupId = 1,
            Group = grp,
            Status = BatchStatus.Evaluating,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow,
            RowVersion = new byte[] { 1 }
        };

        var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Status = EntityStatus.Active };
        var c2 = new Criterion { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Active };
        var c3 = new Criterion { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Delivery", CriteriaType = CriteriaType.Benefit, Status = EntityStatus.Active };
        batch.Criteria.Add(c1);
        batch.Criteria.Add(c2);
        batch.Criteria.Add(c3);

        var u1 = new User { UserId = 1, Username = "exp1", PasswordHash = "x", FullName = "Expert One", Role = UserRole.Expert, Status = EntityStatus.Active };
        var u2 = new User { UserId = 2, Username = "exp2", PasswordHash = "x", FullName = "Expert Two", Role = UserRole.Expert, Status = EntityStatus.Active };
        var u3 = new User { UserId = 3, Username = "exp3", PasswordHash = "x", FullName = "Expert Rogue", Role = UserRole.Expert, Status = EntityStatus.Active };

        db.ProductGroups.Add(grp);
        db.EvaluationBatches.Add(batch);
        db.Criteria.AddRange(c1, c2, c3);
        db.Users.AddRange(u1, u2, u3);

        var now = DateTime.UtcNow;
        db.AhpevaluatorAssignments.AddRange(
            new AhpevaluatorAssignment { AssignmentId = 1, BatchId = 1, UserId = 1, ExpertWeight = 1m, Status = GroupAHPService.StatusSubmitted, AssignedAt = now, SubmittedAt = now, IndividualCr = 0.01m, IsConsistent = true },
            new AhpevaluatorAssignment { AssignmentId = 2, BatchId = 1, UserId = 2, ExpertWeight = 1m, Status = GroupAHPService.StatusSubmitted, AssignedAt = now, SubmittedAt = now, IndividualCr = 0.02m, IsConsistent = true },
            new AhpevaluatorAssignment { AssignmentId = 3, BatchId = 1, UserId = 3, ExpertWeight = 1m, Status = GroupAHPService.StatusSubmitted, AssignedAt = now, SubmittedAt = now, IndividualCr = 0.03m, IsConsistent = true }
        );

        // Expert 1 & 2 share aligned preference C01 > C02 > C03; Expert 3 flips severely to C03 >> C01
        void AddUpperPairs(int userId, decimal v12, decimal v13, decimal v23)
        {
            db.AhpevaluatorComparisons.AddRange(
                new AhpevaluatorComparison { BatchId = 1, UserId = userId, CriteriaRowId = 1, CriteriaColId = 2, ComparisonValue = v12, EvaluatedAt = now },
                new AhpevaluatorComparison { BatchId = 1, UserId = userId, CriteriaRowId = 1, CriteriaColId = 3, ComparisonValue = v13, EvaluatedAt = now },
                new AhpevaluatorComparison { BatchId = 1, UserId = userId, CriteriaRowId = 2, CriteriaColId = 3, ComparisonValue = v23, EvaluatedAt = now }
            );
        }

        AddUpperPairs(1, 3m, 5m, 2m);
        AddUpperPairs(2, 3m, 6m, 2m);
        AddUpperPairs(3, 0.1429m, 0.1111m, 0.25m);

        await db.SaveChangesAsync();

        var groupService = new GroupAHPService(db, new AHPCalculationService());
        var ws = await groupService.GetGroupWorkspaceAsync(1, 1);

        ws.Assignments.Should().HaveCount(3);
        var exp1Vm = ws.Assignments.Single(a => a.UserId == 1);
        var rogueVm = ws.Assignments.Single(a => a.UserId == 3);

        exp1Vm.BiasAlertLevel.Should().NotBe("High Divergence");
        rogueVm.BiasAlertLevel.Should().Be("High Divergence");
        rogueVm.ConsensusDivergenceIndex.Should().BeGreaterThanOrEqualTo(Math.Log(2.5));
        rogueVm.ExtremeJudgmentPercent.Should().BeGreaterThan(50.0);
        rogueVm.BiasDiagnosticNote.Should().Contain("RMS log-divergence");
    }
}
