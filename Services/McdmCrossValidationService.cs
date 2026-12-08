using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public class McdmCrossValidationService
{
    private const double NumericalEpsilon = 1e-12;
    private const double TieTolerance = 1e-6;
    private readonly TOPSISCalculationService _topsisCalculationService;

    public McdmCrossValidationService(TOPSISCalculationService topsisCalculationService)
    {
        _topsisCalculationService = topsisCalculationService;
    }

    public sealed class VikorResultItem
    {
        public double S { get; init; }
        public double R { get; init; }
        public double Q { get; init; }
        public int RankNo { get; init; }
        public bool InCompromiseSet { get; init; }
    }

    public sealed class VikorCalculationResult
    {
        public double V { get; init; }
        public bool C1AcceptableAdvantage { get; init; }
        public bool C2AcceptableStability { get; init; }
        public List<VikorResultItem> Items { get; init; } = new();
    }

    public McdmCrossValidationResultViewModel? Analyze(DecisionWhatIfPayloadViewModel? payload, double vikorV = 0.5)
    {
        if (payload == null || payload.Criteria.Count < 2 || payload.Suppliers.Count < 2)
        {
            return null;
        }

        var m = payload.Suppliers.Count;
        var n = payload.Criteria.Count;

        var decisionMatrix = new double[m, n];
        var ahpWeights = new double[n];
        var criteriaTypes = new string[n];

        for (var j = 0; j < n; j++)
        {
            ahpWeights[j] = payload.Criteria[j].BaseWeight;
            criteriaTypes[j] = payload.Criteria[j].CriteriaType;
        }

        var ahpWeightSum = ahpWeights.Sum();
        if (ahpWeightSum <= NumericalEpsilon || ahpWeights.Any(w => w <= 0))
        {
            return null;
        }

        for (var j = 0; j < n; j++)
        {
            ahpWeights[j] /= ahpWeightSum;
        }

        for (var i = 0; i < m; i++)
        {
            var sup = payload.Suppliers[i];
            if (sup.Scores.Count != n)
            {
                return null;
            }
            for (var j = 0; j < n; j++)
            {
                decisionMatrix[i, j] = sup.Scores[j];
            }
        }

        var baselineTopsis = _topsisCalculationService.Calculate(decisionMatrix, ahpWeights, criteriaTypes);
        var topIdx = FindTopIndex(baselineTopsis);
        var topSupplier = payload.Suppliers[topIdx];

        // 1. Critical Weight Thresholds
        var thresholds = ComputeCriticalThresholds(decisionMatrix, ahpWeights, criteriaTypes, payload.Criteria, payload.Suppliers, topIdx, baselineTopsis);
        var criticalItem = thresholds
            .Where(t => t.NearestRelativeShiftPercent.HasValue)
            .OrderBy(t => Math.Abs(t.NearestRelativeShiftPercent!.Value))
            .ThenByDescending(t => t.BaseWeight)
            .FirstOrDefault();

        if (criticalItem != null)
        {
            criticalItem.IsMostCritical = true;
        }

        // 2. Shannon Entropy & Hybrid (50/50) Weights
        var entropyWeightsRaw = CalculateShannonEntropyWeights(decisionMatrix, criteriaTypes);
        var positiveEntropyWeights = MakeStrictlyPositiveWeights(entropyWeightsRaw);
        var hybridWeights = CalculateHybridWeights(ahpWeights, entropyWeightsRaw, alphaAhp: 0.5);

        var weightComparisons = new List<CriterionWeightComparisonItemViewModel>(n);
        for (var j = 0; j < n; j++)
        {
            weightComparisons.Add(new CriterionWeightComparisonItemViewModel
            {
                CriteriaId = payload.Criteria[j].CriteriaId,
                CriteriaCode = payload.Criteria[j].CriteriaCode,
                CriteriaName = payload.Criteria[j].CriteriaName,
                CriteriaType = payload.Criteria[j].CriteriaType,
                AhpWeight = ahpWeights[j],
                EntropyWeight = entropyWeightsRaw[j],
                HybridWeight = hybridWeights[j]
            });
        }

        // 3. TOPSIS with Hybrid and Entropy weights
        var hybridTopsis = _topsisCalculationService.Calculate(decisionMatrix, hybridWeights, criteriaTypes);
        var entropyTopsis = _topsisCalculationService.Calculate(decisionMatrix, positiveEntropyWeights, criteriaTypes);

        // 4. VIKOR with AHP weights
        var vikor = CalculateVikor(decisionMatrix, ahpWeights, criteriaTypes, vikorV);

        var vikorResults = new List<VikorSupplierResultViewModel>(m);
        var comparisonRows = new List<SupplierCrossMethodRowViewModel>(m);

        var ranksAhpTopsis = new double[m];
        var ranksVikor = new double[m];
        var ranksHybrid = new double[m];
        var ranksEntropy = new double[m];

        for (var i = 0; i < m; i++)
        {
            var sup = payload.Suppliers[i];
            var vk = vikor.Items[i];
            var rTopsis = baselineTopsis.RankByIndex[i];
            var rVikor = vk.RankNo;
            var rHybrid = hybridTopsis.RankByIndex[i];
            var rEntropy = entropyTopsis.RankByIndex[i];

            ranksAhpTopsis[i] = rTopsis;
            ranksVikor[i] = rVikor;
            ranksHybrid[i] = rHybrid;
            ranksEntropy[i] = rEntropy;

            vikorResults.Add(new VikorSupplierResultViewModel
            {
                SupplierId = sup.SupplierId,
                SupplierCode = sup.SupplierCode,
                SupplierName = sup.SupplierName,
                GroupUtilityS = vk.S,
                IndividualRegretR = vk.R,
                CompromiseIndexQ = vk.Q,
                RankNo = rVikor,
                InCompromiseSet = vk.InCompromiseSet
            });

            var spread = new[] { rTopsis, rVikor, rHybrid, rEntropy };
            comparisonRows.Add(new SupplierCrossMethodRowViewModel
            {
                SupplierId = sup.SupplierId,
                SupplierCode = sup.SupplierCode,
                SupplierName = sup.SupplierName,
                AhpTopsisRank = rTopsis,
                AhpTopsisCloseness = baselineTopsis.Distances[i].ClosenessCoefficient,
                AhpVikorRank = rVikor,
                AhpVikorQ = vk.Q,
                HybridTopsisRank = rHybrid,
                HybridTopsisCloseness = hybridTopsis.Distances[i].ClosenessCoefficient,
                EntropyTopsisRank = rEntropy,
                EntropyTopsisCloseness = entropyTopsis.Distances[i].ClosenessCoefficient,
                MaxRankSpread = spread.Max() - spread.Min()
            });
        }

        comparisonRows = comparisonRows
            .OrderBy(r => r.AhpTopsisRank)
            .ThenByDescending(r => r.AhpTopsisCloseness)
            .ToList();

        vikorResults = vikorResults
            .OrderBy(r => r.RankNo)
            .ThenBy(r => r.CompromiseIndexQ)
            .ToList();

        var compromiseCodes = vikorResults
            .Where(r => r.InCompromiseSet)
            .Select(r => r.SupplierCode)
            .ToList();

        var vikorSummary = vikor.C1AcceptableAdvantage && vikor.C2AcceptableStability
            ? $"Unique VIKOR compromise solution: {compromiseCodes.FirstOrDefault()} (both C1 Acceptable Advantage and C2 Acceptable Stability hold)."
            : $"VIKOR compromise set: [{string.Join(", ", compromiseCodes)}] — " +
              $"C1 (Advantage): {(vikor.C1AcceptableAdvantage ? "Pass" : "Fail")}, C2 (Stability): {(vikor.C2AcceptableStability ? "Pass" : "Fail")}.";

        var rhoTopVikor = ComputeSpearmanRho(ranksAhpTopsis, ranksVikor);
        var tauTopVikor = ComputeKendallTauB(ranksAhpTopsis, ranksVikor);
        var rhoTopHyb = ComputeSpearmanRho(ranksAhpTopsis, ranksHybrid);
        var tauTopHyb = ComputeKendallTauB(ranksAhpTopsis, ranksHybrid);
        var rhoTopEnt = ComputeSpearmanRho(ranksAhpTopsis, ranksEntropy);
        var tauTopEnt = ComputeKendallTauB(ranksAhpTopsis, ranksEntropy);

        var allAgreeTop1 = Enumerable.Range(0, m).Any(i =>
            baselineTopsis.RankByIndex[i] == 1 &&
            vikor.Items[i].RankNo == 1 &&
            hybridTopsis.RankByIndex[i] == 1 &&
            entropyTopsis.RankByIndex[i] == 1);

        var consensusInterpretation = allAgreeTop1
            ? $"Strong cross-method consensus: {topSupplier.SupplierCode} ranks #1 across AHP-TOPSIS, AHP-VIKOR, Hybrid-TOPSIS, and Entropy-TOPSIS (ρ_TOPSIS-VIKOR = {rhoTopVikor:0.000})."
            : $"Rank divergence detected across methods (ρ_TOPSIS-VIKOR = {rhoTopVikor:0.000}, ρ_TOPSIS-Hybrid = {rhoTopHyb:0.000}). Review high-spread candidates and criterion sensitivity thresholds.";

        return new McdmCrossValidationResultViewModel
        {
            BaselineTopSupplierCode = topSupplier.SupplierCode,
            BaselineTopSupplierName = topSupplier.SupplierName,
            MostCriticalCriterionCode = criticalItem?.CriteriaCode,
            MostCriticalRelativeShiftPercent = criticalItem?.NearestRelativeShiftPercent,
            CriticalThresholds = thresholds,
            WeightComparisons = weightComparisons,
            VikorStrategyWeightV = vikorV,
            VikorC1AcceptableAdvantage = vikor.C1AcceptableAdvantage,
            VikorC2AcceptableStability = vikor.C2AcceptableStability,
            VikorCompromiseSummary = vikorSummary,
            VikorResults = vikorResults,
            SpearmanTopsisVsVikor = rhoTopVikor,
            KendallTopsisVsVikor = tauTopVikor,
            SpearmanTopsisVsHybrid = rhoTopHyb,
            KendallTopsisVsHybrid = tauTopHyb,
            SpearmanTopsisVsEntropy = rhoTopEnt,
            KendallTopsisVsEntropy = tauTopEnt,
            AllMethodsAgreeTop1 = allAgreeTop1,
            ConsensusInterpretation = consensusInterpretation,
            ComparisonRows = comparisonRows
        };
    }

    public static double[] CalculateShannonEntropyWeights(double[,] decisionMatrix, string[] criteriaTypes)
    {
        var m = decisionMatrix.GetLength(0);
        var n = decisionMatrix.GetLength(1);
        var divergences = new double[n];
        var logM = m > 1 ? Math.Log(m) : 1.0;

        for (var j = 0; j < n; j++)
        {
            var minVal = double.MaxValue;
            var maxVal = double.MinValue;
            for (var i = 0; i < m; i++)
            {
                var v = decisionMatrix[i, j];
                if (v < minVal) minVal = v;
                if (v > maxVal) maxVal = v;
            }

            var span = maxVal - minVal;
            if (span <= NumericalEpsilon || m <= 1)
            {
                divergences[j] = 0.0;
                continue;
            }

            var isCost = string.Equals(criteriaTypes[j].Trim(), CriteriaType.Cost, StringComparison.OrdinalIgnoreCase);
            var y = new double[m];
            var ySum = 0.0;

            for (var i = 0; i < m; i++)
            {
                var scaled = isCost ? (maxVal - decisionMatrix[i, j]) / span : (decisionMatrix[i, j] - minVal) / span;
                y[i] = scaled;
                ySum += scaled;
            }

            if (ySum <= NumericalEpsilon)
            {
                divergences[j] = 0.0;
                continue;
            }

            var entropySum = 0.0;
            for (var i = 0; i < m; i++)
            {
                var p = y[i] / ySum;
                if (p > NumericalEpsilon)
                {
                    entropySum += p * Math.Log(p);
                }
            }

            var e = Math.Clamp(-entropySum / logM, 0.0, 1.0);
            divergences[j] = Math.Max(0.0, 1.0 - e);
        }

        var totalDiv = divergences.Sum();
        var weights = new double[n];
        if (totalDiv <= NumericalEpsilon)
        {
            for (var j = 0; j < n; j++)
            {
                weights[j] = 1.0 / n;
            }
            return weights;
        }

        for (var j = 0; j < n; j++)
        {
            weights[j] = divergences[j] / totalDiv;
        }

        return weights;
    }

    public static double[] CalculateHybridWeights(double[] ahpWeights, double[] entropyWeights, double alphaAhp = 0.5)
    {
        var n = ahpWeights.Length;
        var hybrid = new double[n];
        double sum = 0.0;
        for (var j = 0; j < n; j++)
        {
            hybrid[j] = Math.Max(1e-9, alphaAhp * ahpWeights[j] + (1.0 - alphaAhp) * entropyWeights[j]);
            sum += hybrid[j];
        }
        for (var j = 0; j < n; j++)
        {
            hybrid[j] /= sum;
        }
        return hybrid;
    }

    public static VikorCalculationResult CalculateVikor(
        double[,] decisionMatrix,
        double[] weights,
        string[] criteriaTypes,
        double v = 0.5)
    {
        var m = decisionMatrix.GetLength(0);
        var n = decisionMatrix.GetLength(1);

        var fStar = new double[n];
        var fMinus = new double[n];

        for (var j = 0; j < n; j++)
        {
            var colMin = double.MaxValue;
            var colMax = double.MinValue;
            for (var i = 0; i < m; i++)
            {
                var val = decisionMatrix[i, j];
                if (val < colMin) colMin = val;
                if (val > colMax) colMax = val;
            }

            var isCost = string.Equals(criteriaTypes[j].Trim(), CriteriaType.Cost, StringComparison.OrdinalIgnoreCase);
            fStar[j] = isCost ? colMin : colMax;
            fMinus[j] = isCost ? colMax : colMin;
        }

        var sVals = new double[m];
        var rVals = new double[m];

        for (var i = 0; i < m; i++)
        {
            double s = 0.0;
            double r = 0.0;

            for (var j = 0; j < n; j++)
            {
                var denom = fStar[j] - fMinus[j];
                var normDiff = Math.Abs(denom) <= NumericalEpsilon
                    ? 0.0
                    : (fStar[j] - decisionMatrix[i, j]) / denom;
                var weighted = weights[j] * normDiff;
                s += weighted;
                if (weighted > r)
                {
                    r = weighted;
                }
            }

            sVals[i] = s;
            rVals[i] = r;
        }

        var sStar = sVals.Min();
        var sMinus = sVals.Max();
        var rStar = rVals.Min();
        var rMinus = rVals.Max();
        var sSpan = sMinus - sStar;
        var rSpan = rMinus - rStar;

        var qVals = new double[m];
        for (var i = 0; i < m; i++)
        {
            var termS = sSpan <= NumericalEpsilon ? 0.0 : (sVals[i] - sStar) / sSpan;
            var termR = rSpan <= NumericalEpsilon ? 0.0 : (rVals[i] - rStar) / rSpan;
            qVals[i] = v * termS + (1.0 - v) * termR;
        }

        var ordered = Enumerable.Range(0, m)
            .OrderBy(i => qVals[i])
            .ThenBy(i => sVals[i])
            .ThenBy(i => rVals[i])
            .ToArray();

        var ranks = new int[m];
        for (var pos = 0; pos < m; pos++)
        {
            var idx = ordered[pos];
            if (pos > 0)
            {
                var prev = ordered[pos - 1];
                if (Math.Abs(qVals[idx] - qVals[prev]) <= TieTolerance &&
                    Math.Abs(sVals[idx] - sVals[prev]) <= TieTolerance)
                {
                    ranks[idx] = ranks[prev];
                    continue;
                }
            }
            ranks[idx] = pos + 1;
        }

        var dq = m > 1 ? 1.0 / (m - 1) : 0.0;
        var c1Advantage = m < 2 || (qVals[ordered[1]] - qVals[ordered[0]] >= dq - 1e-9);
        var bestIdx = ordered[0];
        var c2Stability = sVals[bestIdx] <= sStar + TieTolerance || rVals[bestIdx] <= rStar + TieTolerance;

        var inCompromise = new bool[m];
        if (c1Advantage && c2Stability)
        {
            for (var i = 0; i < m; i++)
            {
                if (ranks[i] == 1) inCompromise[i] = true;
            }
        }
        else if (c1Advantage && !c2Stability)
        {
            inCompromise[ordered[0]] = true;
            if (m > 1) inCompromise[ordered[1]] = true;
        }
        else
        {
            inCompromise[ordered[0]] = true;
            var q0 = qVals[ordered[0]];
            for (var pos = 1; pos < m; pos++)
            {
                if (qVals[ordered[pos]] - q0 < dq + 1e-9)
                {
                    inCompromise[ordered[pos]] = true;
                }
            }
        }

        var items = new List<VikorResultItem>(m);
        for (var i = 0; i < m; i++)
        {
            items.Add(new VikorResultItem
            {
                S = sVals[i],
                R = rVals[i],
                Q = qVals[i],
                RankNo = ranks[i],
                InCompromiseSet = inCompromise[i]
            });
        }

        return new VikorCalculationResult
        {
            V = v,
            C1AcceptableAdvantage = c1Advantage,
            C2AcceptableStability = c2Stability,
            Items = items
        };
    }

    public static double ComputeSpearmanRho(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count != y.Count || x.Count < 2) return 0.0;
        var n = x.Count;
        var rx = ToAverageRanks(x);
        var ry = ToAverageRanks(y);

        var meanX = rx.Average();
        var meanY = ry.Average();
        double num = 0.0, denX = 0.0, denY = 0.0;

        for (var i = 0; i < n; i++)
        {
            var dx = rx[i] - meanX;
            var dy = ry[i] - meanY;
            num += dx * dy;
            denX += dx * dx;
            denY += dy * dy;
        }

        if (denX <= NumericalEpsilon && denY <= NumericalEpsilon) return 1.0;
        if (denX <= NumericalEpsilon || denY <= NumericalEpsilon) return 0.0;
        return Math.Clamp(num / Math.Sqrt(denX * denY), -1.0, 1.0);
    }

    public static double ComputeKendallTauB(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count != y.Count || x.Count < 2) return 0.0;
        var n = x.Count;
        long concordant = 0;
        long discordant = 0;
        long tiesXOnly = 0;
        long tiesYOnly = 0;
        long tiesBoth = 0;

        for (var i = 0; i < n; i++)
        {
            for (var j = i + 1; j < n; j++)
            {
                var dx = x[i] - x[j];
                var dy = y[i] - y[j];
                var tx = Math.Abs(dx) <= 1e-9;
                var ty = Math.Abs(dy) <= 1e-9;

                if (tx && ty) tiesBoth++;
                else if (tx) tiesXOnly++;
                else if (ty) tiesYOnly++;
                else if (dx * dy > 0) concordant++;
                else discordant++;
            }
        }

        var denom = Math.Sqrt((double)(concordant + discordant + tiesXOnly) * (concordant + discordant + tiesYOnly));
        if (denom <= NumericalEpsilon)
        {
            var totalPairs = (long)n * (n - 1) / 2;
            return tiesBoth == totalPairs ? 1.0 : 0.0;
        }

        return Math.Clamp((concordant - discordant) / denom, -1.0, 1.0);
    }

    private List<CriticalWeightThresholdItemViewModel> ComputeCriticalThresholds(
        double[,] decisionMatrix,
        double[] ahpWeights,
        string[] criteriaTypes,
        IReadOnlyList<DecisionWhatIfCriterionViewModel> criteria,
        IReadOnlyList<DecisionWhatIfSupplierViewModel> suppliers,
        int topIdx,
        TOPSISCalculationResult baselineResult)
    {
        var n = criteria.Count;
        var baselineMargin = EvaluateTopMargin(decisionMatrix, ahpWeights, criteriaTypes, topIdx, baselineResult);
        var items = new List<CriticalWeightThresholdItemViewModel>(n);

        for (var j = 0; j < n; j++)
        {
            var baseW = ahpWeights[j];
            var vm = new CriticalWeightThresholdItemViewModel
            {
                CriteriaId = criteria[j].CriteriaId,
                CriteriaCode = criteria[j].CriteriaCode,
                CriteriaName = criteria[j].CriteriaName,
                BaseWeight = baseW
            };

            if (baselineMargin <= 1e-9)
            {
                vm.StabilityTier = "Baseline Tied";
                vm.NearestRelativeShiftPercent = 0.0;
                items.Add(vm);
                continue;
            }

            // Scan downward [baseW -> 0.001]
            var lowerHit = ScanAndBisectThreshold(
                decisionMatrix, ahpWeights, criteriaTypes, topIdx, j,
                startW: baseW, endW: 0.001, isUpward: false);
            if (lowerHit.HasValue)
            {
                vm.LowerThresholdWeight = lowerHit.Value.ThresholdWeight;
                vm.LowerShiftPercent = ((lowerHit.Value.ThresholdWeight - baseW) / baseW) * 100.0;
                vm.LowerChallengerCode = suppliers[lowerHit.Value.ChallengerIdx].SupplierCode;
            }

            // Scan upward [baseW -> 0.999]
            var upperHit = ScanAndBisectThreshold(
                decisionMatrix, ahpWeights, criteriaTypes, topIdx, j,
                startW: baseW, endW: 0.999, isUpward: true);
            if (upperHit.HasValue)
            {
                vm.UpperThresholdWeight = upperHit.Value.ThresholdWeight;
                vm.UpperShiftPercent = ((upperHit.Value.ThresholdWeight - baseW) / baseW) * 100.0;
                vm.UpperChallengerCode = suppliers[upperHit.Value.ChallengerIdx].SupplierCode;
            }

            double? nearestAbs = null;
            double? nearestRel = null;
            string? nearestDir = null;
            string? nearestChallenger = null;

            if (vm.LowerThresholdWeight.HasValue)
            {
                nearestAbs = Math.Abs(vm.LowerThresholdWeight.Value - baseW);
                nearestRel = vm.LowerShiftPercent;
                nearestDir = "Decrease";
                nearestChallenger = vm.LowerChallengerCode;
            }

            if (vm.UpperThresholdWeight.HasValue)
            {
                var upAbs = Math.Abs(vm.UpperThresholdWeight.Value - baseW);
                if (!nearestAbs.HasValue || upAbs < nearestAbs.Value)
                {
                    nearestAbs = upAbs;
                    nearestRel = vm.UpperShiftPercent;
                    nearestDir = "Increase";
                    nearestChallenger = vm.UpperChallengerCode;
                }
            }

            vm.NearestAbsoluteShift = nearestAbs;
            vm.NearestRelativeShiftPercent = nearestRel;
            vm.NearestDirection = nearestDir;
            vm.NearestChallengerCode = nearestChallenger;

            if (!nearestRel.HasValue)
            {
                vm.StabilityTier = "Immune (No Reversal)";
            }
            else
            {
                var absPct = Math.Abs(nearestRel.Value);
                vm.StabilityTier = absPct < 15.0 ? "Highly Sensitive" : (absPct < 40.0 ? "Moderately Sensitive" : "Robust");
            }

            items.Add(vm);
        }

        return items;
    }

    private (double ThresholdWeight, int ChallengerIdx)? ScanAndBisectThreshold(
        double[,] decisionMatrix,
        double[] baseWeights,
        string[] criteriaTypes,
        int topIdx,
        int criterionIdx,
        double startW,
        double endW,
        bool isUpward)
    {
        const int steps = 100;
        double prevW = startW;

        for (var s = 1; s <= steps; s++)
        {
            var t = (double)s / steps;
            var candW = startW + (endW - startW) * t;
            var perturbed = PerturbWeights(baseWeights, criterionIdx, candW);
            var res = _topsisCalculationService.Calculate(decisionMatrix, perturbed, criteriaTypes);
            var margin = EvaluateTopMargin(decisionMatrix, perturbed, criteriaTypes, topIdx, res, out var challengerIdx);

            if (margin <= 0.0 || res.RankByIndex[topIdx] > 1)
            {
                // Found reversal bracket between prevW (safe) and candW (reversed)
                var safeW = prevW;
                var revW = candW;
                var bestChallenger = challengerIdx;

                for (var iter = 0; iter < 50; iter++)
                {
                    var midW = 0.5 * (safeW + revW);
                    var midPert = PerturbWeights(baseWeights, criterionIdx, midW);
                    var midRes = _topsisCalculationService.Calculate(decisionMatrix, midPert, criteriaTypes);
                    var midMargin = EvaluateTopMargin(decisionMatrix, midPert, criteriaTypes, topIdx, midRes, out var midChal);
                    if (midMargin <= 0.0 || midRes.RankByIndex[topIdx] > 1)
                    {
                        revW = midW;
                        bestChallenger = midChal;
                    }
                    else
                    {
                        safeW = midW;
                    }
                }

                var threshold = 0.5 * (safeW + revW);
                var verifyOut = Math.Clamp(isUpward ? threshold + 1e-4 : threshold - 1e-4, 0.001, 0.999);
                var verifyRes = _topsisCalculationService.Calculate(
                    decisionMatrix,
                    PerturbWeights(baseWeights, criterionIdx, verifyOut),
                    criteriaTypes);
                EvaluateTopMargin(decisionMatrix, baseWeights, criteriaTypes, topIdx, verifyRes, out var finalChal);
                return (threshold, verifyRes.Distances[finalChal].ClosenessCoefficient >= verifyRes.Distances[topIdx].ClosenessCoefficient ? finalChal : bestChallenger);
            }

            prevW = candW;
        }

        return null;
    }

    private static double[] PerturbWeights(double[] baseWeights, int targetIdx, double newWj)
    {
        var n = baseWeights.Length;
        var next = new double[n];
        next[targetIdx] = newWj;

        var remBase = 1.0 - baseWeights[targetIdx];
        var remNew = 1.0 - newWj;

        for (var k = 0; k < n; k++)
        {
            if (k == targetIdx) continue;
            next[k] = remBase > 1e-9
                ? baseWeights[k] * (remNew / remBase)
                : remNew / (n - 1);
        }

        return next;
    }

    private static double EvaluateTopMargin(
        double[,] _,
        double[] __,
        string[] ___,
        int topIdx,
        TOPSISCalculationResult res)
    {
        return EvaluateTopMargin(_, __, ___, topIdx, res, out int _);
    }

    private static double EvaluateTopMargin(
        double[,] _,
        double[] __,
        string[] ___,
        int topIdx,
        TOPSISCalculationResult res,
        out int bestOtherIdx)
    {
        var topCc = res.Distances[topIdx].ClosenessCoefficient;
        var maxOtherCc = double.MinValue;
        bestOtherIdx = topIdx == 0 ? 1 : 0;

        for (var i = 0; i < res.Distances.Length; i++)
        {
            if (i == topIdx) continue;
            var cc = res.Distances[i].ClosenessCoefficient;
            if (cc > maxOtherCc)
            {
                maxOtherCc = cc;
                bestOtherIdx = i;
            }
        }

        return topCc - maxOtherCc;
    }

    private static int FindTopIndex(TOPSISCalculationResult res)
    {
        var bestIdx = 0;
        for (var i = 1; i < res.Distances.Length; i++)
        {
            if (res.RankByIndex[i] < res.RankByIndex[bestIdx] ||
                (res.RankByIndex[i] == res.RankByIndex[bestIdx] &&
                 res.Distances[i].ClosenessCoefficient > res.Distances[bestIdx].ClosenessCoefficient))
            {
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private static double[] MakeStrictlyPositiveWeights(double[] raw)
    {
        var n = raw.Length;
        var pos = new double[n];
        var sum = 0.0;
        for (var j = 0; j < n; j++)
        {
            pos[j] = Math.Max(raw[j], 1e-6);
            sum += pos[j];
        }
        for (var j = 0; j < n; j++)
        {
            pos[j] /= sum;
        }
        return pos;
    }

    private static double[] ToAverageRanks(IReadOnlyList<double> values)
    {
        var n = values.Count;
        var indexed = values.Select((v, i) => (Value: v, Index: i))
            .OrderBy(x => x.Value)
            .ToArray();

        var result = new double[n];
        var i = 0;
        while (i < n)
        {
            var j = i + 1;
            while (j < n && Math.Abs(indexed[j].Value - indexed[i].Value) <= 1e-9)
            {
                j++;
            }

            var avgRank = ((i + 1) + j) / 2.0;
            for (var k = i; k < j; k++)
            {
                result[indexed[k].Index] = avgRank;
            }
            i = j;
        }

        return result;
    }
}
