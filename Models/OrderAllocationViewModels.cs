namespace SupplierSelectionDSS.Models;

public class OrderAllocationSupplierInput
{
    public int SupplierId { get; set; }

    public string SupplierCode { get; set; } = string.Empty;

    public string SupplierName { get; set; } = string.Empty;

    public int RankNo { get; set; }

    public double ClosenessCoefficient { get; set; }

    public double UnitPrice { get; set; } = 100.0;

    public bool HasVerifiedUnitPrice { get; set; } = true;

    public double LeadTimeDays { get; set; }

    public double MinQuantity { get; set; }

    public double MaxCapacity { get; set; } = 1000.0;
}

public class OrderAllocationRequest
{
    public double TotalDemand { get; set; } = 1000.0;

    public double MaxSupplierSharePercent { get; set; } = 100.0;

    public double? BudgetCeiling { get; set; }

    public double? MaxWeightedLeadTime { get; set; }

    public decimal QuantityStep { get; set; } = 0.01m;

    public bool RequireIntegerQuantities { get; set; } = false;

    public string QuantityUnit { get; set; } = "unit";

    public List<OrderAllocationSupplierInput> Suppliers { get; set; } = new();
}

public class OrderAllocationItemResult
{
    public int SupplierId { get; set; }

    public string SupplierCode { get; set; } = string.Empty;

    public string SupplierName { get; set; } = string.Empty;

    public int RankNo { get; set; }

    public double ClosenessCoefficient { get; set; }

    public double UnitPrice { get; set; }

    public bool HasVerifiedUnitPrice { get; set; }

    public double LeadTimeDays { get; set; }

    public double MinQuantity { get; set; }

    public double MaxCapacity { get; set; }

    public double AllocatedQuantity { get; set; }

    public double AllocatedSharePercent { get; set; }

    public double LineCost { get; set; }

    public double TvpContribution { get; set; }

    public string BindingStatus { get; set; } = "Not Awarded";
}

public class OrderAllocationResultViewModel
{
    public bool IsFeasible { get; set; }

    public string SolverStatus { get; set; } = "Infeasible";

    public string? InfeasibilityReason { get; set; }

    public double TotalDemand { get; set; }

    public decimal QuantityStepUsed { get; set; } = 0.01m;

    public string QuantityUnit { get; set; } = "unit";

    public bool IsSimulationOnly { get; set; } = true;

    public bool HasUnverifiedPrices { get; set; }

    public double MaxSupplierSharePercent { get; set; }

    public double? BudgetCeiling { get; set; }

    public double TotalValueOfPurchasing { get; set; }

    public double WeightedAverageCloseness { get; set; }

    public double TotalProcurementCost { get; set; }

    public double? WeightedAverageLeadTime { get; set; }

    public int ActiveSuppliersAwarded { get; set; }

    public double HerfindahlHirschmanIndex { get; set; }

    public string ConcentrationBand { get; set; } = "High Concentration";

    public double SingleSourceTvp { get; set; }

    public double SingleSourceCost { get; set; }

    public double TvpRetentionPercent { get; set; }

    public double CostDeltaVsSingleSource { get; set; }

    public List<OrderAllocationItemResult> Allocations { get; set; } = new();
}
