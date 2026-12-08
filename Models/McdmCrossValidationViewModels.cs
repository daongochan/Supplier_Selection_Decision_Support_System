namespace SupplierSelectionDSS.Models;

public class CriticalWeightThresholdItemViewModel
{
    public int CriteriaId { get; set; }
    public string CriteriaCode { get; set; } = string.Empty;
    public string CriteriaName { get; set; } = string.Empty;
    public double BaseWeight { get; set; }

    public double? LowerThresholdWeight { get; set; }
    public double? LowerShiftPercent { get; set; }
    public string? LowerChallengerCode { get; set; }

    public double? UpperThresholdWeight { get; set; }
    public double? UpperShiftPercent { get; set; }
    public string? UpperChallengerCode { get; set; }

    public double? NearestAbsoluteShift { get; set; }
    public double? NearestRelativeShiftPercent { get; set; }
    public string? NearestDirection { get; set; }
    public string? NearestChallengerCode { get; set; }
    public bool IsMostCritical { get; set; }
    public string StabilityTier { get; set; } = string.Empty;
}

public class CriterionWeightComparisonItemViewModel
{
    public int CriteriaId { get; set; }
    public string CriteriaCode { get; set; } = string.Empty;
    public string CriteriaName { get; set; } = string.Empty;
    public string CriteriaType { get; set; } = string.Empty;
    public double AhpWeight { get; set; }
    public double EntropyWeight { get; set; }
    public double HybridWeight { get; set; }
    public double EntropyDivergencePercent => (EntropyWeight - AhpWeight) * 100.0;
}

public class VikorSupplierResultViewModel
{
    public int SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;
    public double GroupUtilityS { get; set; }
    public double IndividualRegretR { get; set; }
    public double CompromiseIndexQ { get; set; }
    public int RankNo { get; set; }
    public bool InCompromiseSet { get; set; }
}

public class SupplierCrossMethodRowViewModel
{
    public int SupplierId { get; set; }
    public string SupplierCode { get; set; } = string.Empty;
    public string SupplierName { get; set; } = string.Empty;

    public int AhpTopsisRank { get; set; }
    public double AhpTopsisCloseness { get; set; }

    public int AhpVikorRank { get; set; }
    public double AhpVikorQ { get; set; }

    public int HybridTopsisRank { get; set; }
    public double HybridTopsisCloseness { get; set; }

    public int EntropyTopsisRank { get; set; }
    public double EntropyTopsisCloseness { get; set; }

    public int MaxRankSpread { get; set; }
}

public class McdmCrossValidationResultViewModel
{
    public string BaselineTopSupplierCode { get; set; } = string.Empty;
    public string BaselineTopSupplierName { get; set; } = string.Empty;
    public string? MostCriticalCriterionCode { get; set; }
    public double? MostCriticalRelativeShiftPercent { get; set; }
    public List<CriticalWeightThresholdItemViewModel> CriticalThresholds { get; set; } = new();

    public List<CriterionWeightComparisonItemViewModel> WeightComparisons { get; set; } = new();

    public double VikorStrategyWeightV { get; set; } = 0.5;
    public bool VikorC1AcceptableAdvantage { get; set; }
    public bool VikorC2AcceptableStability { get; set; }
    public string VikorCompromiseSummary { get; set; } = string.Empty;
    public List<VikorSupplierResultViewModel> VikorResults { get; set; } = new();

    public double SpearmanTopsisVsVikor { get; set; }
    public double KendallTopsisVsVikor { get; set; }
    public double SpearmanTopsisVsHybrid { get; set; }
    public double KendallTopsisVsHybrid { get; set; }
    public double SpearmanTopsisVsEntropy { get; set; }
    public double KendallTopsisVsEntropy { get; set; }
    public bool AllMethodsAgreeTop1 { get; set; }
    public string ConsensusInterpretation { get; set; } = string.Empty;

    public List<SupplierCrossMethodRowViewModel> ComparisonRows { get; set; } = new();
}
