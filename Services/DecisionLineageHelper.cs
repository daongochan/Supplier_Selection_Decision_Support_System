using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data.Entities;

namespace SupplierSelectionDSS.Services;

public sealed class BatchLineageStatus
{
    public bool IsScoresComplete { get; init; }
    public string? ScoresFingerprint { get; init; }

    public string ExpectedAhpMode { get; init; } = DecisionLineageHelper.ModeSingle;
    public bool IsGroupCommitteeConfigured { get; init; }
    public bool IsAhpInputsComplete { get; init; }
    public string? AhpInputFingerprint { get; init; }

    public bool HasAhpResult { get; init; }
    public bool IsAhpConsistent { get; init; }
    public bool HasCompleteAhpWeights { get; init; }
    public bool IsAhpLineageValid { get; init; }
    public string? AhpOutputFingerprint { get; init; }

    public bool HasCompleteTopsisResults { get; init; }
    public string? ExpectedTopsisInputFingerprint { get; init; }
    public bool IsTopsisLineageValid { get; init; }

    public string? StaleReason { get; init; }
}

public static class DecisionLineageHelper
{
    public const string ModeSingle = "Single";
    public const string ModeGroup = "Group";

    public static string Sha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexStringLower(bytes);
    }

    public static (string AhpMode, string? Fingerprint) ComputeAhpInputFingerprint(
        IEnumerable<Criterion> batchCriteria,
        IEnumerable<AhppairwiseComparison> singleComparisons,
        IEnumerable<AhpevaluatorAssignment> assignments,
        IEnumerable<AhpevaluatorComparison> evaluatorComparisons)
    {
        var criteriaList = batchCriteria.ToList();
        var singleCompsList = singleComparisons.ToList();
        var assignmentList = assignments.ToList();
        var evalCompsList = evaluatorComparisons.ToList();

        var orderedCriteria = criteriaList
            .OrderBy(c => c.CriteriaCode, StringComparer.Ordinal)
            .ThenBy(c => c.CriteriaId)
            .ToList();

        var isGroup = assignmentList.Count > 0;
        var mode = isGroup ? ModeGroup : ModeSingle;

        if (orderedCriteria.Count < 2)
        {
            return (mode, null);
        }

        var criteriaIds = orderedCriteria.Select(c => c.CriteriaId).ToHashSet();
        var n = orderedCriteria.Count;
        var expectedCells = n * n;

        var sb = new StringBuilder();
        sb.Append("MODE=").Append(mode).Append(';');
        sb.Append("CRIT=");
        foreach (var c in orderedCriteria)
        {
            sb.Append(c.CriteriaId).Append(':').Append(c.CriteriaCode).Append(':').Append(c.CriteriaType).Append('|');
        }

        if (isGroup)
        {
            var orderedAssignments = assignmentList
                .OrderBy(a => a.UserId)
                .ToList();

            if (orderedAssignments.Count < 2)
            {
                return (mode, null);
            }

            var submittedUsers = orderedAssignments
                .Where(a => string.Equals(a.Status, GroupAHPService.StatusSubmitted, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (submittedUsers.Count < 2)
            {
                return (mode, null);
            }

            sb.Append(";COMMITTEE=");
            foreach (var a in orderedAssignments)
            {
                var normalizedStatus = string.Equals(a.Status, GroupAHPService.StatusSubmitted, StringComparison.OrdinalIgnoreCase)
                    ? GroupAHPService.StatusSubmitted
                    : "Pending";
                sb.Append(a.UserId)
                  .Append(':')
                  .Append(Math.Round(a.ExpertWeight, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture))
                  .Append(':')
                  .Append(normalizedStatus)
                  .Append('|');
            }

            var compsByUser = evalCompsList
                .Where(c => criteriaIds.Contains(c.CriteriaRowId) && criteriaIds.Contains(c.CriteriaColId))
                .GroupBy(c => c.UserId)
                .ToDictionary(g => g.Key, g => g.ToList());

            sb.Append(";BALLOTS=");
            foreach (var sub in submittedUsers)
            {
                if (!compsByUser.TryGetValue(sub.UserId, out var userComps))
                {
                    return (mode, null);
                }

                var distinctPairs = userComps
                    .GroupBy(c => (c.CriteriaRowId, c.CriteriaColId))
                    .Select(g => g.OrderByDescending(x => x.EvaluatedAt).First())
                    .OrderBy(c => c.CriteriaRowId)
                    .ThenBy(c => c.CriteriaColId)
                    .ToList();

                if (distinctPairs.Count != expectedCells)
                {
                    return (mode, null);
                }

                foreach (var cell in distinctPairs)
                {
                    if (cell.ComparisonValue <= 0m)
                    {
                        return (mode, null);
                    }

                    sb.Append(sub.UserId)
                      .Append(':')
                      .Append(cell.CriteriaRowId)
                      .Append('>')
                      .Append(cell.CriteriaColId)
                      .Append('=')
                      .Append(Math.Round(cell.ComparisonValue, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture))
                      .Append('|');
                }
            }

            return (mode, Sha256Hex(sb.ToString()));
        }

        // Single AHP mode
        var singlePairs = singleCompsList
            .Where(c => criteriaIds.Contains(c.CriteriaRowId) && criteriaIds.Contains(c.CriteriaColId))
            .GroupBy(c => (c.CriteriaRowId, c.CriteriaColId))
            .Select(g => g.OrderByDescending(x => x.EvaluatedAt).First())
            .OrderBy(c => c.CriteriaRowId)
            .ThenBy(c => c.CriteriaColId)
            .ToList();

        if (singlePairs.Count != expectedCells)
        {
            return (mode, null);
        }

        sb.Append(";PAIRS=");
        foreach (var cell in singlePairs)
        {
            if (cell.ComparisonValue <= 0m)
            {
                return (mode, null);
            }

            sb.Append(cell.CriteriaRowId)
              .Append('>')
              .Append(cell.CriteriaColId)
              .Append('=')
              .Append(Math.Round(cell.ComparisonValue, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture))
              .Append('|');
        }

        return (mode, Sha256Hex(sb.ToString()));
    }

    public static string? ComputeAhpOutputFingerprint(
        string ahpMode,
        string? ahpInputFingerprint,
        Ahpresult? ahpResult,
        IEnumerable<Criterion> batchCriteria,
        IEnumerable<AhpcriteriaWeight> weights)
    {
        if (string.IsNullOrWhiteSpace(ahpInputFingerprint) || ahpResult == null || !ahpResult.IsConsistent || ahpResult.Crvalue > 0.10m)
        {
            return null;
        }

        var criteriaIds = batchCriteria.Select(c => c.CriteriaId).ToHashSet();
        if (criteriaIds.Count < 2)
        {
            return null;
        }

        var validWeights = weights
            .Where(w => criteriaIds.Contains(w.CriteriaId))
            .GroupBy(w => w.CriteriaId)
            .Select(g => g.First())
            .OrderBy(w => w.CriteriaId)
            .ToList();

        if (validWeights.Count != criteriaIds.Count || validWeights.Any(w => w.WeightValue <= 0m))
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.Append("MODE=").Append(ahpMode)
          .Append(";IN=").Append(ahpInputFingerprint)
          .Append(";CR=").Append(Math.Round(ahpResult.Crvalue, 6, MidpointRounding.AwayFromZero).ToString("F6", CultureInfo.InvariantCulture))
          .Append(";W=");

        foreach (var w in validWeights)
        {
            sb.Append(w.CriteriaId)
              .Append(':')
              .Append(Math.Round(w.WeightValue, 6, MidpointRounding.AwayFromZero).ToString("F6", CultureInfo.InvariantCulture))
              .Append('|');
        }

        return Sha256Hex(sb.ToString());
    }

    public static string? ComputeScoresFingerprint(
        IEnumerable<Supplier> batchSuppliers,
        IEnumerable<Criterion> batchCriteria,
        IEnumerable<EvaluationScore> scores)
    {
        var supplierList = batchSuppliers.ToList();
        var criteriaList = batchCriteria.ToList();
        if (supplierList.Count < 2 || criteriaList.Count < 2)
        {
            return null;
        }

        var supplierIds = supplierList.Select(s => s.SupplierId).ToHashSet();
        var criteriaIds = criteriaList.Select(c => c.CriteriaId).ToHashSet();
        var expected = supplierIds.Count * criteriaIds.Count;

        var validScores = scores
            .Where(s => supplierIds.Contains(s.SupplierId) && criteriaIds.Contains(s.CriteriaId))
            .GroupBy(s => (s.SupplierId, s.CriteriaId))
            .Select(g => g.First())
            .OrderBy(s => s.SupplierId)
            .ThenBy(s => s.CriteriaId)
            .ToList();

        if (validScores.Count != expected)
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.Append("SUP=");
        foreach (var s in supplierList.OrderBy(x => x.SupplierCode, StringComparer.Ordinal).ThenBy(x => x.SupplierId))
        {
            sb.Append(s.SupplierId).Append(':').Append(s.SupplierCode).Append('|');
        }
        sb.Append(";CRIT=");
        foreach (var c in criteriaList.OrderBy(x => x.CriteriaCode, StringComparer.Ordinal).ThenBy(x => x.CriteriaId))
        {
            sb.Append(c.CriteriaId).Append(':').Append(c.CriteriaCode).Append(':').Append(c.CriteriaType).Append('|');
        }
        sb.Append(";SCORES=");
        foreach (var sc in validScores)
        {
            sb.Append(sc.SupplierId)
              .Append(':')
              .Append(sc.CriteriaId)
              .Append('=')
              .Append(Math.Round(sc.ScoreValue, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture))
              .Append('|');
        }

        return Sha256Hex(sb.ToString());
    }

    public static string? ComputeTopsisInputFingerprint(
        string? scoresFingerprint,
        string? ahpOutputFingerprint)
    {
        if (string.IsNullOrWhiteSpace(scoresFingerprint) || string.IsNullOrWhiteSpace(ahpOutputFingerprint))
        {
            return null;
        }

        return Sha256Hex($"{scoresFingerprint}|{ahpOutputFingerprint}");
    }

    public static BatchLineageStatus EvaluateBatch(EvaluationBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);

        var suppliers = batch.Suppliers ?? Array.Empty<Supplier>();
        var criteria = batch.Criteria ?? Array.Empty<Criterion>();
        var scores = batch.EvaluationScores ?? Array.Empty<EvaluationScore>();
        var singleComps = batch.AhppairwiseComparisons ?? Array.Empty<AhppairwiseComparison>();
        var assignments = batch.AhpevaluatorAssignments ?? Array.Empty<AhpevaluatorAssignment>();
        var evalComps = batch.AhpevaluatorComparisons ?? Array.Empty<AhpevaluatorComparison>();
        var weights = batch.AhpcriteriaWeights ?? Array.Empty<AhpcriteriaWeight>();
        var topsisResults = batch.TopsisResults ?? Array.Empty<TopsisResult>();

        var scoresFingerprint = ComputeScoresFingerprint(suppliers, criteria, scores);
        var isScoresComplete = !string.IsNullOrWhiteSpace(scoresFingerprint);

        var (expectedAhpMode, ahpInputFingerprint) = ComputeAhpInputFingerprint(
            criteria,
            singleComps,
            assignments,
            evalComps);

        var isGroupCommitteeConfigured = assignments.Count >= 2;
        var isAhpInputsComplete = !string.IsNullOrWhiteSpace(ahpInputFingerprint);

        var criteriaIds = criteria.Select(c => c.CriteriaId).ToHashSet();
        var validWeightsCount = criteriaIds.Count >= 2
            ? weights.Where(w => criteriaIds.Contains(w.CriteriaId) && w.WeightValue > 0m)
                .Select(w => w.CriteriaId)
                .Distinct()
                .Count()
            : 0;
        var hasCompleteAhpWeights = criteriaIds.Count >= 2 && validWeightsCount == criteriaIds.Count;
        var hasAhpResult = batch.Ahpresult != null;
        var isAhpConsistent = batch.Ahpresult != null && batch.Ahpresult.IsConsistent && batch.Ahpresult.Crvalue <= 0.10m;

        string? staleReason = null;
        var isAhpLineageValid = false;

        if (hasAhpResult && isAhpConsistent && hasCompleteAhpWeights)
        {
            if (!isAhpInputsComplete || string.IsNullOrWhiteSpace(ahpInputFingerprint))
            {
                staleReason = expectedAhpMode == ModeGroup
                    ? "Group AHP committee ballots or weights are incomplete. Aggregate consensus again."
                    : "AHP pairwise comparison inputs are incomplete.";
            }
            else if (string.IsNullOrWhiteSpace(batch.Ahpresult!.InputFingerprint))
            {
                staleReason = "AHP calculation fingerprint is missing (recalculation required).";
            }
            else if (!string.Equals(batch.Ahpresult.AhpMode, expectedAhpMode, StringComparison.OrdinalIgnoreCase))
            {
                staleReason = $"AHP mode changed to {expectedAhpMode}. Recalculate AHP weights before proceeding.";
            }
            else if (!string.Equals(batch.Ahpresult.InputFingerprint, ahpInputFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                staleReason = expectedAhpMode == ModeGroup
                    ? "Group AHP committee membership, weights, or submitted ballots changed. Re-aggregate consensus and recalculate TOPSIS."
                    : "AHP pairwise comparison matrix changed. Recalculate AHP weights and TOPSIS.";
            }
            else
            {
                isAhpLineageValid = true;
            }
        }

        var ahpOutputFingerprint = isAhpLineageValid
            ? ComputeAhpOutputFingerprint(expectedAhpMode, ahpInputFingerprint, batch.Ahpresult, criteria, weights)
            : null;

        if (isAhpLineageValid && string.IsNullOrWhiteSpace(ahpOutputFingerprint))
        {
            isAhpLineageValid = false;
            staleReason ??= "AHP criteria weights are inconsistent with the current batch criteria.";
        }

        var supplierIds = suppliers.Select(s => s.SupplierId).ToHashSet();
        var validTopsis = topsisResults.Where(r => supplierIds.Contains(r.SupplierId)).ToList();
        var hasCompleteTopsisResults =
            supplierIds.Count >= 2 &&
            validTopsis.Select(r => r.SupplierId).Distinct().Count() == supplierIds.Count &&
            validTopsis.Count == supplierIds.Count &&
            validTopsis.All(r => r.RankNo > 0);

        var expectedTopsisFingerprint = isScoresComplete && isAhpLineageValid
            ? ComputeTopsisInputFingerprint(scoresFingerprint, ahpOutputFingerprint)
            : null;

        var isTopsisLineageValid = false;
        if (hasCompleteTopsisResults)
        {
            if (!isScoresComplete || !isAhpLineageValid || string.IsNullOrWhiteSpace(expectedTopsisFingerprint))
            {
                staleReason ??= "Upstream scores or AHP weights are invalid/outdated. Recalculate TOPSIS.";
            }
            else if (validTopsis.Any(r => string.IsNullOrWhiteSpace(r.InputFingerprint) ||
                                          !string.Equals(r.InputFingerprint, expectedTopsisFingerprint, StringComparison.OrdinalIgnoreCase)))
            {
                staleReason ??= "TOPSIS ranking is out of date with current scores or AHP weights. Recalculate TOPSIS.";
            }
            else
            {
                isTopsisLineageValid = true;
            }
        }

        return new BatchLineageStatus
        {
            IsScoresComplete = isScoresComplete,
            ScoresFingerprint = scoresFingerprint,
            ExpectedAhpMode = expectedAhpMode,
            IsGroupCommitteeConfigured = isGroupCommitteeConfigured,
            IsAhpInputsComplete = isAhpInputsComplete,
            AhpInputFingerprint = ahpInputFingerprint,
            HasAhpResult = hasAhpResult,
            IsAhpConsistent = isAhpConsistent,
            HasCompleteAhpWeights = hasCompleteAhpWeights,
            IsAhpLineageValid = isAhpLineageValid,
            AhpOutputFingerprint = ahpOutputFingerprint,
            HasCompleteTopsisResults = hasCompleteTopsisResults,
            ExpectedTopsisInputFingerprint = expectedTopsisFingerprint,
            IsTopsisLineageValid = isTopsisLineageValid,
            StaleReason = staleReason
        };
    }
}
