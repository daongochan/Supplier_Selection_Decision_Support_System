using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

/// <summary>
/// Deterministic statistical ML classifier that forecasts supplier TOPSIS Closeness Coefficient
/// via ordinary least-squares (OLS) regression and synthesizes an interpretable 0-100 risk score.
/// </summary>
public class SupplierRiskScoringService
{
    public static (int RiskScore, string RiskBand, double? OlsSlope, double? PredictedNext, double? StdDev)
        ComputeCoreRiskMetrics(
            IReadOnlyList<double> closenessSeries,
            double attentionRatio,
            double maxNegDeltaAbs,
            int approvedWins)
    {
        ArgumentNullException.ThrowIfNull(closenessSeries);

        if (closenessSeries.Count == 0)
        {
            return (0, "Unrated (New)", null, null, null);
        }

        var k = closenessSeries.Count;
        var meanY = closenessSeries.Average();
        var lastY = closenessSeries[^1];
        var cEff = 0.6 * lastY + 0.4 * meanY;
        var closenessRisk = Math.Clamp((0.75 - cEff) / 0.55, 0.0, 1.0) * 40.0;

        double? beta1 = null;
        double? predNext;
        double? stdDev = null;
        double trajectoryRisk;

        if (k >= 2)
        {
            var meanX = (k - 1) / 2.0;
            var num = 0.0;
            var den = 0.0;
            var sqErrSum = 0.0;

            for (var t = 0; t < k; t++)
            {
                var dx = t - meanX;
                var dy = closenessSeries[t] - meanY;
                num += dx * dy;
                den += dx * dx;
                sqErrSum += dy * dy;
            }

            var slope = den > 0 ? num / den : 0.0;
            var intercept = meanY - slope * meanX;
            beta1 = slope;
            predNext = Math.Clamp(intercept + slope * k, 0.0, 1.0);
            var sigma = Math.Sqrt(sqErrSum / k);
            stdDev = sigma;

            var slopeRisk = Math.Clamp(-slope / 0.08, 0.0, 1.0) * 15.0;
            var volRisk = Math.Clamp(sigma / 0.15, 0.0, 1.0) * 10.0;
            trajectoryRisk = slopeRisk + volRisk;
        }
        else
        {
            predNext = Math.Clamp(lastY, 0.0, 1.0);
            trajectoryRisk = 8.0;
        }

        var safeAttentionRatio = Math.Clamp(attentionRatio, 0.0, 1.0);
        var safeNegDelta = Math.Max(0.0, maxNegDeltaAbs);
        var benchmarkRisk = Math.Clamp(
            safeAttentionRatio * 15.0 + Math.Clamp(safeNegDelta / 0.25, 0.0, 1.0) * 10.0,
            0.0,
            25.0);

        var winRate = approvedWins / (double)k;
        var winHistoryRisk = (1.0 - Math.Clamp(winRate / 0.50, 0.0, 1.0)) * 10.0;

        var rawRisk = closenessRisk + trajectoryRisk + benchmarkRisk + winHistoryRisk;
        var riskScore = (int)Math.Clamp(Math.Round(rawRisk, MidpointRounding.AwayFromZero), 0.0, 100.0);
        var riskBand = riskScore <= 32
            ? "Low Risk"
            : (riskScore <= 60 ? "Moderate Risk" : "High Risk");

        return (riskScore, riskBand, beta1, predNext, stdDev);
    }

    public void EvaluateRisk(SupplierScorecardViewModel scorecard)
    {
        ArgumentNullException.ThrowIfNull(scorecard);

        scorecard.RiskDrivers = new List<string>();
        scorecard.StrengthHighlights = new List<string>();

        var orderedSeries = scorecard.TrendPoints
            .Select(p => (double)p.ClosenessCoefficient)
            .ToList();

        var attentionCount = scorecard.CriterionBenchmarks
            .Count(c => string.Equals(c.Standing, "Needs Attention", StringComparison.OrdinalIgnoreCase));
        var attentionRatio = scorecard.CriterionBenchmarks.Count > 0
            ? attentionCount / (double)scorecard.CriterionBenchmarks.Count
            : 0.0;

        var maxNegDeltaAbs = scorecard.CriterionBenchmarks.Count > 0
            ? Math.Max(0.0, scorecard.CriterionBenchmarks.Max(c => -c.DeltaVsPeerPercent)) / 100.0
            : 0.0;

        var (riskScore, riskBand, olsSlope, predNext, stdDev) = ComputeCoreRiskMetrics(
            orderedSeries,
            attentionRatio,
            maxNegDeltaAbs,
            scorecard.ApprovedWinsCount);

        scorecard.RiskScore = riskScore;
        scorecard.RiskBand = riskBand;
        scorecard.OlsTrendSlope = olsSlope.HasValue
            ? Math.Round((decimal)olsSlope.Value, 4, MidpointRounding.AwayFromZero)
            : null;
        scorecard.PredictedNextCloseness = predNext.HasValue
            ? Math.Round((decimal)predNext.Value, 4, MidpointRounding.AwayFromZero)
            : null;
        scorecard.ClosenessStdDev = stdDev.HasValue
            ? Math.Round((decimal)stdDev.Value, 4, MidpointRounding.AwayFromZero)
            : null;

        if (orderedSeries.Count == 0)
        {
            scorecard.RiskDrivers.Add("No ranked TOPSIS evaluation history recorded yet for statistical risk inference.");
            return;
        }

        // Strengths
        var meanCc = orderedSeries.Average();
        var lastCc = orderedSeries[^1];
        if (lastCc >= 0.70)
        {
            scorecard.StrengthHighlights.Add($"Strong latest TOPSIS Closeness Coefficient ({lastCc:0.0000}).");
        }
        if (olsSlope.HasValue && olsSlope.Value >= 0.01)
        {
            scorecard.StrengthHighlights.Add($"Positive OLS trajectory (+{olsSlope.Value:0.0000} CC per batch).");
        }
        var outperforming = scorecard.CriterionBenchmarks
            .Where(c => string.Equals(c.Standing, "Outperforming", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.DeltaVsPeerPercent)
            .Take(2)
            .ToList();
        foreach (var item in outperforming)
        {
            scorecard.StrengthHighlights.Add($"Outperforms peers on {item.CriteriaCode} ({item.CriteriaName}) by +{item.DeltaVsPeerPercent:0.0}%.");
        }
        if (scorecard.ApprovedWinsCount > 0)
        {
            scorecard.StrengthHighlights.Add($"{scorecard.ApprovedWinsCount} committee-approved contract win(s) across {orderedSeries.Count} ranked batch(es).");
        }
        if (scorecard.StrengthHighlights.Count == 0)
        {
            scorecard.StrengthHighlights.Add($"Consistent participation across {scorecard.RankedBatchCount} evaluated batch(es) (mean CC {meanCc:0.0000}).");
        }

        // Risk drivers
        if (0.6 * lastCc + 0.4 * meanCc < 0.55)
        {
            scorecard.RiskDrivers.Add($"Depressed weighted Closeness Coefficient (latest {lastCc:0.0000}, historical mean {meanCc:0.0000}).");
        }
        if (olsSlope.HasValue && olsSlope.Value <= -0.015)
        {
            scorecard.RiskDrivers.Add($"Downward OLS performance trend ({olsSlope.Value:0.0000} CC/batch; forecast {predNext:0.0000}).");
        }
        if (stdDev.HasValue && stdDev.Value >= 0.06)
        {
            scorecard.RiskDrivers.Add($"Elevated cross-batch score volatility (population σ = {stdDev.Value:0.0000}).");
        }
        var attentionItems = scorecard.CriterionBenchmarks
            .Where(c => string.Equals(c.Standing, "Needs Attention", StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.DeltaVsPeerPercent)
            .Take(2)
            .ToList();
        foreach (var item in attentionItems)
        {
            scorecard.RiskDrivers.Add($"Underperforms batch peers on {item.CriteriaCode} ({item.CriteriaName}) by {item.DeltaVsPeerPercent:0.0}%.");
        }
        if (scorecard.ApprovedWinsCount == 0 && orderedSeries.Count >= 2)
        {
            scorecard.RiskDrivers.Add("No approved contract awards across multiple evaluated procurement batches.");
        }
        if (scorecard.RiskDrivers.Count == 0)
        {
            scorecard.RiskDrivers.Add("All tracked performance, stability, and peer benchmark indicators sit within nominal tolerance.");
        }

        // Closed-loop adjustment from actual post-contract execution KPI reviews
        if (scorecard.PostContractReviewCount > 0 && scorecard.AveragePostContractKpi.HasValue)
        {
            var avgKpi = (double)scorecard.AveragePostContractKpi.Value;
            if (avgKpi < 75.0)
            {
                var penalty = (int)Math.Round(
                    Math.Clamp((75.0 - avgKpi) / 35.0, 0.0, 1.0) * 15.0,
                    MidpointRounding.AwayFromZero);
                if (penalty > 0)
                {
                    scorecard.RiskScore = Math.Clamp(scorecard.RiskScore + penalty, 0, 100);
                    scorecard.RiskDrivers.Insert(
                        0,
                        $"Post-contract KPI execution average ({avgKpi:0.0}/100 across {scorecard.PostContractReviewCount} review(s)) added +{penalty} risk pts.");
                }
            }
            else if (avgKpi >= 90.0)
            {
                var credit = (int)Math.Round(
                    Math.Clamp((avgKpi - 90.0) / 10.0, 0.0, 1.0) * 6.0,
                    MidpointRounding.AwayFromZero);
                if (credit > 0)
                {
                    scorecard.RiskScore = Math.Clamp(scorecard.RiskScore - credit, 0, 100);
                    scorecard.StrengthHighlights.Insert(
                        0,
                        $"Strong post-contract delivery & quality fulfillment ({avgKpi:0.0}/100 across {scorecard.PostContractReviewCount} review(s)).");
                }
            }

            scorecard.RiskBand = scorecard.RiskScore <= 32
                ? "Low Risk"
                : (scorecard.RiskScore <= 60 ? "Moderate Risk" : "High Risk");
        }
    }
}
