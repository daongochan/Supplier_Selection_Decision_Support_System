using System.Text.Json;
using FluentAssertions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Calculation;

public class McdmBenchmarkParityTests
{
    private readonly AHPCalculationService _ahp = new();
    private readonly TOPSISCalculationService _topsis = new();

    private static JsonElement LoadBenchmarkRoot()
    {
        var baseDir = AppContext.BaseDirectory;
        var repoRoot = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", ".."));
        var jsonPath = Path.Combine(repoRoot, "tools", "verify", "mcdm_benchmarks.json");
        File.Exists(jsonPath).Should().BeTrue($"Benchmark JSON file must exist at {jsonPath}");
        var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        return doc.RootElement.Clone();
    }

    [Fact]
    public void Ahp_AllScenarios_MatchPythonReferenceJson()
    {
        var root = LoadBenchmarkRoot();

        // 1. ahp_consistent_3x3
        VerifyAhpScenario(
            root.GetProperty("ahp_consistent_3x3"),
            new double[,]
            {
                { 1.0, 2.0, 4.0 },
                { 0.5, 1.0, 2.0 },
                { 0.25, 0.5, 1.0 }
            });

        // 2. ahp_saaty_4x4
        VerifyAhpScenario(
            root.GetProperty("ahp_saaty_4x4"),
            new double[,]
            {
                { 1.0, 3.0, 5.0, 7.0 },
                { 1.0 / 3.0, 1.0, 3.0, 5.0 },
                { 1.0 / 5.0, 1.0 / 3.0, 1.0, 3.0 },
                { 1.0 / 7.0, 1.0 / 5.0, 1.0 / 3.0, 1.0 }
            });

        // 3. ahp_inconsistent_3x3
        VerifyAhpScenario(
            root.GetProperty("ahp_inconsistent_3x3"),
            new double[,]
            {
                { 1.0, 9.0, 1.0 },
                { 1.0 / 9.0, 1.0, 9.0 },
                { 1.0, 1.0 / 9.0, 1.0 }
            });

        // 4. ahp_2x2
        VerifyAhpScenario(
            root.GetProperty("ahp_2x2"),
            new double[,]
            {
                { 1.0, 3.0 },
                { 1.0 / 3.0, 1.0 }
            });
    }

    [Fact]
    public void Topsis_AllScenarios_MatchPythonReferenceJson()
    {
        var root = LoadBenchmarkRoot();

        // 1. topsis_3x4_benchmark
        VerifyTopsisScenario(
            root.GetProperty("topsis_3x4_benchmark"),
            new double[,]
            {
                { 250.0, 8.5, 14.0, 9.0 },
                { 200.0, 7.0, 21.0, 8.0 },
                { 300.0, 9.5, 7.0, 7.5 }
            },
            new[] { 0.35, 0.30, 0.20, 0.15 },
            new[] { "Cost", "Benefit", "Cost", "Benefit" });

        // 2. topsis_tie_1224
        VerifyTopsisScenario(
            root.GetProperty("topsis_tie_1224"),
            new double[,]
            {
                { 10.0, 100.0 },
                { 8.0, 150.0 },
                { 8.0, 150.0 },
                { 5.0, 250.0 }
            },
            new[] { 0.5, 0.5 },
            new[] { "Benefit", "Cost" });

        // 3. topsis_zero_column
        VerifyTopsisScenario(
            root.GetProperty("topsis_zero_column"),
            new double[,]
            {
                { 0.0, 8.0, 15.0 },
                { 0.0, 6.0, 20.0 },
                { 0.0, 9.0, 10.0 }
            },
            new[] { 0.2, 0.4, 0.4 },
            new[] { "Cost", "Benefit", "Cost" });

        // 4. topsis_identical_suppliers
        VerifyTopsisScenario(
            root.GetProperty("topsis_identical_suppliers"),
            new double[,]
            {
                { 10.0, 100.0 },
                { 10.0, 100.0 },
                { 10.0, 100.0 }
            },
            new[] { 0.5, 0.5 },
            new[] { "Benefit", "Cost" });
    }

    private void VerifyAhpScenario(JsonElement expected, double[,] matrix)
    {
        var actual = _ahp.Calculate(matrix);

        actual.N.Should().Be(expected.GetProperty("n").GetInt32());
        actual.IsConsistent.Should().Be(expected.GetProperty("is_consistent_gm").GetBoolean());
        actual.LambdaMax.Should().BeApproximately(expected.GetProperty("lambda_max_gm").GetDouble(), 1e-6);
        actual.CIValue.Should().BeApproximately(expected.GetProperty("ci_gm").GetDouble(), 1e-6);
        actual.RIValue.Should().BeApproximately(expected.GetProperty("ri").GetDouble(), 1e-6);
        actual.CRValue.Should().BeApproximately(expected.GetProperty("cr_gm").GetDouble(), 1e-6);

        var expectedWeights = expected.GetProperty("weights_geometric_mean").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        actual.Weights.Should().HaveCount(expectedWeights.Length);
        for (int i = 0; i < expectedWeights.Length; i++)
        {
            actual.Weights[i].Should().BeApproximately(expectedWeights[i], 1e-6);
        }
    }

    private void VerifyTopsisScenario(JsonElement expected, double[,] decisionMatrix, double[] weights, string[] criteriaTypes)
    {
        var actual = _topsis.Calculate(decisionMatrix, weights, criteriaTypes);

        var m = expected.GetProperty("m_suppliers").GetInt32();
        var n = expected.GetProperty("n_criteria").GetInt32();

        var expectedPis = expected.GetProperty("pis").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var expectedNis = expected.GetProperty("nis").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var expectedDPlus = expected.GetProperty("d_plus").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var expectedDMinus = expected.GetProperty("d_minus").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var expectedCc = expected.GetProperty("closeness_coefficients").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        var expectedRanks = expected.GetProperty("ranks").EnumerateArray().Select(x => x.GetInt32()).ToArray();

        for (int j = 0; j < n; j++)
        {
            actual.PISValues[j].Should().BeApproximately(expectedPis[j], 1e-6);
            actual.NISValues[j].Should().BeApproximately(expectedNis[j], 1e-6);
        }

        for (int i = 0; i < m; i++)
        {
            actual.Distances[i].DistanceToPIS.Should().BeApproximately(expectedDPlus[i], 1e-6);
            actual.Distances[i].DistanceToNIS.Should().BeApproximately(expectedDMinus[i], 1e-6);
            actual.Distances[i].ClosenessCoefficient.Should().BeApproximately(expectedCc[i], 1e-6);
            actual.RankByIndex[i].Should().Be(expectedRanks[i]);
        }
    }

    private static System.Text.Json.JsonDocument LoadPhase2BenchmarksDocument()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "tools", "verify", "mcdm_benchmarks.json");
            if (File.Exists(candidate))
            {
                return System.Text.Json.JsonDocument.Parse(File.ReadAllText(candidate));
            }
            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate tools/verify/mcdm_benchmarks.json from test output directory.");
    }

    [Fact]
    public void GroupAhpAij_MatchesPythonIndependentVerifier_WithinTolerance()
    {
        using var doc = LoadPhase2BenchmarksDocument();
        var bm = doc.RootElement.GetProperty("group_ahp_aij_3x4");

        var m1 = new double[,]
        {
            { 1.0, 3.0, 5.0, 7.0 },
            { 1.0 / 3.0, 1.0, 3.0, 5.0 },
            { 1.0 / 5.0, 1.0 / 3.0, 1.0, 3.0 },
            { 1.0 / 7.0, 1.0 / 5.0, 1.0 / 3.0, 1.0 }
        };
        var m2 = new double[,]
        {
            { 1.0, 2.0, 4.0, 6.0 },
            { 0.5, 1.0, 2.0, 4.0 },
            { 0.25, 0.5, 1.0, 2.0 },
            { 1.0 / 6.0, 0.25, 0.5, 1.0 }
        };
        var m3 = new double[,]
        {
            { 1.0, 0.5, 5.0, 3.0 },
            { 2.0, 1.0, 4.0, 3.0 },
            { 0.2, 0.25, 1.0, 2.0 },
            { 1.0 / 3.0, 1.0 / 3.0, 0.5, 1.0 }
        };

        var ahpCalc = new AHPCalculationService();
        var actual = ahpCalc.CalculateGroupAIJ(new[]
        {
            (m1, 0.5),
            (m2, 0.3),
            (m3, 0.2)
        });

        var expectedWeights = bm.GetProperty("weights_geometric_mean").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        for (var j = 0; j < expectedWeights.Length; j++)
        {
            actual.AhpResult.Weights[j].Should().BeApproximately(expectedWeights[j], 1e-6);
        }

        actual.AhpResult.LambdaMax.Should().BeApproximately(bm.GetProperty("lambda_max_gm").GetDouble(), 1e-6);
        actual.AhpResult.CRValue.Should().BeApproximately(bm.GetProperty("cr_gm").GetDouble(), 1e-6);
        actual.AhpResult.IsConsistent.Should().Be(bm.GetProperty("is_consistent_gm").GetBoolean());
        actual.MeanGeometricStdDev.Should().BeApproximately(bm.GetProperty("mean_geometric_std_dev").GetDouble(), 1e-6);
        actual.MaxGeometricStdDev.Should().BeApproximately(bm.GetProperty("max_geometric_std_dev").GetDouble(), 1e-6);
        actual.HighDisagreementCount.Should().Be(bm.GetProperty("high_disagreement_count").GetInt32());
        actual.ConsensusScorePercent.Should().BeApproximately(bm.GetProperty("consensus_score_percent").GetDouble(), 1e-6);

        var expectedPairs = bm.GetProperty("pair_consensus").EnumerateArray().ToList();
        actual.PairConsensus.Count.Should().Be(expectedPairs.Count);
        for (var idx = 0; idx < expectedPairs.Count; idx++)
        {
            actual.PairConsensus[idx].AggregatedValue.Should().BeApproximately(expectedPairs[idx].GetProperty("aggregated_value").GetDouble(), 1e-6);
            actual.PairConsensus[idx].GeometricStdDev.Should().BeApproximately(expectedPairs[idx].GetProperty("geometric_std_dev").GetDouble(), 1e-6);
            actual.PairConsensus[idx].IsHighDisagreement.Should().Be(expectedPairs[idx].GetProperty("is_high_disagreement").GetBoolean());
        }
    }

    [Fact]
    public void CrossValidationAlgorithms_MatchPythonIndependentVerifier_WithinTolerance()
    {
        using var doc = LoadPhase2BenchmarksDocument();
        var bm = doc.RootElement.GetProperty("cross_validation_4x4");

        var dm = new double[,]
        {
            { 210.0, 8.8, 12.0, 9.2 },
            { 185.0, 7.4, 18.0, 8.1 },
            { 240.0, 9.4, 9.0, 8.9 },
            { 225.0, 8.1, 15.0, 7.5 }
        };
        var ahpWeights = new[] { 0.35, 0.30, 0.20, 0.15 };
        var types = new[] { "Cost", "Benefit", "Cost", "Benefit" };

        var entropyActual = McdmCrossValidationService.CalculateShannonEntropyWeights(dm, types);
        var entropyExpected = bm.GetProperty("entropy_weights").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        for (var j = 0; j < entropyExpected.Length; j++)
        {
            entropyActual[j].Should().BeApproximately(entropyExpected[j], 1e-6);
        }

        var hybridActual = McdmCrossValidationService.CalculateHybridWeights(ahpWeights, entropyActual, 0.5);
        var hybridExpected = bm.GetProperty("hybrid_weights").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        for (var j = 0; j < hybridExpected.Length; j++)
        {
            hybridActual[j].Should().BeApproximately(hybridExpected[j], 1e-6);
        }

        var vikorActual = McdmCrossValidationService.CalculateVikor(dm, ahpWeights, types, 0.5);
        var vikorBm = bm.GetProperty("vikor");
        vikorActual.C1AcceptableAdvantage.Should().Be(vikorBm.GetProperty("c1_acceptable_advantage").GetBoolean());
        vikorActual.C2AcceptableStability.Should().Be(vikorBm.GetProperty("c2_acceptable_stability").GetBoolean());

        var expectedS = vikorBm.GetProperty("s_values").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var expectedR = vikorBm.GetProperty("r_values").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var expectedQ = vikorBm.GetProperty("q_values").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var expectedVikorRanks = vikorBm.GetProperty("ranks").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        var expectedCompromise = vikorBm.GetProperty("in_compromise_set").EnumerateArray().Select(e => e.GetBoolean()).ToArray();

        for (var i = 0; i < 4; i++)
        {
            vikorActual.Items[i].S.Should().BeApproximately(expectedS[i], 1e-6);
            vikorActual.Items[i].R.Should().BeApproximately(expectedR[i], 1e-6);
            vikorActual.Items[i].Q.Should().BeApproximately(expectedQ[i], 1e-6);
            vikorActual.Items[i].RankNo.Should().Be(expectedVikorRanks[i]);
            vikorActual.Items[i].InCompromiseSet.Should().Be(expectedCompromise[i]);
        }

        var topsisCalc = new TOPSISCalculationService();
        var tAhp = topsisCalc.Calculate(dm, ahpWeights, types);
        var rAhpNeg = tAhp.RankByIndex.Select(r => -(double)r).ToArray();
        var rVikorNeg = vikorActual.Items.Select(x => -(double)x.RankNo).ToArray();

        McdmCrossValidationService.ComputeSpearmanRho(rAhpNeg, rVikorNeg)
            .Should().BeApproximately(bm.GetProperty("spearman_topsis_vs_vikor").GetDouble(), 1e-6);
        McdmCrossValidationService.ComputeKendallTauB(rAhpNeg, rVikorNeg)
            .Should().BeApproximately(bm.GetProperty("kendall_topsis_vs_vikor").GetDouble(), 1e-6);
    }

    [Fact]
    public void Phase3MlDiagnostics_EvaluatorDivergenceAndSupplierRisk_MatchPythonVerifier()
    {
        var root = LoadBenchmarkRoot();
        var groupBm = root.GetProperty("group_ahp_aij_3x4");
        var p3 = root.GetProperty("phase3_ml_diagnostics");

        var consensusJson = groupBm.GetProperty("consensus_matrix").EnumerateArray().ToArray();
        var consensus = new double[4, 4];
        for (var i = 0; i < 4; i++)
        {
            var row = consensusJson[i].EnumerateArray().ToArray();
            for (var j = 0; j < 4; j++)
            {
                consensus[i, j] = row[j].GetDouble();
            }
        }

        var gM3 = new double[,]
        {
            { 1.0, 0.5, 5.0, 3.0 },
            { 2.0, 1.0, 4.0, 3.0 },
            { 0.2, 0.25, 1.0, 2.0 },
            { 1.0 / 3.0, 1.0 / 3.0, 0.5, 1.0 }
        };

        var divBm = p3.GetProperty("evaluator_g_m3_divergence");
        var (dK, extPct, alert) = GroupAHPService.CalculateEvaluatorDivergenceMetrics(gM3, consensus);
        dK.Should().BeApproximately(divBm.GetProperty("divergence_index").GetDouble(), 1e-4);
        extPct.Should().BeApproximately(divBm.GetProperty("extreme_judgment_percent").GetDouble(), 1e-1);
        alert.Should().Be(divBm.GetProperty("bias_alert_level").GetString());

        var lowSeries = p3.GetProperty("low_risk_series").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var lowBm = p3.GetProperty("low_risk_supplier");
        var lowActual = SupplierRiskScoringService.ComputeCoreRiskMetrics(lowSeries, 0.0, 0.0, 3);
        lowActual.RiskScore.Should().Be(lowBm.GetProperty("risk_score").GetInt32());
        lowActual.RiskBand.Should().Be(lowBm.GetProperty("risk_band").GetString());
        lowActual.OlsSlope!.Value.Should().BeApproximately(lowBm.GetProperty("ols_slope").GetDouble(), 1e-6);
        lowActual.PredictedNext!.Value.Should().BeApproximately(lowBm.GetProperty("predicted_next").GetDouble(), 1e-6);
        lowActual.StdDev!.Value.Should().BeApproximately(lowBm.GetProperty("std_dev").GetDouble(), 1e-6);

        var highSeries = p3.GetProperty("high_risk_series").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var highBm = p3.GetProperty("high_risk_supplier");
        var highActual = SupplierRiskScoringService.ComputeCoreRiskMetrics(highSeries, 0.75, 0.22, 0);
        highActual.RiskScore.Should().Be(highBm.GetProperty("risk_score").GetInt32());
        highActual.RiskBand.Should().Be(highBm.GetProperty("risk_band").GetString());
        highActual.OlsSlope!.Value.Should().BeApproximately(highBm.GetProperty("ols_slope").GetDouble(), 1e-6);
        highActual.PredictedNext!.Value.Should().BeApproximately(highBm.GetProperty("predicted_next").GetDouble(), 1e-6);
        highActual.StdDev!.Value.Should().BeApproximately(highBm.GetProperty("std_dev").GetDouble(), 1e-6);
    }

    [Fact]
    public void Phase4OrderAllocationLp_ConstrainedSimplexAndHhi_MatchPythonVerifier()
    {
        var root = LoadBenchmarkRoot();
        var bm = root.GetProperty("phase4_order_allocation_lp");

        var closeness = bm.GetProperty("closeness").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var prices = bm.GetProperty("unit_prices").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var leads = bm.GetProperty("lead_times").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var mins = bm.GetProperty("min_quantities").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var caps = bm.GetProperty("max_capacities").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var totalDemand = bm.GetProperty("total_demand").GetDouble();
        var maxSharePct = bm.GetProperty("max_share_percent").GetDouble();
        var budget = bm.GetProperty("budget_ceiling").GetDouble();
        var maxLead = bm.GetProperty("max_weighted_lead_time").GetDouble();

        var request = new OrderAllocationRequest
        {
            TotalDemand = totalDemand,
            MaxSupplierSharePercent = maxSharePct,
            BudgetCeiling = budget,
            MaxWeightedLeadTime = maxLead,
            Suppliers = closeness.Select((c, i) => new OrderAllocationSupplierInput
            {
                SupplierId = i + 1,
                SupplierCode = $"SUP-0{i + 1}",
                SupplierName = $"Supplier {i + 1}",
                RankNo = i + 1,
                ClosenessCoefficient = c,
                UnitPrice = prices[i],
                LeadTimeDays = leads[i],
                MinQuantity = mins[i],
                MaxCapacity = caps[i]
            }).ToList()
        };

        var solver = new OrderAllocationService();
        var actual = solver.Solve(request);

        actual.IsFeasible.Should().Be(bm.GetProperty("is_feasible").GetBoolean());
        if (bm.TryGetProperty("solver_status", out var statusEl))
        {
            actual.SolverStatus.Should().Be(statusEl.GetString());
        }
        var expectedQ = bm.GetProperty("quantities").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        var expectedShares = bm.GetProperty("shares_percent").EnumerateArray().Select(e => e.GetDouble()).ToArray();

        actual.Allocations.Count.Should().Be(expectedQ.Length);
        for (var i = 0; i < expectedQ.Length; i++)
        {
            actual.Allocations[i].AllocatedQuantity.Should().BeApproximately(Math.Round(expectedQ[i], 2), 1e-2);
            actual.Allocations[i].AllocatedSharePercent.Should().BeApproximately(expectedShares[i], 1e-2);
        }

        actual.TotalValueOfPurchasing.Should().BeApproximately(bm.GetProperty("total_tvp").GetDouble(), 1e-3);
        actual.TotalProcurementCost.Should().BeApproximately(bm.GetProperty("total_cost").GetDouble(), 1e-1);
        actual.WeightedAverageLeadTime!.Value.Should().BeApproximately(bm.GetProperty("weighted_lead_time").GetDouble(), 1e-2);
        actual.HerfindahlHirschmanIndex.Should().BeApproximately(bm.GetProperty("hhi").GetDouble(), 0.2);
        actual.ConcentrationBand.Should().Be(bm.GetProperty("concentration_band").GetString());
    }
}
