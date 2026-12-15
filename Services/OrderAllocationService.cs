using System.Globalization;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

/// <summary>
/// Multi-Sourcing Order Allocation simulator using exact Two-Phase Simplex LP relaxation
/// paired with discrete step-quantized Branch-and-Bound and decimal post-quantization verification
/// (Ghodsypour &amp; O'Brien / TOPSIS Total Value of Purchasing objective).
/// </summary>
public class OrderAllocationService
{
    private const double Eps = 1e-9;
    private const int MaxBranchNodes = 4000;

    public OrderAllocationRequest BuildDefaultRequest(DecisionResultViewModel decisionResult)
    {
        ArgumentNullException.ThrowIfNull(decisionResult);

        const double defaultDemand = 1000.0;
        var ranked = decisionResult.Ranking.OrderBy(r => r.RankNo).ToList();
        var defaultMaxShare = ranked.Count >= 2 ? 60.0 : 100.0;

        var priceCritIdx = -1;
        var leadCritIdx = -1;

        if (decisionResult.WhatIfData?.Criteria != null)
        {
            var criteria = decisionResult.WhatIfData.Criteria;
            for (var i = 0; i < criteria.Count; i++)
            {
                var c = criteria[i];
                if (!string.Equals(c.CriteriaType, CriteriaType.Cost, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var label = $"{c.CriteriaCode} {c.CriteriaName}".ToLowerInvariant();
                if (priceCritIdx < 0 &&
                    (label.Contains("price") || label.Contains("cost") || label.Contains("giá") || label.Contains("chi phí") || c.CriteriaCode.Equals("C01", StringComparison.OrdinalIgnoreCase)))
                {
                    priceCritIdx = i;
                }
                else if (leadCritIdx < 0 &&
                         (label.Contains("lead") || label.Contains("delivery") || label.Contains("time") || label.Contains("giao")))
                {
                    leadCritIdx = i;
                }
            }
        }

        var whatIfBySupplier = decisionResult.WhatIfData?.Suppliers
            .ToDictionary(s => s.SupplierId) ?? new Dictionary<int, DecisionWhatIfSupplierViewModel>();

        var inputs = new List<OrderAllocationSupplierInput>(ranked.Count);
        foreach (var r in ranked)
        {
            var price = 0.0;
            var hasVerifiedPrice = false;
            var lead = 0.0;

            if (whatIfBySupplier.TryGetValue(r.SupplierId, out var row))
            {
                if (priceCritIdx >= 0 && priceCritIdx < row.Scores.Count && double.IsFinite(row.Scores[priceCritIdx]) && row.Scores[priceCritIdx] > 0)
                {
                    price = Math.Round(row.Scores[priceCritIdx], 2, MidpointRounding.AwayFromZero);
                    hasVerifiedPrice = price > 0.0;
                }

                if (leadCritIdx >= 0 && leadCritIdx < row.Scores.Count && double.IsFinite(row.Scores[leadCritIdx]) && row.Scores[leadCritIdx] >= 0)
                {
                    lead = Math.Round(row.Scores[leadCritIdx], 2, MidpointRounding.AwayFromZero);
                }
            }

            inputs.Add(new OrderAllocationSupplierInput
            {
                SupplierId = r.SupplierId,
                SupplierCode = r.SupplierCode,
                SupplierName = r.SupplierName,
                RankNo = r.RankNo,
                ClosenessCoefficient = (double)r.ClosenessCoefficient,
                UnitPrice = price,
                HasVerifiedUnitPrice = hasVerifiedPrice,
                LeadTimeDays = lead,
                MinQuantity = 0.0,
                MaxCapacity = defaultDemand
            });
        }

        return new OrderAllocationRequest
        {
            TotalDemand = defaultDemand,
            MaxSupplierSharePercent = defaultMaxShare,
            BudgetCeiling = null,
            QuantityStep = 0.01m,
            RequireIntegerQuantities = false,
            QuantityUnit = "unit",
            Suppliers = inputs
        };
    }

    public OrderAllocationResultViewModel Solve(OrderAllocationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var unit = string.IsNullOrWhiteSpace(request.QuantityUnit) ? "unit" : request.QuantityUnit.Trim();
        var effectiveStep = request.RequireIntegerQuantities ? 1m : request.QuantityStep;
        var suppliers = request.Suppliers ?? new List<OrderAllocationSupplierInput>();
        var hasUnverifiedPrices = suppliers.Any(s => !s.HasVerifiedUnitPrice || !double.IsFinite(s.UnitPrice) || s.UnitPrice <= 0.0);

        if (suppliers.Count == 0)
        {
            return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "At least one ranked supplier is required for order allocation.");
        }

        if (effectiveStep <= 0m || effectiveStep > 1_000_000m)
        {
            return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Quantity step must be positive and at most 1,000,000.");
        }

        if (!TryToDecimal(request.TotalDemand, out var demandDec) || demandDec <= 0m)
        {
            return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Total procurement demand must be a finite positive number.");
        }

        if (demandDec % effectiveStep != 0m)
        {
            return FailureResult(
                request,
                effectiveStep,
                unit,
                hasUnverifiedPrices,
                "InvalidInput",
                string.Create(CultureInfo.InvariantCulture, $"Total demand ({demandDec:0.####}) must be an exact multiple of quantity step ({effectiveStep:0.####})."));
        }

        decimal totalUnitsDec;
        try
        {
            totalUnitsDec = demandDec / effectiveStep;
            if (totalUnitsDec > 1_000_000_000_000m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Quantized total demand exceeds solver integer capacity.");
            }
        }
        catch (OverflowException)
        {
            return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Total demand divided by quantity step overflows solver limits.");
        }

        var totalUnitsN = (long)totalUnitsDec;

        if (!TryToDecimal(request.MaxSupplierSharePercent, out var sharePctDec) || sharePctDec <= 0m || sharePctDec > 100m)
        {
            return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Max single-supplier share percentage must be greater than 0 and at most 100.");
        }

        decimal? budgetDec = null;
        if (request.BudgetCeiling.HasValue)
        {
            if (!TryToDecimal(request.BudgetCeiling.Value, out var bDec) || bDec <= 0m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Budget ceiling must be a finite positive number when specified.");
            }

            if (hasUnverifiedPrices)
            {
                return FailureResult(
                    request,
                    effectiveStep,
                    unit,
                    hasUnverifiedPrices,
                    "InvalidInput",
                    "Budget ceiling cannot be verified because one or more suppliers lack a verified positive unit price.");
            }

            budgetDec = bDec;
        }

        decimal? maxLeadDec = null;
        if (request.MaxWeightedLeadTime.HasValue)
        {
            if (!TryToDecimal(request.MaxWeightedLeadTime.Value, out var ltLimitDec) || ltLimitDec <= 0m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Max weighted lead time must be a finite positive number when specified.");
            }

            maxLeadDec = ltLimitDec;
        }

        var m = suppliers.Count;
        var ccDec = new decimal[m];
        var priceDec = new decimal[m];
        var leadDec = new decimal[m];
        var minDec = new decimal[m];
        var maxCapDec = new decimal[m];
        var identityKeys = new string[m];

        var seenIds = new HashSet<int>();
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < m; i++)
        {
            var s = suppliers[i];
            if (s == null)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", "Supplier entry cannot be null.");
            }

            if (s.SupplierId > 0 && !seenIds.Add(s.SupplierId))
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Duplicate supplier ID ({s.SupplierId}) is not allowed.");
            }

            var normCode = string.IsNullOrWhiteSpace(s.SupplierCode) ? null : s.SupplierCode.Trim().ToUpperInvariant();
            if (s.SupplierId <= 0 && normCode == null)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Supplier row #{i + 1} must provide a positive SupplierId or non-empty SupplierCode.");
            }

            if (normCode != null && !seenCodes.Add(normCode))
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Duplicate supplier code '{normCode}' is not allowed.");
            }

            identityKeys[i] = s.SupplierId > 0 ? $"id:{s.SupplierId}" : $"code:{normCode}";

            if (!TryToDecimal(s.ClosenessCoefficient, out var cVal) || cVal < 0m || cVal > 1.000001m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Supplier #{i + 1}: ClosenessCoefficient must be finite and within [0, 1].");
            }

            if (!TryToDecimal(s.UnitPrice, out var pVal) || pVal < 0m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Supplier #{i + 1}: UnitPrice must be finite and non-negative.");
            }

            if (!TryToDecimal(s.LeadTimeDays, out var lVal) || lVal < 0m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Supplier #{i + 1}: LeadTimeDays must be finite and non-negative.");
            }

            if (!TryToDecimal(s.MinQuantity, out var minVal) || minVal < 0m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Supplier #{i + 1}: MinQuantity cannot be negative.");
            }

            if (!TryToDecimal(s.MaxCapacity, out var maxVal) || maxVal < 0m)
            {
                return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "InvalidInput", $"Supplier #{i + 1}: MaxCapacity cannot be negative.");
            }

            ccDec[i] = cVal;
            priceDec[i] = pVal;
            leadDec[i] = lVal;
            minDec[i] = minVal;
            maxCapDec[i] = maxVal;
        }

        var shareCapDec = (sharePctDec / 100m) * demandDec;
        var effCapDec = new decimal[m];
        var lb = new long[m];
        var ub = new long[m];
        decimal sumMinCont = 0m;
        decimal sumUpperCont = 0m;
        long sumL = 0;
        long sumU = 0;

        for (var i = 0; i < m; i++)
        {
            effCapDec[i] = Math.Min(maxCapDec[i], shareCapDec);
            if (minDec[i] > effCapDec[i] + 1e-9m)
            {
                return FailureResult(
                    request,
                    effectiveStep,
                    unit,
                    hasUnverifiedPrices,
                    "Infeasible",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Infeasible floor for supplier #{i + 1}: minimum order {minDec[i]:0.####} exceeds effective ceiling {effCapDec[i]:0.####}."));
            }

            lb[i] = (long)decimal.Ceiling(minDec[i] / effectiveStep);
            ub[i] = (long)decimal.Floor(effCapDec[i] / effectiveStep);
            if (lb[i] > ub[i])
            {
                return FailureResult(
                    request,
                    effectiveStep,
                    unit,
                    hasUnverifiedPrices,
                    "Infeasible",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"No quantized multiple of step {effectiveStep:0.####} exists between floor ({minDec[i]:0.####}) and effective ceiling ({effCapDec[i]:0.####}) for supplier #{i + 1}."));
            }

            sumMinCont += minDec[i];
            sumUpperCont += effCapDec[i];
            sumL += lb[i];
            sumU += ub[i];
        }

        if (sumMinCont > demandDec + 1e-9m || sumL > totalUnitsN)
        {
            return FailureResult(
                request,
                effectiveStep,
                unit,
                hasUnverifiedPrices,
                "Infeasible",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Sum of minimum supplier commitments ({sumMinCont:0.####}) exceeds total demand ({demandDec:0.####})."));
        }

        if (sumUpperCont + 1e-9m < demandDec || sumU < totalUnitsN)
        {
            return FailureResult(
                request,
                effectiveStep,
                unit,
                hasUnverifiedPrices,
                "Infeasible",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Combined effective supplier capacity ({sumUpperCont:0.####}) cannot cover total demand ({demandDec:0.####}) under {sharePctDec:0.#}% share cap."));
        }

        if (budgetDec.HasValue)
        {
            decimal minExactCost = 0m;
            decimal minRoundedCost = 0m;
            for (var i = 0; i < m; i++)
            {
                var qMin = lb[i] * effectiveStep;
                minExactCost += qMin * priceDec[i];
                minRoundedCost += Math.Round(qMin * priceDec[i], 2, MidpointRounding.AwayFromZero);
            }

            if (minExactCost > budgetDec.Value || minRoundedCost > budgetDec.Value)
            {
                return FailureResult(
                    request,
                    effectiveStep,
                    unit,
                    hasUnverifiedPrices,
                    "Infeasible",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Budget ceiling ({budgetDec.Value:0.##}) is lower than mandatory minimum-order cost ({Math.Max(minExactCost, minRoundedCost):0.##})."));
            }
        }

        if (maxLeadDec.HasValue)
        {
            decimal minLeadSum = 0m;
            for (var i = 0; i < m; i++)
            {
                minLeadSum += (lb[i] * effectiveStep) * leadDec[i];
            }

            if (minLeadSum > maxLeadDec.Value * demandDec)
            {
                return FailureResult(
                    request,
                    effectiveStep,
                    unit,
                    hasUnverifiedPrices,
                    "Infeasible",
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Max weighted lead time ({maxLeadDec.Value:0.##} days) cannot be met with current minimum supplier commitments."));
            }
        }

        var problem = new QuantizedProblem(
            m,
            effectiveStep,
            demandDec,
            totalUnitsN,
            shareCapDec,
            budgetDec,
            maxLeadDec,
            request.RequireIntegerQuantities,
            ccDec,
            priceDec,
            leadDec,
            minDec,
            maxCapDec,
            identityKeys);

        var (solverStatus, failReason, bestK) = SolveQuantizedBranchAndBound(problem, lb, ub);
        if (bestK == null || solverStatus is "Infeasible" or "Unresolved" or "InvalidInput")
        {
            return FailureResult(
                request,
                effectiveStep,
                unit,
                hasUnverifiedPrices,
                solverStatus,
                failReason ?? "No feasible quantized allocation satisfies all capacity, diversification, and budget constraints.");
        }

        var qDec = new decimal[m];
        var lineCostsDec = new decimal[m];
        var tvpContribDec = new decimal[m];
        decimal totalExactCostDec = 0m;
        decimal totalRoundedCostDec = 0m;
        decimal totalTvpDec = 0m;
        decimal totalLeadQtyDec = 0m;

        var groupedQuantities = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < m; i++)
        {
            qDec[i] = bestK[i] * effectiveStep;
            var exactCost = qDec[i] * priceDec[i];
            var lineCost = Math.Round(exactCost, 2, MidpointRounding.AwayFromZero);
            var tvpContrib = Math.Round(qDec[i] * ccDec[i], 4, MidpointRounding.AwayFromZero);

            lineCostsDec[i] = lineCost;
            tvpContribDec[i] = tvpContrib;

            totalExactCostDec += exactCost;
            totalRoundedCostDec += lineCost;
            totalTvpDec += qDec[i] * ccDec[i];
            totalLeadQtyDec += qDec[i] * leadDec[i];

            groupedQuantities[identityKeys[i]] = groupedQuantities.TryGetValue(identityKeys[i], out var acc)
                ? acc + qDec[i]
                : qDec[i];
        }

        // Strict post-quantization constraint verification gate (decimal)
        var postCheck = VerifyPostConditions(problem, qDec, lineCostsDec, totalExactCostDec, totalRoundedCostDec, totalLeadQtyDec, groupedQuantities);
        if (postCheck != null)
        {
            return FailureResult(request, effectiveStep, unit, hasUnverifiedPrices, "Unresolved", postCheck);
        }

        var hasLeadData = leadDec.Any(t => t > 0m);
        decimal hhiSumDec = 0m;
        int awardedCount = 0;
        foreach (var kvp in groupedQuantities)
        {
            if (kvp.Value > 0m)
            {
                awardedCount++;
                var sharePctActual = (kvp.Value / demandDec) * 100m;
                hhiSumDec += sharePctActual * sharePctActual;
            }
        }

        var items = new List<OrderAllocationItemResult>(m);
        var roundingTol = Math.Max(0.01m, effectiveStep);
        for (var i = 0; i < m; i++)
        {
            var s = suppliers[i];
            var q = qDec[i];
            var sharePctActual = (q / demandDec) * 100m;
            var effCap = effCapDec[i];

            string binding;
            if (q == 0m)
            {
                binding = "Not Awarded";
            }
            else if (sharePctDec < 99.99m && Math.Abs(q - shareCapDec) <= roundingTol && shareCapDec <= maxCapDec[i] + roundingTol)
            {
                binding = "Diversification Cap";
            }
            else if (Math.Abs(q - effCap) <= roundingTol)
            {
                binding = "Capacity Ceiling";
            }
            else if (minDec[i] > 0m && Math.Abs(q - minDec[i]) <= roundingTol)
            {
                binding = "Minimum Floor";
            }
            else
            {
                binding = "Marginal Split";
            }

            items.Add(new OrderAllocationItemResult
            {
                SupplierId = s.SupplierId,
                SupplierCode = s.SupplierCode,
                SupplierName = s.SupplierName,
                RankNo = s.RankNo,
                ClosenessCoefficient = Math.Round((double)ccDec[i], 6),
                UnitPrice = Math.Round((double)priceDec[i], 2),
                HasVerifiedUnitPrice = s.HasVerifiedUnitPrice && priceDec[i] > 0m,
                LeadTimeDays = Math.Round((double)leadDec[i], 2),
                MinQuantity = (double)minDec[i],
                MaxCapacity = (double)maxCapDec[i],
                AllocatedQuantity = (double)q,
                AllocatedSharePercent = (double)Math.Round(sharePctActual, 2, MidpointRounding.AwayFromZero),
                LineCost = (double)lineCostsDec[i],
                TvpContribution = (double)tvpContribDec[i],
                BindingStatus = binding
            });
        }

        // Baseline single-source benchmark (awarding 100% of demand to Rank #1 supplier)
        var bestIdx = 0;
        for (var i = 1; i < m; i++)
        {
            if (suppliers[i].RankNo < suppliers[bestIdx].RankNo ||
                (suppliers[i].RankNo == suppliers[bestIdx].RankNo && ccDec[i] > ccDec[bestIdx]))
            {
                bestIdx = i;
            }
        }

        var singleSourceTvpDec = Math.Round(demandDec * ccDec[bestIdx], 4, MidpointRounding.AwayFromZero);
        var singleSourceCostDec = Math.Round(demandDec * priceDec[bestIdx], 2, MidpointRounding.AwayFromZero);
        var totalTvpRoundedDec = Math.Round(totalTvpDec, 4, MidpointRounding.AwayFromZero);
        var tvpRetention = singleSourceTvpDec > 0m
            ? (double)Math.Round((totalTvpDec / singleSourceTvpDec) * 100m, 2, MidpointRounding.AwayFromZero)
            : 100.0;
        var costDelta = (double)Math.Round(totalRoundedCostDec - singleSourceCostDec, 2, MidpointRounding.AwayFromZero);
        var hhi = (double)Math.Round(hhiSumDec, 1, MidpointRounding.AwayFromZero);
        var band = hhi < 5000.0
            ? "Diversified"
            : (hhi <= 7500.0 ? "Moderate Concentration" : "High Concentration");

        return new OrderAllocationResultViewModel
        {
            IsFeasible = true,
            SolverStatus = solverStatus,
            TotalDemand = (double)demandDec,
            QuantityStepUsed = effectiveStep,
            QuantityUnit = unit,
            IsSimulationOnly = true,
            HasUnverifiedPrices = hasUnverifiedPrices,
            MaxSupplierSharePercent = (double)sharePctDec,
            BudgetCeiling = request.BudgetCeiling,
            TotalValueOfPurchasing = (double)totalTvpRoundedDec,
            WeightedAverageCloseness = (double)Math.Round(totalTvpDec / demandDec, 6, MidpointRounding.AwayFromZero),
            TotalProcurementCost = (double)totalRoundedCostDec,
            WeightedAverageLeadTime = hasLeadData
                ? (double)Math.Round(totalLeadQtyDec / demandDec, 2, MidpointRounding.AwayFromZero)
                : null,
            ActiveSuppliersAwarded = awardedCount,
            HerfindahlHirschmanIndex = hhi,
            ConcentrationBand = band,
            SingleSourceTvp = (double)singleSourceTvpDec,
            SingleSourceCost = (double)singleSourceCostDec,
            TvpRetentionPercent = tvpRetention,
            CostDeltaVsSingleSource = costDelta,
            Allocations = items
        };
    }

    private sealed record QuantizedProblem(
        int M,
        decimal Step,
        decimal DemandDec,
        long TotalUnitsN,
        decimal ShareCapDec,
        decimal? BudgetDec,
        decimal? MaxLeadDec,
        bool RequireInteger,
        decimal[] CcDec,
        decimal[] PriceDec,
        decimal[] LeadDec,
        decimal[] MinDec,
        decimal[] MaxCapDec,
        string[] IdentityKeys);

    private static (string Status, string? FailReason, long[]? BestK) SolveQuantizedBranchAndBound(
        QuantizedProblem problem,
        long[] rootLb,
        long[] rootUb)
    {
        var m = problem.M;
        var ccDouble = new double[m];
        var stepPricesDouble = new double[m];
        var stepLeadsDouble = new double[m];
        for (var i = 0; i < m; i++)
        {
            ccDouble[i] = (double)problem.CcDec[i];
            stepPricesDouble[i] = (double)(problem.PriceDec[i] * problem.Step);
            stepLeadsDouble[i] = (double)(problem.LeadDec[i] * problem.Step);
        }

        double? lpBudgetRhs = problem.BudgetDec.HasValue ? (double)problem.BudgetDec.Value + 1e-7 : null;
        double? lpLeadLimit = problem.MaxLeadDec.HasValue ? (double)problem.MaxLeadDec.Value + 1e-9 : null;

        long[]? bestK = null;
        decimal bestTvpDec = decimal.MinValue;
        decimal bestCostDec = decimal.MaxValue;
        double bestTvpDouble = double.NegativeInfinity;

        void ConsiderCandidate(long[] cand)
        {
            if (!EvaluateCandidateDecimal(problem, cand, out var tvpDec, out var costDec))
            {
                return;
            }

            if (bestK == null ||
                tvpDec > bestTvpDec ||
                (tvpDec == bestTvpDec && costDec < bestCostDec) ||
                (tvpDec == bestTvpDec && costDec == bestCostDec && IsLexicographicallyPreferred(cand, bestK)))
            {
                bestK = (long[])cand.Clone();
                bestTvpDec = tvpDec;
                bestCostDec = costDec;
                bestTvpDouble = (double)(tvpDec / problem.Step);
            }
        }

        var rootEval = EvaluateNode(problem, ccDouble, stepPricesDouble, stepLeadsDouble, lpBudgetRhs, lpLeadLimit, rootLb, rootUb);
        if (!rootEval.Feasible || rootEval.StepQuantities == null)
        {
            return ("Infeasible", rootEval.Reason, null);
        }

        TryPrimalHeuristic(problem, rootEval.StepQuantities, rootLb, rootUb, ConsiderCandidate);
        if (rootEval.AllIntegral && EvaluateCandidateDecimal(problem, rootEval.RoundedK!, out _, out _))
        {
            ConsiderCandidate(rootEval.RoundedK!);
            return ("Optimal", null, bestK);
        }

        var queue = new PriorityQueue<(long[] Lb, long[] Ub, double[] StepQ, long[]? RoundedK, bool AllIntegral, double UpperBound), double>();
        queue.Enqueue(
            ((long[])rootLb.Clone(), (long[])rootUb.Clone(), rootEval.StepQuantities, rootEval.RoundedK, rootEval.AllIntegral, rootEval.UpperBound),
            -rootEval.UpperBound);

        var nodesProcessed = 0;
        while (queue.Count > 0 && nodesProcessed < MaxBranchNodes)
        {
            var node = queue.Dequeue();
            nodesProcessed++;

            var pruneSlack = 1e-7 * Math.Max(1.0, Math.Abs(node.UpperBound));
            if (bestK != null && node.UpperBound < bestTvpDouble - pruneSlack)
            {
                break;
            }

            if (node.AllIntegral && node.RoundedK != null && EvaluateCandidateDecimal(problem, node.RoundedK, out _, out _))
            {
                ConsiderCandidate(node.RoundedK);
                continue;
            }

            TryPrimalHeuristic(problem, node.StepQ, node.Lb, node.Ub, ConsiderCandidate);

            var branchIdx = SelectBranchVariable(problem, node.StepQ, node.Lb, node.Ub);
            if (branchIdx < 0)
            {
                // Leaf box where all lb == ub
                ConsiderCandidate(node.Lb);
                continue;
            }

            var lo = node.Lb[branchIdx];
            var hi = node.Ub[branchIdx];
            var rawVal = node.StepQ[branchIdx];
            long split;
            if (Math.Abs(rawVal - Math.Round(rawVal)) > 1e-7)
            {
                split = Math.Clamp((long)Math.Floor(rawVal), lo, hi - 1);
            }
            else
            {
                split = (lo + hi) / 2;
                if (split >= hi) split = hi - 1;
            }

            EnqueueChild(node.Lb, node.Ub, branchIdx, lo, split);
            EnqueueChild(node.Lb, node.Ub, branchIdx, split + 1, hi);
        }

        if (queue.Count == 0 || (bestK != null && queue.TryPeek(out _, out var nextNegBound) && (-nextNegBound) < bestTvpDouble - 1e-7 * Math.Max(1.0, Math.Abs(bestTvpDouble))))
        {
            return bestK != null
                ? ("Optimal", null, bestK)
                : ("Infeasible", "No quantized integer-step allocation satisfies all demand, capacity, diversification, and budget constraints.", null);
        }

        return bestK != null
            ? ("Feasible", null, bestK)
            : ("Unresolved", "Branch-and-Bound node budget exhausted before finding a verified quantized feasible allocation.", null);

        void EnqueueChild(long[] parentLb, long[] parentUb, int idx, long childLo, long childHi)
        {
            if (childLo > childHi)
            {
                return;
            }

            var cLb = (long[])parentLb.Clone();
            var cUb = (long[])parentUb.Clone();
            cLb[idx] = childLo;
            cUb[idx] = childHi;

            if (!PassesQuickBoxBounds(problem, cLb, cUb))
            {
                return;
            }

            if (cLb.SequenceEqual(cUb))
            {
                ConsiderCandidate(cLb);
                return;
            }

            var eval = EvaluateNode(problem, ccDouble, stepPricesDouble, stepLeadsDouble, lpBudgetRhs, lpLeadLimit, cLb, cUb);
            if (!eval.Feasible || eval.StepQuantities == null)
            {
                return;
            }

            var childSlack = 1e-7 * Math.Max(1.0, Math.Abs(eval.UpperBound));
            if (bestK != null && eval.UpperBound < bestTvpDouble - childSlack)
            {
                return;
            }

            if (eval.AllIntegral && eval.RoundedK != null && EvaluateCandidateDecimal(problem, eval.RoundedK, out _, out _))
            {
                ConsiderCandidate(eval.RoundedK);
                return;
            }

            queue.Enqueue((cLb, cUb, eval.StepQuantities, eval.RoundedK, eval.AllIntegral, eval.UpperBound), -eval.UpperBound);
        }
    }

    private static (bool Feasible, string? Reason, double[]? StepQuantities, long[]? RoundedK, bool AllIntegral, double UpperBound) EvaluateNode(
        QuantizedProblem problem,
        double[] ccDouble,
        double[] stepPricesDouble,
        double[] stepLeadsDouble,
        double? lpBudgetRhs,
        double? lpLeadLimit,
        long[] lb,
        long[] ub)
    {
        var m = problem.M;
        var minD = new double[m];
        var maxD = new double[m];
        for (var i = 0; i < m; i++)
        {
            minD[i] = lb[i];
            maxD[i] = ub[i];
        }

        var (ok, reason, qStep) = SolveLpCore(
            ccDouble,
            stepPricesDouble,
            stepLeadsDouble,
            minD,
            maxD,
            problem.TotalUnitsN,
            100.0,
            lpBudgetRhs,
            lpLeadLimit);

        if (!ok)
        {
            return (false, reason, null, null, false, double.NegativeInfinity);
        }

        double ubObj = 0.0;
        var allInt = true;
        var rounded = new long[m];
        long sumRounded = 0;

        for (var i = 0; i < m; i++)
        {
            ubObj += ccDouble[i] * qStep[i];
            var nearest = Math.Clamp((long)Math.Round(qStep[i]), lb[i], ub[i]);
            rounded[i] = nearest;
            sumRounded += nearest;
            if (Math.Abs(qStep[i] - nearest) > 1e-6)
            {
                allInt = false;
            }
        }

        if (sumRounded != problem.TotalUnitsN)
        {
            allInt = false;
        }

        return (true, null, qStep, allInt ? rounded : null, allInt, ubObj);
    }

    private static bool PassesQuickBoxBounds(QuantizedProblem problem, long[] lb, long[] ub)
    {
        long sumL = 0;
        long sumU = 0;
        decimal minExactCost = 0m;
        decimal minLeadSum = 0m;

        for (var i = 0; i < problem.M; i++)
        {
            if (lb[i] > ub[i])
            {
                return false;
            }

            sumL += lb[i];
            sumU += ub[i];
            var qMin = lb[i] * problem.Step;
            if (problem.BudgetDec.HasValue)
            {
                minExactCost += qMin * problem.PriceDec[i];
            }
            if (problem.MaxLeadDec.HasValue)
            {
                minLeadSum += qMin * problem.LeadDec[i];
            }
        }

        if (sumL > problem.TotalUnitsN || sumU < problem.TotalUnitsN)
        {
            return false;
        }

        if (problem.BudgetDec.HasValue && minExactCost > problem.BudgetDec.Value)
        {
            return false;
        }

        if (problem.MaxLeadDec.HasValue && minLeadSum > problem.MaxLeadDec.Value * problem.DemandDec)
        {
            return false;
        }

        return true;
    }

    private static int SelectBranchVariable(QuantizedProblem problem, double[] stepQ, long[] lb, long[] ub)
    {
        var bestIdx = -1;
        var bestFrac = 1e-6;
        for (var i = 0; i < problem.M; i++)
        {
            if (lb[i] >= ub[i])
            {
                continue;
            }

            var frac = Math.Abs(stepQ[i] - Math.Round(stepQ[i]));
            if (frac > bestFrac)
            {
                bestFrac = frac;
                bestIdx = i;
            }
        }

        if (bestIdx >= 0)
        {
            return bestIdx;
        }

        long widest = 0;
        for (var i = 0; i < problem.M; i++)
        {
            var span = ub[i] - lb[i];
            if (span > widest)
            {
                widest = span;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    private static void TryPrimalHeuristic(
        QuantizedProblem problem,
        double[] stepQ,
        long[] lb,
        long[] ub,
        Action<long[]> considerCandidate)
    {
        var m = problem.M;

        // Candidate 1: Floor and greedy fill by CC (and cheapest/fastest when tight)
        var kFloor = new long[m];
        long sum = 0;
        for (var i = 0; i < m; i++)
        {
            kFloor[i] = Math.Clamp((long)Math.Floor(stepQ[i] + 1e-9), lb[i], ub[i]);
            sum += kFloor[i];
        }

        var rem = problem.TotalUnitsN - sum;
        if (rem >= 0)
        {
            var byFracAndCc = Enumerable.Range(0, m)
                .OrderByDescending(i => stepQ[i] - kFloor[i])
                .ThenByDescending(i => problem.CcDec[i])
                .ToArray();

            var kCur = (long[])kFloor.Clone();
            var left = rem;
            foreach (var i in byFracAndCc)
            {
                if (left == 0) break;
                var add = Math.Min(left, ub[i] - kCur[i]);
                if (add > 0)
                {
                    kCur[i] += add;
                    left -= add;
                }
            }

            if (left == 0)
            {
                RepairAndHillClimb(problem, kCur, lb, ub, considerCandidate);
            }
        }

        // Candidate 2: Fill remaining fractional demand starting from lowest cost / earliest rank
        if (rem >= 0)
        {
            var kCheap = (long[])kFloor.Clone();
            var left = rem;
            foreach (var i in Enumerable.Range(0, m).OrderBy(i => problem.PriceDec[i]).ThenByDescending(i => problem.CcDec[i]))
            {
                if (left == 0) break;
                var add = Math.Min(left, ub[i] - kCheap[i]);
                if (add > 0)
                {
                    kCheap[i] += add;
                    left -= add;
                }
            }

            if (left == 0)
            {
                RepairAndHillClimb(problem, kCheap, lb, ub, considerCandidate);
            }
        }
    }

    private static void RepairAndHillClimb(
        QuantizedProblem problem,
        long[] k,
        long[] lb,
        long[] ub,
        Action<long[]> considerCandidate)
    {
        var m = problem.M;
        var working = (long[])k.Clone();

        // Repair cost/lead violations by single-step swaps (-1 on donor, +1 on recipient)
        for (var stepIter = 0; stepIter < 100; stepIter++)
        {
            if (EvaluateCandidateDecimal(problem, working, out _, out _))
            {
                break;
            }

            ComputeViolations(problem, working, out var costExcess, out var leadExcess);
            var improved = false;
            var bestI = -1;
            var bestJ = -1;
            var bestScore = decimal.MinValue;

            for (var donor = 0; donor < m; donor++)
            {
                if (working[donor] <= lb[donor]) continue;
                for (var recip = 0; recip < m; recip++)
                {
                    if (donor == recip || working[recip] >= ub[recip]) continue;
                    working[donor]--;
                    working[recip]++;
                    ComputeViolations(problem, working, out var nCostEx, out var nLeadEx);
                    if (nCostEx < costExcess || (nCostEx == costExcess && nLeadEx < leadExcess))
                    {
                        var deltaTvp = problem.CcDec[recip] - problem.CcDec[donor];
                        var progress = (costExcess - nCostEx) + (leadExcess - nLeadEx);
                        var score = progress > 0m ? deltaTvp : decimal.MinValue;
                        if (!improved || (nCostEx == 0m && nLeadEx == 0m && (bestI < 0 || deltaTvp > bestScore)) || score > bestScore)
                        {
                            improved = true;
                            bestI = recip;
                            bestJ = donor;
                            bestScore = score;
                        }
                    }
                    working[donor]++;
                    working[recip]--;
                }
            }

            if (!improved)
            {
                break;
            }

            working[bestJ]--;
            working[bestI]++;
        }

        if (!EvaluateCandidateDecimal(problem, working, out _, out _))
        {
            return;
        }

        considerCandidate(working);

        // Local 1-step pairwise improvement swap
        for (var iter = 0; iter < 64; iter++)
        {
            var changed = false;
            for (var a = 0; a < m; a++)
            {
                if (working[a] >= ub[a]) continue;
                for (var b = 0; b < m; b++)
                {
                    if (a == b || working[b] <= lb[b] || problem.CcDec[a] <= problem.CcDec[b]) continue;
                    working[a]++;
                    working[b]--;
                    if (EvaluateCandidateDecimal(problem, working, out _, out _))
                    {
                        considerCandidate(working);
                        changed = true;
                        break;
                    }
                    working[a]--;
                    working[b]++;
                }
                if (changed) break;
            }
            if (!changed) break;
        }
    }

    private static void ComputeViolations(
        QuantizedProblem problem,
        long[] k,
        out decimal costExcess,
        out decimal leadExcess)
    {
        costExcess = 0m;
        leadExcess = 0m;
        decimal exactCost = 0m;
        decimal roundedCost = 0m;
        decimal leadSum = 0m;

        for (var i = 0; i < problem.M; i++)
        {
            var q = k[i] * problem.Step;
            if (problem.BudgetDec.HasValue)
            {
                var lc = q * problem.PriceDec[i];
                exactCost += lc;
                roundedCost += Math.Round(lc, 2, MidpointRounding.AwayFromZero);
            }

            if (problem.MaxLeadDec.HasValue)
            {
                leadSum += q * problem.LeadDec[i];
            }
        }

        if (problem.BudgetDec.HasValue)
        {
            costExcess = Math.Max(0m, Math.Max(exactCost, roundedCost) - problem.BudgetDec.Value);
        }

        if (problem.MaxLeadDec.HasValue)
        {
            leadExcess = Math.Max(0m, leadSum - problem.MaxLeadDec.Value * problem.DemandDec);
        }
    }

    private static bool EvaluateCandidateDecimal(
        QuantizedProblem problem,
        long[] k,
        out decimal tvpDec,
        out decimal costDec)
    {
        tvpDec = 0m;
        costDec = 0m;
        long sumK = 0;
        decimal exactCost = 0m;
        decimal leadSum = 0m;

        for (var i = 0; i < problem.M; i++)
        {
            var q = k[i] * problem.Step;
            sumK += k[i];
            if (q < problem.MinDec[i] - 1e-9m || q > problem.MaxCapDec[i] + 1e-9m || q > problem.ShareCapDec + 1e-9m)
            {
                return false;
            }

            if (problem.RequireInteger && q != Math.Truncate(q))
            {
                return false;
            }

            tvpDec += q * problem.CcDec[i];
            var lc = q * problem.PriceDec[i];
            exactCost += lc;
            costDec += Math.Round(lc, 2, MidpointRounding.AwayFromZero);
            leadSum += q * problem.LeadDec[i];
        }

        if (sumK != problem.TotalUnitsN)
        {
            return false;
        }

        if (problem.BudgetDec.HasValue && (exactCost > problem.BudgetDec.Value || costDec > problem.BudgetDec.Value))
        {
            return false;
        }

        if (problem.MaxLeadDec.HasValue && leadSum > problem.MaxLeadDec.Value * problem.DemandDec)
        {
            return false;
        }

        return true;
    }

    private static string? VerifyPostConditions(
        QuantizedProblem problem,
        decimal[] qDec,
        decimal[] lineCostsDec,
        decimal totalExactCostDec,
        decimal totalRoundedCostDec,
        decimal totalLeadQtyDec,
        Dictionary<string, decimal> groupedQuantities)
    {
        decimal sumQ = 0m;
        for (var i = 0; i < problem.M; i++)
        {
            var q = qDec[i];
            if (q < 0m || q % problem.Step != 0m)
            {
                return $"Post-quantization gate failed: quantity for supplier #{i + 1} is negative or misaligned with step {problem.Step}.";
            }

            if (problem.RequireInteger && q != Math.Truncate(q))
            {
                return $"Post-quantization gate failed: integer quantity constraint violated on supplier #{i + 1}.";
            }

            if (q < problem.MinDec[i] - 1e-9m || q > problem.MaxCapDec[i] + 1e-9m || q > problem.ShareCapDec + 1e-9m)
            {
                return $"Post-quantization gate failed: floor/capacity/share cap violated on supplier #{i + 1}.";
            }

            sumQ += q;
        }

        if (sumQ != problem.DemandDec)
        {
            return $"Post-quantization gate failed: allocated demand {sumQ} != {problem.DemandDec}.";
        }

        foreach (var kvp in groupedQuantities)
        {
            if (kvp.Value > problem.ShareCapDec + 1e-9m)
            {
                return $"Post-quantization gate failed: grouped supplier '{kvp.Key}' exceeds diversification cap {problem.ShareCapDec}.";
            }
        }

        if (problem.BudgetDec.HasValue && (totalExactCostDec > problem.BudgetDec.Value || totalRoundedCostDec > problem.BudgetDec.Value))
        {
            return $"Post-quantization gate failed: procurement cost exceeds budget ceiling ({problem.BudgetDec.Value:0.##}).";
        }

        if (problem.MaxLeadDec.HasValue && totalLeadQtyDec > problem.MaxLeadDec.Value * problem.DemandDec)
        {
            return "Post-quantization gate failed: weighted lead time exceeds maximum limit.";
        }

        _ = lineCostsDec;
        return null;
    }

    private static bool IsLexicographicallyPreferred(long[] cand, long[] current)
    {
        for (var i = 0; i < cand.Length; i++)
        {
            if (cand[i] != current[i])
            {
                return cand[i] > current[i];
            }
        }
        return false;
    }

    private static bool TryToDecimal(double value, out decimal result)
    {
        result = 0m;
        if (!double.IsFinite(value))
        {
            return false;
        }

        try
        {
            result = Convert.ToDecimal(value);
            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    public static (bool IsFeasible, string? Reason, double[] Quantities) SolveLpCore(
        double[] closeness,
        double[] unitPrices,
        double[] leadTimes,
        double[] minQuantities,
        double[] maxCapacities,
        double totalDemand,
        double maxSharePercent,
        double? budgetCeiling = null,
        double? maxWeightedLeadTime = null)
    {
        var m = closeness.Length;
        if (m == 0 || totalDemand <= Eps)
        {
            return (false, "Invalid supplier list or non-positive demand.", Array.Empty<double>());
        }

        var maxShareFrac = Math.Clamp(maxSharePercent / 100.0, 0.05, 1.0);
        var capLimit = maxShareFrac * totalDemand;
        var effUpper = new double[m];
        double sumMin = 0.0;
        double sumUpper = 0.0;

        for (var i = 0; i < m; i++)
        {
            if (minQuantities[i] < -Eps || maxCapacities[i] < -Eps)
            {
                return (false, $"Supplier #{i + 1}: minimum quantity and capacity cannot be negative.", Array.Empty<double>());
            }

            effUpper[i] = Math.Min(maxCapacities[i], capLimit);
            if (minQuantities[i] > effUpper[i] + 1e-6)
            {
                return (false, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Infeasible floor for supplier #{i + 1}: minimum order {minQuantities[i]:0.##} exceeds effective ceiling {effUpper[i]:0.##}."), Array.Empty<double>());
            }

            sumMin += minQuantities[i];
            sumUpper += effUpper[i];
        }

        if (sumMin > totalDemand + 1e-6)
        {
            return (false, string.Create(
                CultureInfo.InvariantCulture,
                $"Sum of minimum supplier commitments ({sumMin:0.##}) exceeds total demand ({totalDemand:0.##})."), Array.Empty<double>());
        }

        if (sumUpper + 1e-6 < totalDemand)
        {
            return (false, string.Create(
                CultureInfo.InvariantCulture,
                $"Combined effective supplier capacity ({sumUpper:0.##}) cannot cover total demand ({totalDemand:0.##}) under {maxSharePercent:0.#}% share cap."), Array.Empty<double>());
        }

        var remDemand = Math.Max(0.0, totalDemand - sumMin);
        var hasBudget = budgetCeiling.HasValue && budgetCeiling.Value > 0 && unitPrices.Any(p => p > Eps);
        double remBudget = 0.0;
        if (hasBudget)
        {
            var minCost = 0.0;
            for (var i = 0; i < m; i++)
            {
                minCost += unitPrices[i] * minQuantities[i];
            }

            remBudget = budgetCeiling!.Value - minCost;
            if (remBudget < -1e-6)
            {
                return (false, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Budget ceiling ({budgetCeiling.Value:0.##}) is lower than mandatory minimum-order cost ({minCost:0.##})."), Array.Empty<double>());
            }

            remBudget = Math.Max(0.0, remBudget);
        }

        var hasLead = maxWeightedLeadTime.HasValue && maxWeightedLeadTime.Value > 0 && leadTimes.Any(t => t > Eps);
        double remLeadRhs = 0.0;
        if (hasLead)
        {
            var minLeadSum = 0.0;
            for (var i = 0; i < m; i++)
            {
                minLeadSum += leadTimes[i] * minQuantities[i];
            }

            remLeadRhs = maxWeightedLeadTime!.Value * totalDemand - minLeadSum;
            if (remLeadRhs < -1e-6)
            {
                return (false, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Max weighted lead time ({maxWeightedLeadTime.Value:0.##} days) cannot be met with current minimum supplier commitments."), Array.Empty<double>());
            }

            remLeadRhs = Math.Max(0.0, remLeadRhs);
        }

        if (remDemand <= 1e-7)
        {
            return (true, null, minQuantities.ToArray());
        }

        var slackCount = m + (hasBudget ? 1 : 0) + (hasLead ? 1 : 0);
        var numRows = 1 + slackCount;
        var a0Col = m + slackCount;
        var numCols = a0Col + 1;
        var rhsCol = numCols;
        var objRow = numRows;

        var tab = new double[numRows + 1, numCols + 1];
        var basis = new int[numRows];

        for (var j = 0; j < m; j++)
        {
            tab[0, j] = 1.0;
        }
        tab[0, a0Col] = 1.0;
        tab[0, rhsCol] = remDemand;
        basis[0] = a0Col;

        for (var i = 0; i < m; i++)
        {
            var r = 1 + i;
            tab[r, i] = 1.0;
            tab[r, m + i] = 1.0;
            tab[r, rhsCol] = Math.Max(0.0, effUpper[i] - minQuantities[i]);
            basis[r] = m + i;
        }

        var nextRow = 1 + m;
        if (hasBudget)
        {
            for (var j = 0; j < m; j++)
            {
                tab[nextRow, j] = unitPrices[j];
            }
            tab[nextRow, m + nextRow - 1] = 1.0;
            tab[nextRow, rhsCol] = remBudget;
            basis[nextRow] = m + nextRow - 1;
            nextRow++;
        }

        if (hasLead)
        {
            for (var j = 0; j < m; j++)
            {
                tab[nextRow, j] = leadTimes[j];
            }
            tab[nextRow, m + nextRow - 1] = 1.0;
            tab[nextRow, rhsCol] = remLeadRhs;
            basis[nextRow] = m + nextRow - 1;
        }

        for (var j = 0; j < m; j++)
        {
            tab[objRow, j] = -1.0;
        }
        tab[objRow, rhsCol] = -remDemand;

        RunSimplex(tab, basis, numRows, objRow, rhsCol, allowedColsLimit: numCols);

        if (tab[objRow, rhsCol] < -1e-6)
        {
            return (false, "No feasible allocation exists inside the intersection of demand, budget, capacity, and diversification bounds.", Array.Empty<double>());
        }

        for (var r = 0; r < numRows; r++)
        {
            if (basis[r] == a0Col)
            {
                for (var c = 0; c < a0Col; c++)
                {
                    if (Math.Abs(tab[r, c]) > 1e-8)
                    {
                        Pivot(tab, basis, r, c, numRows + 1, numCols + 1);
                        break;
                    }
                }
            }
        }

        var maxCc = closeness.Length > 0 ? closeness.Max() : 1.0;
        var ccScale = maxCc > 1e-12 ? 1.0 / maxCc : 1.0;

        for (var c = 0; c <= rhsCol; c++)
        {
            tab[objRow, c] = 0.0;
        }
        for (var j = 0; j < m; j++)
        {
            tab[objRow, j] = -closeness[j] * ccScale;
        }

        for (var r = 0; r < numRows; r++)
        {
            var basicCol = basis[r];
            var coeff = tab[objRow, basicCol];
            if (Math.Abs(coeff) > 1e-12)
            {
                for (var c = 0; c <= rhsCol; c++)
                {
                    tab[objRow, c] -= coeff * tab[r, c];
                }
            }
        }

        RunSimplex(tab, basis, numRows, objRow, rhsCol, allowedColsLimit: a0Col);

        var shiftedX = new double[m];
        for (var r = 0; r < numRows; r++)
        {
            if (basis[r] < m)
            {
                shiftedX[basis[r]] = Math.Max(0.0, tab[r, rhsCol]);
            }
        }

        var result = new double[m];
        for (var i = 0; i < m; i++)
        {
            result[i] = Math.Clamp(minQuantities[i] + shiftedX[i], minQuantities[i], effUpper[i]);
        }

        return (true, null, result);
    }

    private static void RunSimplex(
        double[,] tab,
        int[] basis,
        int numRows,
        int objRow,
        int rhsCol,
        int allowedColsLimit)
    {
        var totalCols = rhsCol + 1;
        var totalRows = numRows + 1;

        for (var iter = 0; iter < 5000; iter++)
        {
            var enterCol = -1;
            for (var c = 0; c < allowedColsLimit; c++)
            {
                if (tab[objRow, c] < -1e-9)
                {
                    enterCol = c;
                    break;
                }
            }

            if (enterCol < 0)
            {
                break;
            }

            var leaveRow = -1;
            var bestRatio = double.PositiveInfinity;
            var bestBasis = int.MaxValue;

            for (var r = 0; r < numRows; r++)
            {
                var entry = tab[r, enterCol];
                if (entry <= 1e-9)
                {
                    continue;
                }

                var rhs = Math.Max(0.0, tab[r, rhsCol]);
                var ratio = rhs / entry;

                if (ratio < bestRatio - 1e-11 ||
                    (Math.Abs(ratio - bestRatio) <= 1e-11 && basis[r] < bestBasis))
                {
                    bestRatio = ratio;
                    bestBasis = basis[r];
                    leaveRow = r;
                }
            }

            if (leaveRow < 0)
            {
                break;
            }

            Pivot(tab, basis, leaveRow, enterCol, totalRows, totalCols);
        }
    }

    private static void Pivot(
        double[,] tab,
        int[] basis,
        int leaveRow,
        int enterCol,
        int totalRows,
        int totalCols)
    {
        var pivotVal = tab[leaveRow, enterCol];
        for (var c = 0; c < totalCols; c++)
        {
            tab[leaveRow, c] /= pivotVal;
        }
        tab[leaveRow, enterCol] = 1.0;

        for (var r = 0; r < totalRows; r++)
        {
            if (r == leaveRow)
            {
                continue;
            }

            var factor = tab[r, enterCol];
            if (Math.Abs(factor) <= 1e-14)
            {
                continue;
            }

            for (var c = 0; c < totalCols; c++)
            {
                tab[r, c] -= factor * tab[leaveRow, c];
            }
            tab[r, enterCol] = 0.0;
        }

        basis[leaveRow] = enterCol;
    }

    private static OrderAllocationResultViewModel FailureResult(
        OrderAllocationRequest req,
        decimal effectiveStep,
        string unit,
        bool hasUnverifiedPrices,
        string solverStatus,
        string reason)
    {
        return new OrderAllocationResultViewModel
        {
            IsFeasible = false,
            SolverStatus = solverStatus,
            InfeasibilityReason = reason,
            TotalDemand = req.TotalDemand,
            QuantityStepUsed = effectiveStep,
            QuantityUnit = unit,
            IsSimulationOnly = true,
            HasUnverifiedPrices = hasUnverifiedPrices,
            MaxSupplierSharePercent = req.MaxSupplierSharePercent,
            BudgetCeiling = req.BudgetCeiling
        };
    }
}
