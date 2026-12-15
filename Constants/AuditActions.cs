namespace SupplierSelectionDSS.Constants;

public static class AuditActions
{
    public const string CreateUser = "Create User";
    public const string UpdateUser = "Update User";
    public const string CreateBatch = "Create Batch";
    public const string UpdateBatch = "Update Batch";
    public const string CloneBatch = "Clone Batch";
    public const string StartBatch = "Start Batch";
    public const string CancelBatch = "Cancel Batch";
    public const string SaveEvaluation = "Save Evaluation";
    public const string ImportEvaluation = "Import Evaluation";
    public const string SaveAHP = "Save AHP";
    public const string CalculateAHP = "Calculate AHP";
    public const string ManageAHPCommittee = "Manage AHP Committee";
    public const string SaveExpertAHP = "Save Expert AHP";
    public const string SubmitExpertAHP = "Submit Expert AHP";
    public const string AggregateGroupAHP = "Aggregate Group AHP";
    public const string CalculateTOPSIS = "Calculate TOPSIS";
    public const string Approve = "Approve";
    public const string Reject = "Reject";
    public const string Reevaluate = "Re-evaluate";
    public const string GeneratePdf = "Generate PDF";
    public const string GenerateExcel = "Generate Excel";
    public const string DownloadPdf = "Download PDF";
    public const string DownloadExcel = "Download Excel";
    public const string GenerateAiDecisionBrief = "Generate AI Decision Brief";
    public const string GenerateAiOverrideDraft = "Draft AI Override Justification";
    public const string ExtractAiRfqScores = "Extract AI RFQ Scores";
    public const string SuggestAiAhpMatrix = "Suggest AI AHP Matrix";
    public const string SimulateOrderAllocation = "Simulate Order Allocation";
    public const string ConfirmContractDelivery = "Confirm Contract Delivery";
    public const string RecordPostContractReview = "Record Post-Contract Review";
    public const string ExportAuditLogs = "Export Audit Logs";
    public const string LoginSuccess = "Login Success";
    public const string LoginFailed = "Login Failed";

    public static readonly string[] All =
    {
        CreateUser,
        UpdateUser,
        CreateBatch,
        UpdateBatch,
        CloneBatch,
        StartBatch,
        CancelBatch,
        SaveEvaluation,
        ImportEvaluation,
        SaveAHP,
        CalculateAHP,
        ManageAHPCommittee,
        SaveExpertAHP,
        SubmitExpertAHP,
        AggregateGroupAHP,
        CalculateTOPSIS,
        Approve,
        Reject,
        Reevaluate,
        GeneratePdf,
        GenerateExcel,
        DownloadPdf,
        DownloadExcel,
        GenerateAiDecisionBrief,
        GenerateAiOverrideDraft,
        ExtractAiRfqScores,
        SuggestAiAhpMatrix,
        SimulateOrderAllocation,
        ConfirmContractDelivery,
        RecordPostContractReview,
        ExportAuditLogs,
        LoginSuccess,
        LoginFailed
    };
}
