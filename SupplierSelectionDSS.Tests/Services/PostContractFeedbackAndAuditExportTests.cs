using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Infrastructure.Webhooks;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class PostContractFeedbackAndAuditExportTests : IDisposable
{
    private readonly ApplicationDbContext _context;

    public PostContractFeedbackAndAuditExportTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("Phase4PostContractAudit_" + Guid.NewGuid())
            .Options;
        _context = new ApplicationDbContext(options);
    }

    public void Dispose() => _context.Dispose();

    [Fact]
    public async Task RecordReviewAsync_OnCompletedBatch_PersistsComputesKpiAndDispatchesWebhook()
    {
        var user = new User
        {
            UserId = 1,
            Username = "manager1",
            PasswordHash = "hash",
            FullName = "Procurement Manager",
            Role = UserRole.Manager,
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var group = new ProductGroup
        {
            GroupId = 1,
            GroupCode = "GRP-01",
            GroupName = "Industrial Parts",
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var supplier = new Supplier
        {
            SupplierId = 11,
            SupplierCode = "SUP-11",
            SupplierName = "Delta Precision",
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var batch = new EvaluationBatch
        {
            BatchId = 101,
            BatchCode = "EB-2026-101",
            BatchName = "Q4 Strategic Sourcing",
            GroupId = 1,
            Status = BatchStatus.Completed,
            CreatedBy = 1,
            CreatedAt = DateTime.UtcNow.AddDays(-7),
            CompletedAt = DateTime.UtcNow.AddDays(-1)
        };
        batch.Suppliers.Add(supplier);

        _context.Users.Add(user);
        _context.ProductGroups.Add(group);
        _context.Suppliers.Add(supplier);
        _context.EvaluationBatches.Add(batch);
        await _context.SaveChangesAsync();

        var finalApproval = new Approval
        {
            BatchId = 101,
            SelectedSupplierId = 11,
            ApprovedBy = 1,
            ApprovalDate = DateTime.UtcNow.AddDays(-1),
            Notes = "Approved Delta Precision",
            Status = ApprovalStatus.Approved,
            IsFinal = true
        };
        _context.Approvals.Add(finalApproval);
        await _context.SaveChangesAsync();

        var webhookMock = new Mock<IWebhookDispatcher>();
        var svc = new PostContractReviewService(_context, webhookMock.Object);

        var delivery = await svc.ConfirmContractDeliveryAsync(
            101,
            new ContractAwardDeliveryInputModel
            {
                SupplierId = 11,
                ContractReference = "PO-2026-101",
                DeliveryPeriod = "2026-Q4",
                EvidenceSource = "ERP GRN #101",
                AwardedQuantity = 100m
            },
            confirmedByUserId: 1);

        var result = await svc.RecordReviewAsync(
            101,
            new PostContractReviewInputModel
            {
                DeliveryId = delivery.DeliveryId,
                SupplierId = 11,
                ReviewPeriod = "2026-Q4",
                EvidenceReference = "GRN-2026-101 / QAR-01",
                ClientRequestId = "REQ-101-Q4",
                OnTimeDeliveryRate = 96m,
                QualityAcceptanceRate = 98m,
                PriceComplianceRate = 100m,
                ServiceResponsivenessScore = 9.0m,
                ReviewNotes = "Zero defects across first two quarterly shipments."
            },
            userId: 1);

        // 0.35*96 + 0.35*98 + 0.20*100 + 0.10*90 = 33.6 + 34.3 + 20.0 + 9.0 = 96.9
        result.OverallKpiScore.Should().Be(96.90m);
        result.ReviewerName.Should().Be("Procurement Manager");
        result.SupplierCode.Should().Be("SUP-11");
        result.IsVerified.Should().BeTrue();
        result.DeliveryId.Should().Be(delivery.DeliveryId);

        webhookMock.Verify(
            w => w.DispatchAsync(
                "post_contract.reviewed",
                It.IsAny<object>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        var byBatch = await svc.GetReviewsForBatchAsync(101);
        byBatch.SchemaAvailable.Should().BeTrue();
        byBatch.Items.Should().HaveCount(1);

        var bySupplier = await svc.GetReviewsForSupplierAsync(11);
        bySupplier.SchemaAvailable.Should().BeTrue();
        bySupplier.Items.Should().HaveCount(1);
    }

    [Fact]
    public async Task RecordReviewAsync_OnNonCompletedBatch_ThrowsBusinessRuleException()
    {
        var user = new User
        {
            UserId = 2,
            Username = "admin2",
            PasswordHash = "hash",
            FullName = "Admin Two",
            Role = UserRole.Administrator,
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var group = new ProductGroup
        {
            GroupId = 2,
            GroupCode = "GRP-02",
            GroupName = "Fasteners",
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var supplier = new Supplier
        {
            SupplierId = 12,
            SupplierCode = "SUP-12",
            SupplierName = "Echo Bolts",
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        var evaluatingBatch = new EvaluationBatch
        {
            BatchId = 102,
            BatchCode = "EB-2026-102",
            BatchName = "Active Evaluating Batch",
            GroupId = 2,
            Status = BatchStatus.Evaluating,
            CreatedBy = 2,
            CreatedAt = DateTime.UtcNow
        };
        evaluatingBatch.Suppliers.Add(supplier);

        _context.Users.Add(user);
        _context.ProductGroups.Add(group);
        _context.Suppliers.Add(supplier);
        _context.EvaluationBatches.Add(evaluatingBatch);
        await _context.SaveChangesAsync();

        var svc = new PostContractReviewService(_context);

        var act = async () => await svc.RecordReviewAsync(
            102,
            new PostContractReviewInputModel { SupplierId = 12 },
            userId: 2);

        await act.Should().ThrowAsync<BusinessRuleException>()
            .WithMessage("*Completed*");
    }

    [Fact]
    public void EvaluateRisk_ClosedLoopPostContractFeedback_AdjustsScoreUpAndDown()
    {
        var riskSvc = new SupplierRiskScoringService();

        SupplierScorecardViewModel BuildModerateBaseline(int reviewCount, decimal? avgKpi) => new()
        {
            SupplierId = 50,
            SupplierCode = "SUP-50",
            SupplierName = "Closed Loop Supplier",
            RankedBatchCount = 3,
            ApprovedWinsCount = 1,
            TrendPoints =
            {
                new SupplierScorecardTrendPoint { BatchId = 1, ClosenessCoefficient = 0.62m },
                new SupplierScorecardTrendPoint { BatchId = 2, ClosenessCoefficient = 0.59m },
                new SupplierScorecardTrendPoint { BatchId = 3, ClosenessCoefficient = 0.56m }
            },
            CriterionBenchmarks =
            {
                new SupplierCriterionBenchmark { CriteriaCode = "C01", CriteriaName = "Delivery", Standing = "Needs Attention", DeltaVsPeerPercent = -12.0 }
            },
            PostContractReviewCount = reviewCount,
            AveragePostContractKpi = avgKpi
        };

        var baseline = BuildModerateBaseline(0, null);
        riskSvc.EvaluateRisk(baseline);

        var strongPostContract = BuildModerateBaseline(2, 98.0m);
        riskSvc.EvaluateRisk(strongPostContract);

        var weakPostContract = BuildModerateBaseline(2, 50.0m);
        riskSvc.EvaluateRisk(weakPostContract);

        strongPostContract.RiskScore.Should().BeLessThan(baseline.RiskScore);
        strongPostContract.StrengthHighlights.Should().Contain(h => h.Contains("Post-contract", StringComparison.OrdinalIgnoreCase));

        weakPostContract.RiskScore.Should().BeGreaterThan(baseline.RiskScore);
        weakPostContract.RiskDrivers.Should().Contain(d => d.Contains("Post-contract", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AuditLogService_DateFilteringAndExportSanitizeFormulaInjectionAndSecrets()
    {
        var user = new User
        {
            UserId = 7,
            Username = "auditor",
            PasswordHash = "hash",
            FullName = "Chief Auditor",
            Role = UserRole.Administrator,
            Status = "Active",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.Add(user);

        _context.AuditLogs.AddRange(
            new AuditLog
            {
                LogId = 1,
                UserId = 7,
                ActionType = AuditActions.CreateBatch,
                TargetTable = "EvaluationBatches",
                TargetId = 1,
                ActionTime = new DateTime(2026, 11, 10, 8, 30, 0, DateTimeKind.Utc),
                Description = "Historical entry outside December range"
            },
            new AuditLog
            {
                LogId = 2,
                UserId = 7,
                ActionType = AuditActions.ExportAuditLogs,
                TargetTable = "AuditLogs",
                TargetId = 2,
                OldValue = "{\"password\": \"SuperSecret123\", \"apiKey\": \"xyz\"}",
                NewValue = "=CMD|'/C calc'!A0",
                ActionTime = new DateTime(2026, 12, 14, 14, 15, 0, DateTimeKind.Utc),
                Description = "@SUM(1+1) malicious description"
            });
        await _context.SaveChangesAsync();

        var auditSvc = new AuditLogService(_context);

        var decSearch = await auditSvc.SearchAsync(
            keyword: null,
            actionType: "All",
            userId: null,
            pageNumber: 1,
            pageSize: 15,
            fromDate: new DateTime(2026, 12, 1),
            toDate: new DateTime(2026, 12, 15));

        decSearch.Logs.Should().ContainSingle();
        decSearch.Logs[0].LogId.Should().Be(2);
        decSearch.Logs[0].OldValue.Should().NotContain("SuperSecret123");
        decSearch.Logs[0].OldValue.Should().Contain("********");

        AuditLogService.SanitizeSpreadsheetCell("=1+1").Should().Be("'=1+1");
        AuditLogService.SanitizeSpreadsheetCell("+CMD()").Should().Be("'+CMD()");
        AuditLogService.SanitizeSpreadsheetCell("-2+3").Should().Be("'-2+3");
        AuditLogService.SanitizeSpreadsheetCell("@SUM(A1)").Should().Be("'@SUM(A1)");
        AuditLogService.SanitizeSpreadsheetCell("\t=1").Should().Be("'\t=1");

        var exported = await auditSvc.ExportLogsAsync(
            keyword: null,
            actionType: "All",
            userId: null,
            fromDate: new DateTime(2026, 12, 1),
            toDate: new DateTime(2026, 12, 15));

        var csvBytes = AuditLogService.BuildCsvBytes(exported);
        var csvText = System.Text.Encoding.UTF8.GetString(csvBytes);
        csvText.Should().Contain("'@SUM(1+1) malicious description");
        csvText.Should().Contain("'=CMD|'/C calc'!A0");
        csvText.Should().NotContain("SuperSecret123");

        var xlsxBytes = AuditLogService.BuildExcelBytes(exported);
        using var ms = new MemoryStream(xlsxBytes);
        using var wb = new XLWorkbook(ms);
        var ws = wb.Worksheet("Audit Logs");
        ws.Cell(2, 8).DataType.Should().Be(XLDataType.Text);
        ws.Cell(2, 8).HasFormula.Should().BeFalse();
        ws.Cell(2, 8).Style.IncludeQuotePrefix.Should().BeTrue();
        ws.Cell(2, 8).GetString().Should().Be("@SUM(1+1) malicious description");

        ws.Cell(2, 10).DataType.Should().Be(XLDataType.Text);
        ws.Cell(2, 10).HasFormula.Should().BeFalse();
        ws.Cell(2, 10).Style.IncludeQuotePrefix.Should().BeTrue();
        ws.Cell(2, 10).GetString().Should().Be("=CMD|'/C calc'!A0");

        ws.Cell(2, 9).GetString().Should().NotContain("SuperSecret123");
    }
}
