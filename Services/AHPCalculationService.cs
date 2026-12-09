using System;
using SupplierSelectionDSS.Constants;

namespace SupplierSelectionDSS.Services;

public class AHPCalculationService
{
    // =========================================================
    // CONSTANTS
    // =========================================================

    /// <summary>
    /// Ngưỡng consistency ratio dùng để xác định ma trận nhất quán.
    /// Theo thông lệ AHP, CR <= 0.10 được xem là chấp nhận được.
    /// </summary>
    private const double ConsistencyRatioThreshold = 0.10;

    /// <summary>
    /// Sai số cho phép đối với phần tử đường chéo.
    /// Ví dụ: 0.999999 được coi là gần bằng 1.
    /// </summary>
    private const double MatrixDiagonalTolerance = 1e-6;

    /// <summary>
    /// Sai số cho phép khi kiểm tra tính reciprocal:
    /// aji ≈ 1 / aij. Dung sai 0.01 bao quát các giá trị Saaty 4 chữ số (VD: 1/7 = 0.1429, 1/6 = 0.1667).
    /// </summary>
    private const double ReciprocityTolerance = 0.01;

    /// <summary>
    /// Sai số nhỏ dùng để tránh chia cho số gần bằng 0.
    /// </summary>
    private const double NumericalEpsilon = 1e-12;

    // =========================================================
    // RANDOM INDEX TABLE
    // =========================================================

    /*
     * Random Index (RI) theo bảng Saaty:
     *
     * n = 1  -> 0.00
     * n = 2  -> 0.00
     * n = 3  -> 0.58
     * n = 4  -> 0.90
     * n = 5  -> 1.12
     * n = 6  -> 1.24
     * n = 7  -> 1.32
     * n = 8  -> 1.41
     * n = 9  -> 1.45
     * n = 10 -> 1.49
     * n = 11 -> 1.51
     * n = 12 -> 1.54
     * n = 13 -> 1.56
     * n = 14 -> 1.57
     * n = 15 -> 1.59
     */

    private static readonly IReadOnlyDictionary<int, double> RandomIndex =
        new Dictionary<int, double>
        {
            [1] = 0.00,
            [2] = 0.00,
            [3] = 0.58,
            [4] = 0.90,
            [5] = 1.12,
            [6] = 1.24,
            [7] = 1.32,
            [8] = 1.41,
            [9] = 1.45,
            [10] = 1.49,
            [11] = 1.51,
            [12] = 1.54,
            [13] = 1.56,
            [14] = 1.57,
            [15] = 1.59
        };

    // =========================================================
    // MAIN CALCULATION
    // =========================================================

    /// <summary>
    /// Tính trọng số AHP bằng phương pháp Geometric Mean
    /// và đánh giá tính nhất quán của ma trận.
    /// </summary>
    public AHPCalculationResult Calculate(double[,] matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);

        var rowCount = matrix.GetLength(0);
        var columnCount = matrix.GetLength(1);

        if (rowCount == 0 || columnCount == 0)
        {
            throw new InvalidOperationException(
                "AHP matrix không được rỗng.");
        }

        if (rowCount != columnCount)
        {
            throw new InvalidOperationException(
                "AHP matrix phải là ma trận vuông.");
        }

        var n = rowCount;

        ValidateMatrix(matrix);

        // =====================================================
        // 1. GEOMETRIC MEAN
        // =====================================================

        /*
         * Thay vì:
         *
         * product *= matrix[i, j]
         *
         * ta dùng:
         *
         * exp(average(log(matrix[i, j])))
         *
         * để giảm nguy cơ overflow/underflow.
         */

        var geometricMeans = new double[n];

        for (var i = 0; i < n; i++)
        {
            double logSum = 0.0;

            for (var j = 0; j < n; j++)
            {
                logSum += Math.Log(matrix[i, j]);
            }

            geometricMeans[i] =
                Math.Exp(logSum / n);

            if (!double.IsFinite(geometricMeans[i]) ||
                geometricMeans[i] <= NumericalEpsilon)
            {
                throw new InvalidOperationException(
                    $"Không thể tính Geometric Mean cho hàng {i + 1} của ma trận AHP.");
            }
        }

        // =====================================================
        // 2. NORMALIZE GEOMETRIC MEANS
        // =====================================================

        var totalGeometricMean = geometricMeans.Sum();

        if (!double.IsFinite(totalGeometricMean) ||
            totalGeometricMean <= NumericalEpsilon)
        {
            throw new InvalidOperationException(
                "Không thể chuẩn hóa trọng số AHP.");
        }

        var weights = new double[n];

        for (var i = 0; i < n; i++)
        {
            weights[i] =
                geometricMeans[i] /
                totalGeometricMean;

            if (!double.IsFinite(weights[i]) ||
                weights[i] <= NumericalEpsilon)
            {
                throw new InvalidOperationException(
                    $"Trọng số AHP không hợp lệ tại tiêu chí thứ {i + 1}.");
            }
        }

        // =====================================================
        // 3. WEIGHTED SUM VECTOR
        // =====================================================

        var weightedSum = new double[n];

        for (var i = 0; i < n; i++)
        {
            double sum = 0.0;

            for (var j = 0; j < n; j++)
            {
                sum += matrix[i, j] * weights[j];
            }

            if (!double.IsFinite(sum))
            {
                throw new InvalidOperationException(
                    $"Weighted Sum Vector không hợp lệ tại hàng {i + 1}.");
            }

            weightedSum[i] = sum;
        }

        // =====================================================
        // 4. CONSISTENCY VECTOR
        // =====================================================

        var consistencyVector = new double[n];

        for (var i = 0; i < n; i++)
        {
            if (Math.Abs(weights[i]) <= NumericalEpsilon)
            {
                throw new InvalidOperationException(
                    $"Không thể tính Consistency Vector tại hàng {i + 1}.");
            }

            consistencyVector[i] =
                weightedSum[i] /
                weights[i];

            if (!double.IsFinite(consistencyVector[i]))
            {
                throw new InvalidOperationException(
                    $"Consistency Vector không hợp lệ tại hàng {i + 1}.");
            }
        }

        // =====================================================
        // 5. LAMBDA MAX
        // =====================================================

        var lambdaMax =
            consistencyVector.Average();

        if (!double.IsFinite(lambdaMax))
        {
            throw new InvalidOperationException(
                "Không thể tính Lambda Max của ma trận AHP.");
        }

        // =====================================================
        // 6. CONSISTENCY INDEX (CI)
        // =====================================================

        var ci =
            n <= 1
                ? 0.0
                : (lambdaMax - n) / (n - 1);

        if (!double.IsFinite(ci))
        {
            throw new InvalidOperationException(
                "Không thể tính Consistency Index (CI).");
        }

        // =====================================================
        // 7. RANDOM INDEX (RI)
        // =====================================================

        var ri = GetRandomIndex(n);

        // =====================================================
        // 8. CONSISTENCY RATIO (CR)
        // =====================================================

        var cr =
            n <= 2 || ri <= 0.0
                ? 0.0
                : ci / ri;

        if (!double.IsFinite(cr))
        {
            throw new InvalidOperationException(
                "Không thể tính Consistency Ratio (CR).");
        }

        // =====================================================
        // 9. CONSISTENCY CHECK
        // =====================================================

        var isConsistent =
            n <= 2 ||
            cr <= ConsistencyRatioThreshold;

        // =====================================================
        // 10. RESULT
        // =====================================================

        return new AHPCalculationResult
        {
            Weights = weights,
            LambdaMax = lambdaMax,
            CIValue = ci,
            RIValue = ri,
            CRValue = cr,
            IsConsistent = isConsistent,
            N = n
        };
    }

    // =========================================================
    // MATRIX VALIDATION
    // =========================================================

    private static void ValidateMatrix(double[,] matrix)
    {
        var n = matrix.GetLength(0);

        for (var i = 0; i < n; i++)
        {
            // -------------------------------------------------
            // Validate diagonal
            // -------------------------------------------------

            var diagonalValue = matrix[i, i];

            EnsureFinite(
                diagonalValue,
                $"[{i + 1},{i + 1}]");

            if (Math.Abs(diagonalValue - 1.0) >
                MatrixDiagonalTolerance)
            {
                throw new InvalidOperationException(
                    $"AHP matrix: phần tử đường chéo [{i + 1},{i + 1}] phải bằng 1.");
            }

            // -------------------------------------------------
            // Validate value and reciprocity
            // -------------------------------------------------

            for (var j = 0; j < n; j++)
            {
                var value = matrix[i, j];

                EnsureFinite(
                    value,
                    $"[{i + 1},{j + 1}]");

                if (value <= 0)
                {
                    throw new InvalidOperationException(
                        $"AHP matrix chứa giá trị không hợp lệ tại [{i + 1},{j + 1}]. Giá trị phải lớn hơn 0.");
                }
            }
        }

        // -----------------------------------------------------
        // Reciprocity chỉ cần kiểm tra một nửa ma trận.
        //
        // aij * aji ≈ 1
        // -----------------------------------------------------

        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var value = matrix[i, j];
                var reciprocal = matrix[j, i];

                var expected = 1.0 / value;

                if (Math.Abs(reciprocal - expected) >
                    ReciprocityTolerance)
                {
                    throw new InvalidOperationException(
                        $"Ma trận AHP không thỏa mãn tính nghịch đảo tại [{i + 1},{j + 1}] và [{j + 1},{i + 1}].");
                }
            }
        }
    }

    // =========================================================
    // RANDOM INDEX
    // =========================================================

    private static double GetRandomIndex(int n)
    {
        if (RandomIndex.TryGetValue(n, out var ri))
        {
            return ri;
        }

        throw new InvalidOperationException(
            $"AHP hiện hỗ trợ tối đa 15 tiêu chí cho bảng RI chuẩn Saaty (n = {n}).");
    }

    // =========================================================
    // NUMERICAL VALIDATION
    // =========================================================

    private static void EnsureFinite(
        double value,
        string location)
    {
        if (!double.IsFinite(value))
        {
            throw new InvalidOperationException(
                $"AHP matrix chứa giá trị không hữu hạn tại {location}.");
        }
    }

    // =========================================================
    // INCONSISTENCY DIAGNOSTICS
    // =========================================================

    public sealed class AHPInconsistencySuggestion
    {
        public int RowIndex { get; init; }
        public int ColIndex { get; init; }
        public decimal CurrentValue { get; init; }
        public string CurrentCode { get; init; } = string.Empty;
        public double IdealRatio { get; init; }
        public decimal SuggestedValue { get; init; }
        public string SuggestedCode { get; init; } = string.Empty;
        public double DeviationFactor { get; init; }
        public double ProjectedCR { get; init; }
        public bool ProjectedIsConsistent { get; init; }
    }

    /// <summary>
    /// Phân tích các cặp tiêu chí gây mất nhất quán (CR > 0.10) và đề xuất
    /// các điều chỉnh trên thang Saaty để kéo CR xuống thấp nhất.
    /// </summary>
    public List<AHPInconsistencySuggestion> AnalyzeInconsistencies(
        double[,] matrix,
        AHPCalculationResult calculation,
        int maxSuggestions = 3)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        ArgumentNullException.ThrowIfNull(calculation);

        var n = calculation.N;
        if (calculation.IsConsistent ||
            n < 3 ||
            matrix.GetLength(0) != n ||
            matrix.GetLength(1) != n ||
            calculation.Weights.Length != n)
        {
            return new List<AHPInconsistencySuggestion>();
        }

        var suggestions = new List<AHPInconsistencySuggestion>();

        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var currentVal = matrix[i, j];
                if (currentVal <= NumericalEpsilon ||
                    calculation.Weights[i] <= NumericalEpsilon ||
                    calculation.Weights[j] <= NumericalEpsilon)
                {
                    continue;
                }

                var idealRatio = calculation.Weights[i] / calculation.Weights[j];
                var logError = Math.Abs(Math.Log(currentVal) - Math.Log(idealRatio));
                var deviationFactor = Math.Exp(logError);

                var bestEntry = SaatyScale.Entries[0];
                var bestDist = double.MaxValue;
                foreach (var entry in SaatyScale.Entries)
                {
                    var dist = Math.Abs(Math.Log((double)entry.DirectValue) - Math.Log(idealRatio));
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        bestEntry = entry;
                    }
                }

                if (Math.Abs((double)bestEntry.DirectValue - currentVal) <= 0.0002)
                {
                    continue;
                }

                var cloned = (double[,])matrix.Clone();
                cloned[i, j] = (double)bestEntry.DirectValue;
                cloned[j, i] = (double)bestEntry.ReciprocalValue;

                var projected = Calculate(cloned);
                if (projected.CRValue >= calculation.CRValue)
                {
                    continue;
                }

                var currentDec = Math.Round((decimal)currentVal, 4, MidpointRounding.AwayFromZero);
                suggestions.Add(new AHPInconsistencySuggestion
                {
                    RowIndex = i,
                    ColIndex = j,
                    CurrentValue = currentDec,
                    CurrentCode = SaatyScale.FormatCanonicalFraction(currentDec),
                    IdealRatio = idealRatio,
                    SuggestedValue = bestEntry.DirectValue,
                    SuggestedCode = bestEntry.Code,
                    DeviationFactor = deviationFactor,
                    ProjectedCR = projected.CRValue,
                    ProjectedIsConsistent = projected.IsConsistent
                });
            }
        }

        return suggestions
            .OrderBy(s => s.ProjectedCR)
            .ThenByDescending(s => s.DeviationFactor)
            .Take(Math.Max(1, maxSuggestions))
            .ToList();
    }

    // =========================================================
    // MULTI-EXPERT GROUP AHP (AIJ + GEOMETRIC CONSENSUS INDEX)
    // =========================================================

    public sealed class GroupAHPPairConsensusItem
    {
        public int RowIndex { get; init; }
        public int ColIndex { get; init; }
        public double AggregatedValue { get; init; }
        public double GeometricStdDev { get; init; }
        public bool IsHighDisagreement { get; init; }
        public double[] ExpertValues { get; init; } = Array.Empty<double>();
    }

    public sealed class GroupAHPCalculationResult
    {
        public double[,] ConsensusMatrix { get; init; } = new double[0, 0];
        public double[] NormalizedExpertWeights { get; init; } = Array.Empty<double>();
        public AHPCalculationResult AhpResult { get; init; } = new();
        public List<GroupAHPPairConsensusItem> PairConsensus { get; init; } = new();
        public double MeanGeometricStdDev { get; init; }
        public double MaxGeometricStdDev { get; init; }
        public int HighDisagreementCount { get; init; }
        public double ConsensusScorePercent { get; init; }
    }

    /// <summary>
    /// Tổng hợp ma trận so sánh cặp của hội đồng đa chuyên gia bằng phương pháp
    /// Aggregation of Individual Judgments (AIJ - trung bình nhân có trọng số chuyên gia)
    /// và tính chỉ số phân tán hình học σ_ij (Compatibility / Consensus Index).
    /// </summary>
    public GroupAHPCalculationResult CalculateGroupAIJ(
        IReadOnlyList<(double[,] Matrix, double ExpertWeight)> submissions)
    {
        ArgumentNullException.ThrowIfNull(submissions);

        if (submissions.Count < 2)
        {
            throw new InvalidOperationException("Group AHP (AIJ) requires at least 2 evaluator submissions.");
        }

        var first = submissions[0].Matrix ?? throw new InvalidOperationException("Submitted AHP matrix cannot be null.");
        var n = first.GetLength(0);
        if (n < 2 || first.GetLength(1) != n)
        {
            throw new InvalidOperationException("AHP matrix must be square with at least 2 criteria.");
        }

        double weightSum = 0.0;
        for (var k = 0; k < submissions.Count; k++)
        {
            var (mat, w) = submissions[k];
            if (mat == null || mat.GetLength(0) != n || mat.GetLength(1) != n)
            {
                throw new InvalidOperationException($"Submission #{k + 1} matrix dimensions do not match {n}x{n}.");
            }

            if (!double.IsFinite(w) || w <= NumericalEpsilon)
            {
                throw new InvalidOperationException($"Expert weight #{k + 1} must be finite and positive.");
            }

            ValidateMatrix(mat);
            weightSum += w;
        }

        var normWeights = new double[submissions.Count];
        for (var k = 0; k < submissions.Count; k++)
        {
            normWeights[k] = submissions[k].ExpertWeight / weightSum;
        }

        var consensusMatrix = new double[n, n];
        for (var i = 0; i < n; i++)
        {
            consensusMatrix[i, i] = 1.0;
        }

        var pairConsensus = new List<GroupAHPPairConsensusItem>(n * (n - 1) / 2);
        var logSigmaSum = 0.0;
        var maxSigma = 1.0;

        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var weightedLogSum = 0.0;
                var expertVals = new double[submissions.Count];

                for (var k = 0; k < submissions.Count; k++)
                {
                    var val = submissions[k].Matrix[i, j];
                    expertVals[k] = val;
                    weightedLogSum += normWeights[k] * Math.Log(val);
                }

                var aggVal = Math.Exp(weightedLogSum);
                consensusMatrix[i, j] = aggVal;
                consensusMatrix[j, i] = 1.0 / aggVal;

                var logAgg = Math.Log(aggVal);
                var weightedSqDiff = 0.0;
                for (var k = 0; k < submissions.Count; k++)
                {
                    var diff = Math.Log(expertVals[k]) - logAgg;
                    weightedSqDiff += normWeights[k] * diff * diff;
                }

                var sigma = Math.Exp(Math.Sqrt(Math.Max(0.0, weightedSqDiff)));
                logSigmaSum += Math.Log(sigma);
                if (sigma > maxSigma)
                {
                    maxSigma = sigma;
                }

                pairConsensus.Add(new GroupAHPPairConsensusItem
                {
                    RowIndex = i,
                    ColIndex = j,
                    AggregatedValue = aggVal,
                    GeometricStdDev = sigma,
                    IsHighDisagreement = sigma > 1.5 + 1e-9,
                    ExpertValues = expertVals
                });
            }
        }

        var ahpResult = Calculate(consensusMatrix);
        var pairCount = pairConsensus.Count;
        var meanSigma = pairCount > 0 ? Math.Exp(logSigmaSum / pairCount) : 1.0;
        var consensusScorePercent = Math.Round(
            100.0 * Math.Clamp(1.0 - Math.Log(meanSigma) / Math.Log(9.0), 0.0, 1.0),
            1);

        return new GroupAHPCalculationResult
        {
            ConsensusMatrix = consensusMatrix,
            NormalizedExpertWeights = normWeights,
            AhpResult = ahpResult,
            PairConsensus = pairConsensus,
            MeanGeometricStdDev = meanSigma,
            MaxGeometricStdDev = maxSigma,
            HighDisagreementCount = pairConsensus.Count(x => x.IsHighDisagreement),
            ConsensusScorePercent = consensusScorePercent
        };
    }

    // =========================================================
    // PHASE 3: MULTIPLICATIVE TRANSITIVITY CYCLE DETECTION
    // =========================================================

    public List<Models.AhpTransitivityCycleViewModel> DetectTransitivityCycles(
        double[,] matrix,
        IReadOnlyList<(int CriteriaId, string CriteriaCode, string CriteriaName)> criteria,
        int maxCycles = 3)
    {
        var n = matrix.GetLength(0);
        if (n < 3 || criteria.Count != n)
        {
            return new List<Models.AhpTransitivityCycleViewModel>();
        }

        var threshold = Math.Log(2.2);
        var findings = new List<(double Discrepancy, Models.AhpTransitivityCycleViewModel Item)>();

        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                for (var k = j + 1; k < n; k++)
                {
                    var aij = matrix[i, j];
                    var ajk = matrix[j, k];
                    var aik = matrix[i, k];
                    if (aij <= 0 || ajk <= 0 || aik <= 0)
                    {
                        continue;
                    }

                    var implied = aij * ajk;
                    var delta = Math.Abs(Math.Log(aik) - Math.Log(implied));
                    if (delta <= threshold)
                    {
                        continue;
                    }

                    var ci = criteria[i];
                    var cj = criteria[j];
                    var ck = criteria[k];
                    var isCircular = (aij > 1.05 && ajk > 1.05 && aik < 0.95) ||
                                     (aij < 0.95 && ajk < 0.95 && aik > 1.05);

                    var severity = delta >= Math.Log(4.5) ? "High" : "Moderate";
                    var kindLabel = isCircular ? "Circular Triad" : "Magnitude Disproportion";
                    var explanation = isCircular
                        ? $"{ci.CriteriaCode} > {cj.CriteriaCode} ({aij:0.##}x) and {cj.CriteriaCode} > {ck.CriteriaCode} ({ajk:0.##}x) implies {ci.CriteriaCode} > {ck.CriteriaCode} (~{implied:0.##}x), contradicting direct judgment {aik:0.##}x."
                        : $"Implied {ci.CriteriaCode}/{ck.CriteriaCode} ratio is ~{Math.Clamp(implied, 0.1111, 9.0):0.##}x ({aij:0.##}x * {ajk:0.##}x), whereas entered direct ratio is {aik:0.##}x.";

                    findings.Add((delta, new Models.AhpTransitivityCycleViewModel
                    {
                        TripleLabel = $"{kindLabel}: {ci.CriteriaCode} · {cj.CriteriaCode} · {ck.CriteriaCode}",
                        Severity = severity,
                        LogDiscrepancy = Math.Round(delta, 3),
                        Explanation = explanation
                    }));
                }
            }
        }

        return findings
            .OrderByDescending(f => f.Discrepancy)
            .Take(maxCycles)
            .Select(f => f.Item)
            .ToList();
    }
}
