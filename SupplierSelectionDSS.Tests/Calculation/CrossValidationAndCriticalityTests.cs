using FluentAssertions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Calculation;

public class CrossValidationAndCriticalityTests
{
    private static DecisionWhatIfPayloadViewModel BuildSamplePayload()
    {
        return new DecisionWhatIfPayloadViewModel
        {
            Criteria = new List<DecisionWhatIfCriterionViewModel>
            {
                new() { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, BaseWeight = 0.40 },
                new() { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, BaseWeight = 0.35 },
                new() { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Lead Time", CriteriaType = CriteriaType.Cost, BaseWeight = 0.25 }
            },
            Suppliers = new List<DecisionWhatIfSupplierViewModel>
            {
                new() { SupplierId = 1, SupplierCode = "SUP01", SupplierName = "Alpha", Scores = new List<double> { 220, 9.2, 10 } },
                new() { SupplierId = 2, SupplierCode = "SUP02", SupplierName = "Beta", Scores = new List<double> { 175, 7.8, 16 } },
                new() { SupplierId = 3, SupplierCode = "SUP03", SupplierName = "Gamma", Scores = new List<double> { 245, 8.6, 8 } }
            }
        };
    }

    private static double[] Perturb(double[] weights, int idx, double targetW)
    {
        var next = new double[weights.Length];
        next[idx] = targetW;
        var remBase = 1.0 - weights[idx];
        var remNew = 1.0 - targetW;
        for (var j = 0; j < weights.Length; j++)
        {
            if (j == idx) continue;
            next[j] = weights[j] * (remNew / remBase);
        }
        return next;
    }

    [Fact]
    public void CriticalThresholds_BisectionAccuratelyPinpointsTop1RankReversal()
    {
        var payload = BuildSamplePayload();
        var topsisCalc = new TOPSISCalculationService();
        var service = new McdmCrossValidationService(topsisCalc);

        var result = service.Analyze(payload);
        result.Should().NotBeNull();
        result!.MostCriticalCriterionCode.Should().NotBeNullOrEmpty();

        var matrix = new double[3, 3]
        {
            { 220, 9.2, 10 },
            { 175, 7.8, 16 },
            { 245, 8.6, 8 }
        };
        var baseWeights = new[] { 0.40, 0.35, 0.25 };
        var types = new[] { CriteriaType.Cost, CriteriaType.Benefit, CriteriaType.Cost };

        var baseline = topsisCalc.Calculate(matrix, baseWeights, types);
        var baselineTopIdx = Array.IndexOf(baseline.RankByIndex, 1);

        var reversingItems = result.CriticalThresholds
            .Where(t => t.UpperThresholdWeight.HasValue || t.LowerThresholdWeight.HasValue)
            .ToList();
        reversingItems.Should().NotBeEmpty();

        foreach (var item in reversingItems)
        {
            var critIdx = payload.Criteria.FindIndex(c => c.CriteriaCode == item.CriteriaCode);
            if (item.UpperThresholdWeight is double upperW)
            {
                var inside = topsisCalc.Calculate(matrix, Perturb(baseWeights, critIdx, Math.Max(0.001, upperW - 0.005)), types);
                inside.RankByIndex[baselineTopIdx].Should().Be(1);

                var outside = topsisCalc.Calculate(matrix, Perturb(baseWeights, critIdx, Math.Min(0.999, upperW + 0.005)), types);
                outside.RankByIndex[baselineTopIdx].Should().BeGreaterThan(1);
            }

            if (item.LowerThresholdWeight is double lowerW)
            {
                var inside = topsisCalc.Calculate(matrix, Perturb(baseWeights, critIdx, Math.Min(0.999, lowerW + 0.005)), types);
                inside.RankByIndex[baselineTopIdx].Should().Be(1);

                var outside = topsisCalc.Calculate(matrix, Perturb(baseWeights, critIdx, Math.Max(0.001, lowerW - 0.005)), types);
                outside.RankByIndex[baselineTopIdx].Should().BeGreaterThan(1);
            }
        }
    }

    [Fact]
    public void ShannonEntropy_ZeroVarianceColumn_ProducesZeroWeightWithoutNaN_AndRunsCrossValidation()
    {
        var payload = new DecisionWhatIfPayloadViewModel
        {
            Criteria = new List<DecisionWhatIfCriterionViewModel>
            {
                new() { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Fixed Fee", CriteriaType = CriteriaType.Cost, BaseWeight = 0.30 },
                new() { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, BaseWeight = 0.45 },
                new() { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Warranty", CriteriaType = CriteriaType.Benefit, BaseWeight = 0.25 }
            },
            Suppliers = new List<DecisionWhatIfSupplierViewModel>
            {
                new() { SupplierId = 1, SupplierCode = "S1", SupplierName = "One", Scores = new List<double> { 100, 90, 24 } },
                new() { SupplierId = 2, SupplierCode = "S2", SupplierName = "Two", Scores = new List<double> { 100, 75, 18 } },
                new() { SupplierId = 3, SupplierCode = "S3", SupplierName = "Three", Scores = new List<double> { 100, 82, 12 } }
            }
        };

        var service = new McdmCrossValidationService(new TOPSISCalculationService());
        var result = service.Analyze(payload);

        result.Should().NotBeNull();
        result!.WeightComparisons[0].EntropyWeight.Should().Be(0.0);
        result.WeightComparisons.Sum(w => w.EntropyWeight).Should().BeApproximately(1.0, 1e-6);
        result.SpearmanTopsisVsEntropy.Should().NotBe(double.NaN);
        result.KendallTopsisVsEntropy.Should().NotBe(double.NaN);
    }

    [Fact]
    public void VikorCompromiseConditions_AndRankCorrelationsWithTies()
    {
        // Clear advantage & stability
        var clearDm = new double[,]
        {
            { 100, 95, 5 },
            { 160, 70, 12 },
            { 190, 60, 18 },
            { 220, 50, 24 }
        };
        var clearRes = McdmCrossValidationService.CalculateVikor(clearDm, new[] { 0.4, 0.4, 0.2 }, new[] { "Cost", "Benefit", "Cost" }, 0.5);
        clearRes.C1AcceptableAdvantage.Should().BeTrue();
        clearRes.C2AcceptableStability.Should().BeTrue();
        clearRes.Items.Count(x => x.InCompromiseSet).Should().Be(1);
        clearRes.Items[0].InCompromiseSet.Should().BeTrue();

        // Near-tie failing C1 acceptable advantage -> multiple suppliers in compromise set
        var closeDm = new double[,]
        {
            { 100.0, 90.0 },
            { 100.5, 89.8 },
            { 150.0, 60.0 },
            { 180.0, 40.0 }
        };
        var closeRes = McdmCrossValidationService.CalculateVikor(closeDm, new[] { 0.5, 0.5 }, new[] { "Cost", "Benefit" }, 0.5);
        closeRes.C1AcceptableAdvantage.Should().BeFalse();
        closeRes.Items.Count(x => x.InCompromiseSet).Should().BeGreaterThanOrEqualTo(2);

        // Rank correlations: identical, reversed, and tied ranks
        McdmCrossValidationService.ComputeSpearmanRho(new[] { 1.0, 2.0, 3.0, 4.0 }, new[] { 10.0, 20.0, 30.0, 40.0 })
            .Should().BeApproximately(1.0, 1e-9);
        McdmCrossValidationService.ComputeKendallTauB(new[] { 1.0, 2.0, 3.0, 4.0 }, new[] { 40.0, 30.0, 20.0, 10.0 })
            .Should().BeApproximately(-1.0, 1e-9);

        var tiedX = new[] { 1.0, 2.0, 2.0, 4.0 };
        var tiedY = new[] { 1.0, 3.0, 2.0, 4.0 };
        McdmCrossValidationService.ComputeSpearmanRho(tiedX, tiedY).Should().BeGreaterThan(0.8);
        McdmCrossValidationService.ComputeKendallTauB(tiedX, tiedY).Should().BeApproximately(5.0 / Math.Sqrt(30.0), 1e-6);
    }
}
