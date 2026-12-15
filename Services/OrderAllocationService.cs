using System.Globalization;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

/// <summary>
/// Multi-Sourcing Order Allocation optimizer using exact Two-Phase Simplex Linear Programming
/// (Ghodsypour &amp; O'Brien / TOPSIS Total Value of Purchasing objective).
/// </summary>
public class OrderAllocationService
{
    private const double Eps = 1e-9;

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
            double price = 100.0;
            double lead = 0.0;

            if (whatIfBySupplier.TryGetValue(r.SupplierId, out var row))
            {
                if (priceCritIdx >= 0 && priceCritIdx < row.Scores.Count && row.Scores[priceCritIdx] > 0)
                {
                    price = Math.Round(row.Scores[priceCritIdx], 2, MidpointRounding.AwayFromZero);
                }

                if (leadCritIdx >= 0 && leadCritIdx < row.Scores.Count && row.Scores[leadCritIdx] >= 0)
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
                LeadTimeDays = lead,
                MinQuantity = 0.0,
                MaxCapacity = defaultDemand
            });
        }

        return new OrderAllocationRequest
        {
            TotalDemand = defaultDemand,
            MaxSupplierSharePercent = defaultMaxShare,
            Suppliers = inputs
        };
    }

    public OrderAllocationResultViewModel Solve(OrderAllocationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var suppliers = request.Suppliers ?? new List<OrderAllocationSupplierInput>();
        if (suppliers.Count == 0)
        {
            return InfeasibleResult(request, "At least one ranked supplier is required for order allocation.");
        }

        if (!double.IsFinite(request.TotalDemand) || request.TotalDemand <= 0.0)
        {
            return InfeasibleResult(request, "Total procurement demand must be a positive number.");
        }

        var sharePct = Math.Clamp(
            double.IsFinite(request.MaxSupplierSharePercent) ? request.MaxSupplierSharePercent : 100.0,
            5.0,
            100.0);

        var m = suppliers.Count;
        var cc = suppliers.Select(s => Math.Max(0.0, s.ClosenessCoefficient)).ToArray();
        var prices = suppliers.Select(s => Math.Max(0.0, s.UnitPrice)).ToArray();
        var leads = suppliers.Select(s => Math.Max(0.0, s.LeadTimeDays)).ToArray();
        var minQ = suppliers.Select(s => s.MinQuantity).ToArray();
        var maxCap = suppliers.Select(s => s.MaxCapacity).ToArray();

        var (feasible, reason, quantities) = SolveLpCore(
            cc,
            prices,
            leads,
            minQ,
            maxCap,
            request.TotalDemand,
            sharePct,
            request.BudgetCeiling,
            request.MaxWeightedLeadTime);

        if (!feasible)
        {
            return InfeasibleResult(request, reason ?? "No feasible allocation satisfies all capacity, diversification, and budget constraints.");
        }

        var capPerSupplier = (sharePct / 100.0) * request.TotalDemand;
        var hasLeadData = leads.Any(t => t > Eps);
        double totalTvp = 0.0;
        double totalCost = 0.0;
        double totalLeadQty = 0.0;
        double hhiSum = 0.0;
        int awardedCount = 0;

        var items = new List<OrderAllocationItemResult>(m);
        for (var i = 0; i < m; i++)
        {
            var s = suppliers[i];
            var q = Math.Round(Math.Max(0.0, quantities[i]), 4, MidpointRounding.AwayFromZero);
            var share = request.TotalDemand > 0 ? (q / request.TotalDemand) * 100.0 : 0.0;
            var lineCost = Math.Round(q * prices[i], 2, MidpointRounding.AwayFromZero);
            var tvpContrib = Math.Round(q * cc[i], 4, MidpointRounding.AwayFromZero);
            var effCap = Math.Min(maxCap[i], capPerSupplier);

            totalTvp += q * cc[i];
            totalCost += q * prices[i];
            totalLeadQty += q * leads[i];

            if (q > 1e-3)
            {
                awardedCount++;
                var frac = q / request.TotalDemand;
                hhiSum += (frac * 100.0) * (frac * 100.0);
            }

            string binding;
            if (q <= 1e-4)
            {
                binding = "Not Awarded";
            }
            else if (Math.Abs(q - capPerSupplier) <= 1e-2 && capPerSupplier <= maxCap[i] + 1e-2 && sharePct < 99.99)
            {
                binding = "Diversification Cap";
            }
            else if (Math.Abs(q - effCap) <= 1e-2)
            {
                binding = "Capacity Ceiling";
            }
            else if (minQ[i] > 1e-4 && Math.Abs(q - minQ[i]) <= 1e-2)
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
                ClosenessCoefficient = Math.Round(cc[i], 6),
                UnitPrice = Math.Round(prices[i], 2),
                AllocatedQuantity = Math.Round(q, 2, MidpointRounding.AwayFromZero),
                AllocatedSharePercent = Math.Round(share, 2, MidpointRounding.AwayFromZero),
                LineCost = lineCost,
                TvpContribution = tvpContrib,
                BindingStatus = binding
            });
        }

        // Baseline single-source benchmark (awarding 100% of demand to Rank #1 supplier)
        var bestIdx = 0;
        for (var i = 1; i < m; i++)
        {
            if (suppliers[i].RankNo < suppliers[bestIdx].RankNo ||
                (suppliers[i].RankNo == suppliers[bestIdx].RankNo && cc[i] > cc[bestIdx]))
            {
                bestIdx = i;
            }
        }

        var singleSourceTvp = Math.Round(request.TotalDemand * cc[bestIdx], 4, MidpointRounding.AwayFromZero);
        var singleSourceCost = Math.Round(request.TotalDemand * prices[bestIdx], 2, MidpointRounding.AwayFromZero);
        var tvpRetention = singleSourceTvp > Eps
            ? Math.Round((totalTvp / singleSourceTvp) * 100.0, 2, MidpointRounding.AwayFromZero)
            : 100.0;
        var costDelta = Math.Round(totalCost - singleSourceCost, 2, MidpointRounding.AwayFromZero);
        var hhi = Math.Round(hhiSum, 1, MidpointRounding.AwayFromZero);
        var band = hhi < 5000.0
            ? "Diversified"
            : (hhi <= 7500.0 ? "Moderate Concentration" : "High Concentration");

        return new OrderAllocationResultViewModel
        {
            IsFeasible = true,
            TotalDemand = Math.Round(request.TotalDemand, 2),
            MaxSupplierSharePercent = sharePct,
            BudgetCeiling = request.BudgetCeiling,
            TotalValueOfPurchasing = Math.Round(totalTvp, 4, MidpointRounding.AwayFromZero),
            WeightedAverageCloseness = Math.Round(totalTvp / request.TotalDemand, 6, MidpointRounding.AwayFromZero),
            TotalProcurementCost = Math.Round(totalCost, 2, MidpointRounding.AwayFromZero),
            WeightedAverageLeadTime = hasLeadData
                ? Math.Round(totalLeadQty / request.TotalDemand, 2, MidpointRounding.AwayFromZero)
                : null,
            ActiveSuppliersAwarded = awardedCount,
            HerfindahlHirschmanIndex = hhi,
            ConcentrationBand = band,
            SingleSourceTvp = singleSourceTvp,
            SingleSourceCost = singleSourceCost,
            TvpRetentionPercent = tvpRetention,
            CostDeltaVsSingleSource = costDelta,
            Allocations = items
        };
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

        // Exact degenerate check: all demand satisfied by minimums
        if (remDemand <= 1e-7)
        {
            return (true, null, minQuantities.ToArray());
        }

        // Standard Two-Phase Simplex in shifted variables x_i = Q_i - minQuantities[i] >= 0
        // Constraints:
        //   Row 0: sum(x_i) + a_0 = remDemand        (equality with artificial variable a_0)
        //   Rows 1..m: x_i + s_i = effUpper[i] - L_i (upper bound slacks)
        //   Optional budget row: sum(p_i * x_i) + s_B = remBudget
        //   Optional lead row:   sum(t_i * x_i) + s_T = remLeadRhs
        var slackCount = m + (hasBudget ? 1 : 0) + (hasLead ? 1 : 0);
        var numRows = 1 + slackCount;
        var a0Col = m + slackCount;
        var numCols = a0Col + 1; // +1 for a_0; rhs stored in col numCols
        var rhsCol = numCols;
        var objRow = numRows;

        var tab = new double[numRows + 1, numCols + 1];
        var basis = new int[numRows];

        // Row 0: demand equality
        for (var j = 0; j < m; j++)
        {
            tab[0, j] = 1.0;
        }
        tab[0, a0Col] = 1.0;
        tab[0, rhsCol] = remDemand;
        basis[0] = a0Col;

        // Rows 1..m: shifted capacity upper bounds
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

        // Phase I objective: max -a_0 = sum_{j=0..m-1} x_j - remDemand  => z - sum(x_j) = -remDemand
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

        // If artificial variable a_0 remains basic at zero value, pivot it out if possible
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

        // Phase II objective: max sum(CC_j * x_j)  => z - sum(CC_j * x_j) = 0
        for (var c = 0; c <= rhsCol; c++)
        {
            tab[objRow, c] = 0.0;
        }
        for (var j = 0; j < m; j++)
        {
            tab[objRow, j] = -closeness[j];
        }

        // Zero out reduced costs for current basic variables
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

        // Restrict entering variables to non-artificial columns (< a0Col)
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
            // Bland's Rule: choose smallest column index with negative reduced cost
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
                break; // Optimal
            }

            // Minimum ratio test with Bland's Rule tie-break on smallest basis index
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
                break; // Unbounded guard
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

    private static OrderAllocationResultViewModel InfeasibleResult(OrderAllocationRequest req, string reason)
    {
        return new OrderAllocationResultViewModel
        {
            IsFeasible = false,
            InfeasibilityReason = reason,
            TotalDemand = req.TotalDemand,
            MaxSupplierSharePercent = req.MaxSupplierSharePercent,
            BudgetCeiling = req.BudgetCeiling
        };
    }
}
