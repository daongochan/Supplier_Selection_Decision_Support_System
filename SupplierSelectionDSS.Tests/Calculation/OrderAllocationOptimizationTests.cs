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

    [Fact]
    public void Solve_Budget9M_Step001_MustNotViolateBudgetAfterRounding()
    {
        var request = new OrderAllocationRequest
        {
            TotalDemand = 100.0,
            MaxSupplierSharePercent = 100.0,
            BudgetCeiling = 9_000_000.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput
                {
                    SupplierId = 1,
                    SupplierCode = "S1",
                    SupplierName = "High CC Vendor",
                    RankNo = 1,
                    ClosenessCoefficient = 0.9,
                    UnitPrice = 100_000.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 100.0
                },
                new OrderAllocationSupplierInput
                {
                    SupplierId = 2,
                    SupplierCode = "S2",
                    SupplierName = "Budget Vendor",
                    RankNo = 2,
                    ClosenessCoefficient = 0.5,
                    UnitPrice = 70_000.0,
                    MinQuantity = 0.0,
                    MaxCapacity = 100.0
                }
            }
        };

        var result = _service.Solve(request);

        result.IsFeasible.Should().BeTrue();
        result.Allocations[0].AllocatedQuantity.Should().Be(66.66);
        result.Allocations[1].AllocatedQuantity.Should().Be(33.34);
        result.TotalProcurementCost.Should().Be(8_999_800.0);
        result.TotalProcurementCost.Should().BeLessThanOrEqualTo(9_000_000.0);
        result.Allocations.Sum(a => a.AllocatedQuantity).Should().Be(100.0);
        result.Allocations.Sum(a => a.AllocatedQuantity * a.UnitPrice).Should().BeLessThanOrEqualTo(9_000_000.0);
    }

    [Fact]
    public void Solve_DuplicateSupplierIds_With50PercentCap_MustBeRejected()
    {
        var request = new OrderAllocationRequest
        {
            TotalDemand = 100.0,
            MaxSupplierSharePercent = 50.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput
                {
                    SupplierId = 7,
                    SupplierCode = "DUP-07",
                    SupplierName = "Duplicate Vendor",
                    RankNo = 1,
                    ClosenessCoefficient = 0.9,
                    UnitPrice = 100.0,
                    MaxCapacity = 100.0
                },
                new OrderAllocationSupplierInput
                {
                    SupplierId = 7,
                    SupplierCode = "DUP-07",
                    SupplierName = "Duplicate Vendor",
                    RankNo = 1,
                    ClosenessCoefficient = 0.9,
                    UnitPrice = 100.0,
                    MaxCapacity = 100.0
                }
            }
        };

        var result = _service.Solve(request);
        result.IsFeasible.Should().BeFalse("duplicate supplier entries must be rejected so diversification caps and HHI cannot be bypassed");
        result.SolverStatus.Should().Be("InvalidInput");
    }

    [Fact]
    public void Solve_DuplicateNormalizedSupplierCode_WithDistinctIds_MustBeRejected()
    {
        var request = new OrderAllocationRequest
        {
            TotalDemand = 100.0,
            MaxSupplierSharePercent = 50.0,
            Suppliers =
            {
                new OrderAllocationSupplierInput { SupplierId = 10, SupplierCode = " sup-dup ", ClosenessCoefficient = 0.85, UnitPrice = 100.0, MaxCapacity = 100.0 },
                new OrderAllocationSupplierInput { SupplierId = 11, SupplierCode = "SUP-DUP", ClosenessCoefficient = 0.80, UnitPrice = 95.0, MaxCapacity = 100.0 }
            }
        };

        var result = _service.Solve(request);

        result.IsFeasible.Should().BeFalse();
        result.SolverStatus.Should().Be("InvalidInput");
        result.InfeasibilityReason.Should().Contain("Duplicate");
    }

    [Fact]
    public void Solve_RequireIntegerQuantities_EnforcesWholeUnitsAndRejectsFractionalDemand()
    {
        var intRequest = new OrderAllocationRequest
        {
            TotalDemand = 100.0,
            MaxSupplierSharePercent = 100.0,
            BudgetCeiling = 9_000_000.0,
            RequireIntegerQuantities = true,
            Suppliers =
            {
                new OrderAllocationSupplierInput { SupplierId = 1, SupplierCode = "S1", RankNo = 1, ClosenessCoefficient = 0.9, UnitPrice = 100_000.0, MaxCapacity = 100.0 },
                new OrderAllocationSupplierInput { SupplierId = 2, SupplierCode = "S2", RankNo = 2, ClosenessCoefficient = 0.5, UnitPrice = 70_000.0, MaxCapacity = 100.0 }
            }
        };

        var intResult = _service.Solve(intRequest);

        intResult.IsFeasible.Should().BeTrue();
        intResult.SolverStatus.Should().Be("Optimal");
        intResult.QuantityStepUsed.Should().Be(1m);
        intResult.Allocations[0].AllocatedQuantity.Should().Be(66.0);
        intResult.Allocations[1].AllocatedQuantity.Should().Be(34.0);
        intResult.TotalProcurementCost.Should().Be(8_980_000.0);

        var badDemandRequest = new OrderAllocationRequest
        {
            TotalDemand = 100.5,
            RequireIntegerQuantities = true,
            Suppliers =
            {
                new OrderAllocationSupplierInput { SupplierId = 1, SupplierCode = "S1", ClosenessCoefficient = 0.8, MaxCapacity = 200.0 }
            }
        };

        var badDemandResult = _service.Solve(badDemandRequest);
        badDemandResult.IsFeasible.Should().BeFalse();
        badDemandResult.SolverStatus.Should().Be("InvalidInput");
    }

    [Fact]
    public void Solve_WithBudgetAndUnverifiedOrZeroUnitPrice_MustBeRejected_AndDefaultOmitsUnverifiedPrices()
    {
        var decisionWithoutPrice = new DecisionResultViewModel
        {
            BatchId = 22,
            Ranking =
            {
                new DecisionRankingViewModel { SupplierId = 1, SupplierCode = "S1", SupplierName = "One", RankNo = 1, ClosenessCoefficient = 0.8m },
                new DecisionRankingViewModel { SupplierId = 2, SupplierCode = "S2", SupplierName = "Two", RankNo = 2, ClosenessCoefficient = 0.6m }
            },
            WhatIfData = new DecisionWhatIfPayloadViewModel
            {
                Criteria = { new DecisionWhatIfCriterionViewModel { CriteriaId = 1, CriteriaCode = "Q01", CriteriaName = "Quality Rating", CriteriaType = CriteriaType.Benefit, BaseWeight = 1.0 } },
                Suppliers =
                {
                    new DecisionWhatIfSupplierViewModel { SupplierId = 1, Scores = { 9.0 } },
                    new DecisionWhatIfSupplierViewModel { SupplierId = 2, Scores = { 7.5 } }
                }
            }
        };

        var defaultReq = _service.BuildDefaultRequest(decisionWithoutPrice);
        defaultReq.BudgetCeiling.Should().BeNull();
        defaultReq.Suppliers.Should().OnlyContain(s => !s.HasVerifiedUnitPrice && s.UnitPrice == 0.0);

        defaultReq.BudgetCeiling = 50_000.0;
        var rejected = _service.Solve(defaultReq);
        rejected.IsFeasible.Should().BeFalse();
        rejected.SolverStatus.Should().Be("InvalidInput");
        rejected.InfeasibilityReason.Should().Contain("verified positive unit price");
    }

    [Fact]
    public void Solve_1000RandomCases_MatchesExhaustiveDiscreteOracleWithZeroViolations()
    {
        var rng = new Random(20261215);
        var feasibleCount = 0;
        var infeasibleCount = 0;

        for (var trial = 0; trial < 1000; trial++)
        {
            var m = rng.Next(2, 4); // 2 or 3 suppliers for fast exact enumeration
            var step = rng.NextDouble() < 0.5 ? 1.0m : 0.5m;
            var totalSteps = rng.Next(6, 17);
            var demandDec = totalSteps * step;
            var sharePct = rng.Next(4, 11) * 10.0; // 40%..100%
            var shareCapDec = ((decimal)sharePct / 100m) * demandDec;

            var cc = new double[m];
            var prices = new double[m];
            var leads = new double[m];
            var mins = new double[m];
            var caps = new double[m];

            var req = new OrderAllocationRequest
            {
                TotalDemand = (double)demandDec,
                MaxSupplierSharePercent = sharePct,
                QuantityStep = step
            };

            for (var i = 0; i < m; i++)
            {
                cc[i] = Math.Round(0.25 + rng.NextDouble() * 0.70, 4);
                prices[i] = rng.Next(20, 151);
                leads[i] = rng.Next(2, 21);
                var minSteps = rng.Next(0, 3);
                var capSteps = minSteps + rng.Next(1, totalSteps + 2);
                mins[i] = (double)(minSteps * step);
                caps[i] = (double)(capSteps * step);

                req.Suppliers.Add(new OrderAllocationSupplierInput
                {
                    SupplierId = i + 1,
                    SupplierCode = $"RAND-{trial}-{i + 1}",
                    SupplierName = $"Random Supplier {i + 1}",
                    RankNo = i + 1,
                    ClosenessCoefficient = cc[i],
                    UnitPrice = prices[i],
                    HasVerifiedUnitPrice = true,
                    LeadTimeDays = leads[i],
                    MinQuantity = mins[i],
                    MaxCapacity = caps[i]
                });
            }

            if (rng.NextDouble() < 0.65)
            {
                req.BudgetCeiling = Math.Round((double)demandDec * (45.0 + rng.NextDouble() * 85.0), 2);
            }

            if (rng.NextDouble() < 0.50)
            {
                req.MaxWeightedLeadTime = Math.Round(6.0 + rng.NextDouble() * 12.0, 2);
            }

            // Brute-force oracle over all discrete vectors k summing to totalSteps
            var bruteBestTvp = -1m;
            var bruteFeasible = false;
            var budgetDec = req.BudgetCeiling.HasValue ? (decimal?)Convert.ToDecimal(req.BudgetCeiling.Value) : null;
            var maxLeadDec = req.MaxWeightedLeadTime.HasValue ? (decimal?)Convert.ToDecimal(req.MaxWeightedLeadTime.Value) : null;

            void CheckOracle(long[] k)
            {
                decimal tvp = 0m, exactCost = 0m, roundedCost = 0m, leadSum = 0m;
                for (var i = 0; i < m; i++)
                {
                    var q = k[i] * step;
                    if (q < (decimal)mins[i] || q > (decimal)caps[i] || q > shareCapDec)
                    {
                        return;
                    }

                    var cD = Convert.ToDecimal(cc[i]);
                    var pD = Convert.ToDecimal(prices[i]);
                    var lD = Convert.ToDecimal(leads[i]);
                    tvp += q * cD;
                    var lc = q * pD;
                    exactCost += lc;
                    roundedCost += Math.Round(lc, 2, MidpointRounding.AwayFromZero);
                    leadSum += q * lD;
                }

                if (budgetDec.HasValue && (exactCost > budgetDec.Value || roundedCost > budgetDec.Value))
                {
                    return;
                }

                if (maxLeadDec.HasValue && leadSum > maxLeadDec.Value * demandDec)
                {
                    return;
                }

                if (!bruteFeasible || tvp > bruteBestTvp)
                {
                    bruteFeasible = true;
                    bruteBestTvp = tvp;
                }
            }

            if (m == 2)
            {
                for (long k0 = 0; k0 <= totalSteps; k0++)
                {
                    CheckOracle(new[] { k0, totalSteps - k0 });
                }
            }
            else
            {
                for (long k0 = 0; k0 <= totalSteps; k0++)
                {
                    for (long k1 = 0; k1 <= totalSteps - k0; k1++)
                    {
                        CheckOracle(new[] { k0, k1, totalSteps - k0 - k1 });
                    }
                }
            }

            var actual = _service.Solve(req);
            actual.IsFeasible.Should().Be(bruteFeasible, $"trial {trial} feasibility must match exhaustive oracle");

            if (bruteFeasible)
            {
                feasibleCount++;
                actual.SolverStatus.Should().Be("Optimal", $"trial {trial} small instance must reach Optimal");
                var actualSumQ = actual.Allocations.Sum(a => Convert.ToDecimal(a.AllocatedQuantity));
                actualSumQ.Should().Be(demandDec);

                foreach (var a in actual.Allocations)
                {
                    var qDec = Convert.ToDecimal(a.AllocatedQuantity);
                    (qDec % step).Should().Be(0m);
                    qDec.Should().BeGreaterThanOrEqualTo((decimal)a.MinQuantity);
                    qDec.Should().BeLessThanOrEqualTo((decimal)a.MaxCapacity);
                    qDec.Should().BeLessThanOrEqualTo(shareCapDec);
                }

                if (req.BudgetCeiling.HasValue)
                {
                    actual.TotalProcurementCost.Should().BeLessThanOrEqualTo(req.BudgetCeiling.Value);
                }

                if (req.MaxWeightedLeadTime.HasValue)
                {
                    var exactLeadSum = actual.Allocations.Sum(a => Convert.ToDecimal(a.AllocatedQuantity) * Convert.ToDecimal(a.LeadTimeDays));
                    exactLeadSum.Should().BeLessThanOrEqualTo(maxLeadDec!.Value * demandDec);
                }

                var expectedRoundedTvp = (double)Math.Round(bruteBestTvp, 4, MidpointRounding.AwayFromZero);
                actual.TotalValueOfPurchasing.Should().BeApproximately(expectedRoundedTvp, 1e-4, $"trial {trial} must match optimal TVP");
            }
            else
            {
                infeasibleCount++;
                actual.SolverStatus.Should().Be("Infeasible");
            }
        }

        feasibleCount.Should().BeGreaterThan(100);
        infeasibleCount.Should().BeGreaterThan(50);
    }
}
