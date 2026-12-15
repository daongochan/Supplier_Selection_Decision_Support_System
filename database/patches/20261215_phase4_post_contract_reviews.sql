/* =====================================================================
   PATCH: 20261215_phase4_post_contract_reviews.sql
   Mục đích:
   1. Bổ sung bảng PostContractReviews lưu đánh giá KPI thực hiện hợp đồng sau khi hoàn tất Batch.
   2. Bổ sung trigger TR_PostContractReviews_ValidateCompletedBatch kiểm tra Batch Completed và Supplier hợp lệ.
   3. Bổ sung index IX_PostContractReviews_Supplier_Date.
   Tính chất: Idempotent - an toàn khi chạy lại nhiều lần.
   ===================================================================== */

-- 1. Bảng PostContractReviews
IF NOT EXISTS (
    SELECT 1
    FROM sys.tables
    WHERE name = N'PostContractReviews'
)
BEGIN
    PRINT N'Đang tạo bảng PostContractReviews...';
    CREATE TABLE dbo.PostContractReviews (
        ReviewID                   INT IDENTITY(1,1) NOT NULL,
        BatchID                    INT            NOT NULL,
        SupplierID                 INT            NOT NULL,
        ReviewedBy                 INT            NULL,
        OnTimeDeliveryRate         DECIMAL(5,2)   NOT NULL,
        QualityAcceptanceRate      DECIMAL(5,2)   NOT NULL,
        PriceComplianceRate        DECIMAL(5,2)   NOT NULL,
        ServiceResponsivenessScore DECIMAL(4,2)   NOT NULL,
        OverallKpiScore            DECIMAL(5,2)   NOT NULL,
        ReviewNotes                NVARCHAR(500)  NULL,
        ReviewedAt                 DATETIME2      NOT NULL CONSTRAINT DF_PostContract_ReviewedAt DEFAULT (SYSDATETIME()),
        CONSTRAINT PK_PostContractReviews PRIMARY KEY (ReviewID),
        CONSTRAINT FK_PostContractReviews_Batch    FOREIGN KEY (BatchID)    REFERENCES dbo.EvaluationBatches(BatchID),
        CONSTRAINT FK_PostContractReviews_Supplier FOREIGN KEY (SupplierID) REFERENCES dbo.Suppliers(SupplierID),
        CONSTRAINT FK_PostContractReviews_User     FOREIGN KEY (ReviewedBy) REFERENCES dbo.Users(UserID),
        CONSTRAINT CK_PostContract_OTD     CHECK (OnTimeDeliveryRate BETWEEN 0 AND 100),
        CONSTRAINT CK_PostContract_Quality CHECK (QualityAcceptanceRate BETWEEN 0 AND 100),
        CONSTRAINT CK_PostContract_Price   CHECK (PriceComplianceRate BETWEEN 0 AND 100),
        CONSTRAINT CK_PostContract_Service CHECK (ServiceResponsivenessScore BETWEEN 0 AND 10),
        CONSTRAINT CK_PostContract_Overall CHECK (OverallKpiScore BETWEEN 0 AND 100)
    );
    PRINT N'Đã tạo bảng PostContractReviews thành công.';
END
ELSE
BEGIN
    PRINT N'Bảng PostContractReviews đã tồn tại. Bỏ qua.';
END
GO

-- 2. Trigger TR_PostContractReviews_ValidateCompletedBatch
IF NOT EXISTS (
    SELECT 1
    FROM sys.triggers
    WHERE name = N'TR_PostContractReviews_ValidateCompletedBatch'
)
BEGIN
    PRINT N'Đang tạo trigger TR_PostContractReviews_ValidateCompletedBatch...';
    EXEC(N'
    CREATE TRIGGER TR_PostContractReviews_ValidateCompletedBatch
    ON PostContractReviews
    AFTER INSERT, UPDATE
    AS
    BEGIN
        SET NOCOUNT ON;
        IF EXISTS (
            SELECT 1 FROM inserted i
            INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
            WHERE eb.Status <> N''Completed''
        )
        BEGIN
            RAISERROR(N''Chỉ được ghi nhận đánh giá thực hiện hợp đồng cho đợt đánh giá đã hoàn tất (Completed).'', 16, 1);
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
            RAISERROR(N''SupplierID trong PostContractReviews phải thuộc danh sách BatchSuppliers của Batch tương ứng.'', 16, 1);
            ROLLBACK TRANSACTION;
            RETURN;
        END
    END;');
    PRINT N'Đã tạo trigger TR_PostContractReviews_ValidateCompletedBatch thành công.';
END
ELSE
BEGIN
    PRINT N'Trigger TR_PostContractReviews_ValidateCompletedBatch đã tồn tại. Bỏ qua.';
END
GO

-- 3. Index IX_PostContractReviews_Supplier_Date
IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_PostContractReviews_Supplier_Date'
      AND object_id = OBJECT_ID(N'dbo.PostContractReviews')
)
BEGIN
    PRINT N'Đang tạo index IX_PostContractReviews_Supplier_Date...';
    CREATE INDEX IX_PostContractReviews_Supplier_Date ON dbo.PostContractReviews(SupplierID, ReviewedAt DESC);
    PRINT N'Đã tạo index IX_PostContractReviews_Supplier_Date thành công.';
END
ELSE
BEGIN
    PRINT N'Index IX_PostContractReviews_Supplier_Date đã tồn tại. Bỏ qua.';
END
GO
