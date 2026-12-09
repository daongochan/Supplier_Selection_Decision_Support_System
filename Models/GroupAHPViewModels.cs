namespace SupplierSelectionDSS.Models;

public class GroupAHPCommitteeMemberInput
{
    public bool Selected { get; set; }
    public int UserId { get; set; }
    public decimal ExpertWeight { get; set; } = 1.0m;
}

public class GroupAHPCommitteeSaveInputModel
{
    public int BatchId { get; set; }
    public string? RowVersion { get; set; }
    public List<GroupAHPCommitteeMemberInput> Members { get; set; } = new();
}

public class GroupAHPEvaluatorStatusViewModel
{
    public int AssignmentId { get; set; }
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public decimal ExpertWeight { get; set; }
    public double NormalizedWeightPercent { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTime AssignedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public double? IndividualCR { get; set; }
    public bool? IsConsistent { get; set; }
    public double? ConsensusDivergenceIndex { get; set; }
    public double? ExtremeJudgmentPercent { get; set; }
    public string BiasAlertLevel { get; set; } = "Pending";
    public string? BiasDiagnosticNote { get; set; }
}

public class GroupAHPEligibleExpertViewModel
{
    public int UserId { get; set; }
    public string Username { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public bool IsAssigned { get; set; }
    public decimal ExpertWeight { get; set; } = 1.0m;
    public string? AssignmentStatus { get; set; }
}

public class GroupAHPExpertJudgmentItem
{
    public int UserId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public decimal ComparisonValue { get; set; }
    public string DisplayCode { get; set; } = string.Empty;
}

public class GroupAHPPairConsensusViewModel
{
    public int CriteriaRowId { get; set; }
    public string CriteriaRowCode { get; set; } = string.Empty;
    public string CriteriaRowName { get; set; } = string.Empty;
    public int CriteriaColId { get; set; }
    public string CriteriaColCode { get; set; } = string.Empty;
    public string CriteriaColName { get; set; } = string.Empty;
    public double AggregatedValue { get; set; }
    public string AggregatedDisplayCode { get; set; } = string.Empty;
    public double GeometricStdDev { get; set; }
    public bool IsHighDisagreement { get; set; }
    public List<GroupAHPExpertJudgmentItem> ExpertJudgments { get; set; } = new();
}

public class GroupAHPConsensusPreviewViewModel
{
    public bool HasPreview { get; set; }
    public bool CanAggregate { get; set; }
    public int SubmittedCount { get; set; }
    public int ConsistentSubmittedCount { get; set; }
    public int TotalAssignedCount { get; set; }
    public double GroupLambdaMax { get; set; }
    public double GroupCI { get; set; }
    public double GroupRI { get; set; }
    public double GroupCR { get; set; }
    public bool IsGroupConsistent { get; set; }
    public double MeanGeometricStdDev { get; set; }
    public double MaxGeometricStdDev { get; set; }
    public int HighDisagreementCount { get; set; }
    public double ConsensusScorePercent { get; set; }
    public string? BlockReason { get; set; }
    public List<AHPWeightViewModel> Weights { get; set; } = new();
    public List<GroupAHPPairConsensusViewModel> PairConsensus { get; set; } = new();
}

public class GroupAHPWorkspaceViewModel
{
    public bool SchemaAvailable { get; set; } = true;
    public bool IsCommitteeMode => Assignments.Count > 0;
    public int? CurrentUserId { get; set; }
    public bool IsCurrentUserAssigned { get; set; }
    public GroupAHPEvaluatorStatusViewModel? CurrentUserAssignment { get; set; }
    public Dictionary<string, decimal> CurrentUserValues { get; set; } = new();
    public List<AHPInconsistencySuggestionViewModel> CurrentUserSuggestions { get; set; } = new();
    public List<AhpTransitivityCycleViewModel> CurrentUserTransitivityCycles { get; set; } = new();
    public List<GroupAHPEvaluatorStatusViewModel> Assignments { get; set; } = new();
    public List<GroupAHPEligibleExpertViewModel> EligibleExperts { get; set; } = new();
    public GroupAHPConsensusPreviewViewModel? ConsensusPreview { get; set; }
}
