/* =====================================================================
   6. TRIGGER KIỂM TRA TÍNH TOÀN VẸN NGHIỆP VỤ
   ===================================================================== */

-- 6.1. EvaluationScores: Criteria phải thuộc BatchCriteria và Batch chưa đóng
CREATE TRIGGER TR_EvaluationScores_ValidateCriteria
ON EvaluationScores
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi dữ liệu khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchCriteria bc
            WHERE bc.BatchID = i.BatchID AND bc.CriteriaID = i.CriteriaID
        )
    )
    BEGIN
        RAISERROR(N'CriteriaID phải thuộc danh sách BatchCriteria của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.2. EvaluationScores: Supplier phải thuộc BatchSuppliers
CREATE TRIGGER TR_EvaluationScores_ValidateSupplier
ON EvaluationScores
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchSuppliers bs
            WHERE bs.BatchID = i.BatchID AND bs.SupplierID = i.SupplierID
        )
    )
    BEGIN
        RAISERROR(N'SupplierID phải thuộc danh sách BatchSuppliers của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.3. AHPPairwiseComparisons: CriteriaRowID & CriteriaColID phải thuộc BatchCriteria và Batch chưa đóng
CREATE TRIGGER TR_AHPPairwiseComparisons_ValidateCriteria
ON AHPPairwiseComparisons
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi ma trận AHP khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchCriteria bc
            WHERE bc.BatchID = i.BatchID AND bc.CriteriaID = i.CriteriaRowID
        )
        OR NOT EXISTS (
            SELECT 1 FROM BatchCriteria bc
            WHERE bc.BatchID = i.BatchID AND bc.CriteriaID = i.CriteriaColID
        )
    )
    BEGIN
        RAISERROR(N'CriteriaRowID và CriteriaColID phải thuộc danh sách BatchCriteria của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.4. AHPCriteriaWeights: Criteria phải thuộc BatchCriteria và Batch chưa đóng
CREATE TRIGGER TR_AHPCriteriaWeights_ValidateCriteria
ON AHPCriteriaWeights
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi trọng số AHP khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchCriteria bc
            WHERE bc.BatchID = i.BatchID AND bc.CriteriaID = i.CriteriaID
        )
    )
    BEGIN
        RAISERROR(N'CriteriaID phải thuộc danh sách BatchCriteria của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.5. TopsisIdealSolutions: Criteria phải thuộc BatchCriteria và Batch chưa đóng
CREATE TRIGGER TR_TopsisIdealSolutions_ValidateCriteria
ON TopsisIdealSolutions
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi kết quả TOPSIS khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchCriteria bc
            WHERE bc.BatchID = i.BatchID AND bc.CriteriaID = i.CriteriaID
        )
    )
    BEGIN
        RAISERROR(N'CriteriaID phải thuộc danh sách BatchCriteria của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.6. TopsisResults: Supplier phải thuộc BatchSuppliers và Batch chưa đóng
CREATE TRIGGER TR_TopsisResults_ValidateSupplier
ON TopsisResults
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi kết quả TOPSIS khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchSuppliers bs
            WHERE bs.BatchID = i.BatchID AND bs.SupplierID = i.SupplierID
        )
    )
    BEGIN
        RAISERROR(N'SupplierID phải thuộc danh sách BatchSuppliers của Batch tương ứng trước khi lưu kết quả TOPSIS.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.7. Approvals: SelectedSupplier phải thuộc BatchSuppliers (nếu có chọn) và không ghi đè quyết định đã chốt
CREATE TRIGGER TR_Approvals_ValidateSupplier
ON Approvals
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status = N'Cancelled'
           OR (
               eb.Status = N'Completed'
               AND EXISTS (
                   SELECT 1 FROM Approvals a
                   WHERE a.BatchID = i.BatchID
                     AND a.IsFinal = 1
                     AND a.ApprovalID NOT IN (SELECT ApprovalID FROM inserted)
               )
           )
    )
    BEGIN
        RAISERROR(N'Không thể thêm hoặc sửa quyết định khi đợt đánh giá đã chốt hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE i.SelectedSupplierID IS NOT NULL
           AND NOT EXISTS (
               SELECT 1 FROM BatchSuppliers bs
               WHERE bs.BatchID = i.BatchID AND bs.SupplierID = i.SelectedSupplierID
           )
    )
    BEGIN
        RAISERROR(N'SelectedSupplierID phải thuộc danh sách BatchSuppliers của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.8. AHPEvaluatorComparisons: CriteriaRowID & CriteriaColID phải thuộc BatchCriteria và Batch chưa đóng
CREATE TRIGGER TR_AHPEvaluatorComparisons_ValidateCriteria
ON AHPEvaluatorComparisons
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi ma trận AHP chuyên gia khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchCriteria bc
            WHERE bc.BatchID = i.BatchID AND bc.CriteriaID = i.CriteriaRowID
        )
        OR NOT EXISTS (
            SELECT 1 FROM BatchCriteria bc
            WHERE bc.BatchID = i.BatchID AND bc.CriteriaID = i.CriteriaColID
        )
    )
    BEGIN
        RAISERROR(N'CriteriaRowID và CriteriaColID phải thuộc danh sách BatchCriteria của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.9. PostContractReviews: Chỉ ghi nhận cho Batch Completed, Supplier thuộc BatchSuppliers, và KPI xác thực phải gắn hợp đồng đã xác nhận giao
CREATE TRIGGER TR_PostContractReviews_ValidateCompletedBatch
ON PostContractReviews
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status <> N'Completed'
    )
    BEGIN
        RAISERROR(N'Chỉ được ghi nhận đánh giá thực hiện hợp đồng cho đợt đánh giá đã hoàn tất (Completed).', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchSuppliers bs
            WHERE bs.BatchID = i.BatchID AND bs.SupplierID = i.SupplierID
        )
    )
    BEGIN
        RAISERROR(N'SupplierID trong PostContractReviews phải thuộc danh sách BatchSuppliers của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE (i.IsVerified = 1 OR i.DeliveryID IS NOT NULL)
          AND NOT EXISTS (
              SELECT 1 FROM ContractAwardDeliveries d
              WHERE d.DeliveryID = i.DeliveryID
                AND d.BatchID = i.BatchID
                AND d.SupplierID = i.SupplierID
                AND d.Status = N'Confirmed'
          )
    )
    BEGIN
        RAISERROR(N'KPI sau hợp đồng phải gắn với dòng xác nhận giao hợp đồng (ContractAwardDeliveries) hợp lệ của cùng đợt và nhà cung cấp.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.10. AHPResults: Chặn sửa khi Batch đã Completed hoặc Cancelled
CREATE TRIGGER TR_AHPResults_ValidateBatchState
ON AHPResults
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi kết quả AHP khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.11. AHPEvaluatorAssignments: Chặn sửa hội đồng khi Batch đã Completed hoặc Cancelled
CREATE TRIGGER TR_AHPEvaluatorAssignments_ValidateBatchState
ON AHPEvaluatorAssignments
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status IN (N'Completed', N'Cancelled')
    )
    BEGIN
        RAISERROR(N'Không thể thay đổi phân công hội đồng AHP khi đợt đánh giá đã hoàn tất hoặc đã hủy.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- 6.12. ContractAwardDeliveries: Chỉ cho xác nhận giao hàng cho Batch Completed có phê duyệt cuối và Supplier hợp lệ
CREATE TRIGGER TR_ContractAwardDeliveries_ValidateCompletedBatch
ON ContractAwardDeliveries
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i
        INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
        WHERE eb.Status <> N'Completed'
    )
    BEGIN
        RAISERROR(N'Chỉ được xác nhận giao hợp đồng cho đợt đánh giá đã hoàn tất (Completed).', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM Approvals a
            WHERE a.ApprovalID = i.ApprovalID
              AND a.BatchID = i.BatchID
              AND a.IsFinal = 1
              AND a.Status = N'Approved'
        )
    )
    BEGIN
        RAISERROR(N'ApprovalID trong ContractAwardDeliveries phải là phê duyệt cuối (IsFinal = 1) của cùng Batch.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1 FROM inserted i
        WHERE NOT EXISTS (
            SELECT 1 FROM BatchSuppliers bs
            WHERE bs.BatchID = i.BatchID AND bs.SupplierID = i.SupplierID
        )
    )
    BEGIN
        RAISERROR(N'SupplierID trong ContractAwardDeliveries phải thuộc danh sách BatchSuppliers của Batch tương ứng.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO
