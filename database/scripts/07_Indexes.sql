/* =====================================================================
   7. INDEX BỔ SUNG
   ===================================================================== */

CREATE INDEX IX_Users_Role_Status               ON Users(Role, Status);
CREATE INDEX IX_EvaluationBatches_Group         ON EvaluationBatches(GroupID);
CREATE INDEX IX_EvaluationBatches_Status        ON EvaluationBatches(Status);
CREATE INDEX IX_EvaluationScores_Batch          ON EvaluationScores(BatchID);
CREATE INDEX IX_EvaluationScores_Supplier       ON EvaluationScores(SupplierID);
CREATE INDEX IX_EvaluationScores_Batch_Supplier ON EvaluationScores(BatchID, SupplierID);
CREATE INDEX IX_AHPPairwise_Batch               ON AHPPairwiseComparisons(BatchID);
CREATE INDEX IX_AHPPairwise_Batch_Row           ON AHPPairwiseComparisons(BatchID, CriteriaRowID);
CREATE INDEX IX_AHPPairwise_Batch_Col           ON AHPPairwiseComparisons(BatchID, CriteriaColID);
CREATE INDEX IX_AHPCriteriaWeights_Batch        ON AHPCriteriaWeights(BatchID);
CREATE INDEX IX_TopsisIdeal_Batch               ON TopsisIdealSolutions(BatchID);
CREATE INDEX IX_TopsisIdeal_Criteria            ON TopsisIdealSolutions(CriteriaID);
CREATE INDEX IX_TopsisResults_Batch_Rank        ON TopsisResults(BatchID, RankNo);
CREATE INDEX IX_TopsisResults_CC                ON TopsisResults(BatchID, ClosenessCoefficient DESC);
CREATE INDEX IX_Suppliers_Status                ON Suppliers(Status);
CREATE INDEX IX_AuditLogs_User_Time             ON AuditLogs(UserID, ActionTime);
CREATE INDEX IX_EvaluationBatches_CreatedAt      ON EvaluationBatches(CreatedAt DESC);
CREATE INDEX IX_Reports_BatchID_GeneratedAt     ON Reports(BatchID, GeneratedAt DESC);
CREATE INDEX IX_Approvals_BatchID_ApprovalDate  ON Approvals(BatchID, ApprovalDate DESC);
CREATE INDEX IX_AuditLogs_ActionTime            ON AuditLogs(ActionTime DESC);
CREATE INDEX IX_BatchRoundSnapshots_Batch       ON BatchRoundSnapshots(BatchID, CreatedAt DESC);
CREATE INDEX IX_AHPEvaluator_Batch              ON AHPEvaluatorAssignments(BatchID, Status);
CREATE INDEX IX_AHPEvalComp_Batch_User          ON AHPEvaluatorComparisons(BatchID, UserID);
CREATE INDEX IX_PostContractReviews_Supplier_Date ON PostContractReviews(SupplierID, ReviewedAt DESC);
CREATE INDEX IX_ContractDeliveries_Batch_Supplier ON ContractAwardDeliveries(BatchID, SupplierID);
CREATE INDEX IX_WebhookOutbox_Status_NextAttempt ON WebhookOutboxMessages(Status, NextAttemptAtUtc);
CREATE INDEX IX_AuthLoginAttempts_UpdatedAt ON AuthLoginAttempts(UpdatedAtUtc);
GO
