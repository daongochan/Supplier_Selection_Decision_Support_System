using FluentAssertions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Calculation;

public class OrderAllocationOptimizationTests
{
    private readonly OrderAllocationService _service = new();

    [Fact]
    public void Solve_DiversificationCap60Percent_SplitsDemandAcrossTopSuppliers()
    {
        var request = new OrderAllocationRequest
        {
            TotalDemand = 1000.0,
            MaxSupplierSharePercent = 60.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput
                {
                    SupplierId = 1,
                    SupplierCode = "SUP-01",
                    SupplierName = "Alpha Precision",
                    RankNo = 1,
                    ClosenessCoefficient = 0.85,
                    UnitPrice = 120.0,
                    LeadTimeDays = 8.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 900.0
                },
                new OrderAllocationSupplierInput
                {
                    SupplierId = 2,
                    SupplierCode = "SUP-02",
                    SupplierName = "Beta Components",
                    RankNo = 2,
                    ClosenessCoefficient = 0.70,
                    UnitPrice = 110.0,
                    LeadTimeDays = 10.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 900.0
                },
                new OrderAllocationSupplierInput
                {
                    SupplierId = 3,
                    SupplierCode = "SUP-03",
                    SupplierName = "Gamma Materials",
                    RankNo = 3,
                    ClosenessCoefficient = 0.55,
                    UnitPrice = 95.0,
                    LeadTimeDays = 12.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 900.0
                }
            }
        };

        var result = _service.Solve(request);

        result.IsFeasible.Should().BeTrue();
        result.Allocations.Should().HaveCount(3);
        result.Allocations[0].AllocatedQuantity.Should().Be(600.0);
        result.Allocations[0].BindingStatus.Should().Be("Diversification Cap");
        result.Allocations[1].AllocatedQuantity.Should().Be(400.0);
        result.Allocations[2].AllocatedQuantity.Should().Be(0.0);
        result.Allocations[2].BindingStatus.Should().Be("Not Awarded");
        result.ActiveSuppliersAwarded.Should().Be(2);
        result.HerfindahlHirschmanIndex.Should().Be(5200.0); // 60^2 + 40^2
        result.ConcentrationBand.Should().Be("Moderate Concentration");
        result.TotalValueOfPurchasing.Should().BeApproximately(790.0, 1e-3);
    }

    [Fact]
    public void Solve_WithActiveBudgetCeiling_ShiftsVolumeToLowerPriceSupplier()
    {
        var request = new OrderAllocationRequest
        {
            TotalDemand = 1000.0,
            MaxSupplierSharePercent = 70.0,
            BudgetCeiling = 110000.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput
                {
                    SupplierId = 1,
                    SupplierCode = "SUP-01",
                    SupplierName = "Premium High-Price",
                    RankNo = 1,
                    ClosenessCoefficient = 0.90,
                    UnitPrice = 150.0,
                    LeadTimeDays = 7.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 1000.0
                },
                new OrderAllocationSupplierInput
                {
                    SupplierId = 2,
                    SupplierCode = "SUP-02",
                    SupplierName = "Balanced Value",
                    RankNo = 2,
                    ClosenessCoefficient = 0.65,
                    UnitPrice = 90.0,
                    LeadTimeDays = 9.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 1000.0
                }
            }
        };

        var result = _service.Solve(request);

        result.IsFeasible.Should().BeTrue();
        result.TotalProcurementCost.Should().BeLessThanOrEqualTo(110000.01);
        result.Allocations[0].AllocatedQuantity.Should().BeApproximately(333.33, 0.02);
        result.Allocations[1].AllocatedQuantity.Should().BeApproximately(666.67, 0.02);
        result.CostDeltaVsSingleSource.Should().BeNegative();
    }

    [Fact]
    public void Solve_WithMaxWeightedLeadTimeConstraint_RespectsLeadTimeLimit()
    {
        var request = new OrderAllocationRequest
        {
            TotalDemand = 1000.0,
            MaxSupplierSharePercent = 80.0,
            MaxWeightedLeadTime = 8.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput
                {
                    SupplierId = 1,
                    SupplierCode = "SUP-SLOW",
                    SupplierName = "Slow Premium",
                    RankNo = 1,
                    ClosenessCoefficient = 0.88,
                    UnitPrice = 100.0,
                    LeadTimeDays = 14.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 1000.0
                },
                new OrderAllocationSupplierInput
                {
                    SupplierId = 2,
                    SupplierCode = "SUP-FAST",
                    SupplierName = "Fast Backup",
                    RankNo = 2,
                    ClosenessCoefficient = 0.70,
                    UnitPrice = 105.0,
                    LeadTimeDays = 5.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 1000.0
                }
            }
        };

        var result = _service.Solve(request);

        result.IsFeasible.Should().BeTrue();
        result.WeightedAverageLeadTime.Should().NotBeNull();
        result.WeightedAverageLeadTime!.Value.Should().BeLessThanOrEqualTo(8.01);
        result.Allocations[0].AllocatedQuantity.Should().BeApproximately(333.33, 0.02);
        result.Allocations[1].AllocatedQuantity.Should().BeApproximately(666.67, 0.02);
    }

    [Fact]
    public void Solve_InfeasibleConstraints_ReturnsDiagnosticReason()
    {
        var capacityShort = new OrderAllocationRequest
        {
            TotalDemand = 1000.0,
            MaxSupplierSharePercent = 40.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput { SupplierId = 1, ClosenessCoefficient = 0.8, MaxCapacity = 1000.0 },
                new OrderAllocationSupplierInput { SupplierId = 2, ClosenessCoefficient = 0.6, MaxCapacity = 1000.0 }
            }
        };

        var capResult = _service.Solve(capacityShort);
        capResult.IsFeasible.Should().BeFalse();
        capResult.InfeasibilityReason.Should().Contain("Combined effective supplier capacity");

        var budgetTooLow = new OrderAllocationRequest
        {
            TotalDemand = 500.0,
            MaxSupplierSharePercent = 100.0,
            BudgetCeiling = 10000.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput { SupplierId = 1, ClosenessCoefficient = 0.8, UnitPrice = 40.0, MinQuantity = 300.0, MaxCapacity = 500.0 },
                new OrderAllocationSupplierInput { SupplierId = 2, ClosenessCoefficient = 0.7, UnitPrice = 30.0, MinQuantity = 0.0, MaxCapacity = 500.0 }
            }
        };

        var budgetResult = _service.Solve(budgetTooLow);
        budgetResult.IsFeasible.Should().BeFalse();
        budgetResult.InfeasibilityReason.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Solve_SingleSupplier100Percent_YieldsMaxConcentrationHhi()
    {
        var request = new OrderAllocationRequest
        {
            TotalDemand = 500.0,
            MaxSupplierSharePercent = 100.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput
                {
                    SupplierId = 10,
                    SupplierCode = "SOLO-01",
                    SupplierName = "Sole Vendor",
                    RankNo = 1,
                    ClosenessCoefficient = 0.82,
                    UnitPrice = 50.0,
                    MaxCapacity = 500.0
                }
            }
        };

        var result = _service.Solve(request);

        result.IsFeasible.Should().BeTrue();
        result.HerfindahlHirschmanIndex.Should().Be(10000.0);
        result.ConcentrationBand.Should().Be("High Concentration");
        result.TvpRetentionPercent.Should().Be(100.0);
        result.ActiveSuppliersAwarded.Should().Be(1);
    }

    [Fact]
    public void BuildDefaultRequest_ExtractsPriceAndLeadTimeFromWhatIfMatrix()
    {
        var decision = new DecisionResultViewModel
        {
            BatchId = 10,
            Ranking =
            {
                new DecisionRankingViewModel { SupplierId = 1, SupplierCode = "S1", SupplierName = "One", RankNo = 1, ClosenessCoefficient = 0.84m },
                new DecisionRankingViewModel { SupplierId = 2, SupplierCode = "S2", SupplierName = "Two", RankNo = 2, ClosenessCoefficient = 0.62m }
            },
            WhatIfData = new DecisionWhatIfPayloadViewModel
            {
                Criteria =
                {
                    new DecisionWhatIfCriterionViewModel { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, BaseWeight = 0.4 },
                    new DecisionWhatIfCriterionViewModel { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Delivery Lead Time", CriteriaType = CriteriaType.Cost, BaseWeight = 0.3 },
                    new DecisionWhatIfCriterionViewModel { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Quality Score", CriteriaType = CriteriaType.Benefit, BaseWeight = 0.3 }
                },
                Suppliers =
                {
                    new DecisionWhatIfSupplierViewModel { SupplierId = 1, Scores = { 125.5, 6.0, 9.2 } },
                    new DecisionWhatIfSupplierViewModel { SupplierId = 2, Scores = { 108.0, 11.5, 8.1 } }
                }
            }
        };

        var req = _service.BuildDefaultRequest(decision);

        req.TotalDemand.Should().Be(1000.0);
        req.MaxSupplierSharePercent.Should().Be(60.0);
        req.Suppliers.Should().HaveCount(2);
        req.Suppliers[0].UnitPrice.Should().Be(125.5);
        req.Suppliers[0].LeadTimeDays.Should().Be(6.0);
        req.Suppliers[1].UnitPrice.Should().Be(108.0);
        req.Suppliers[1].LeadTimeDays.Should().Be(11.5);
    }
}
