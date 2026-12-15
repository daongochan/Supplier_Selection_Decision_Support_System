/* =====================================================================
   PATCH: 20261216_phase5_integrity_and_enterprise_readiness.sql
   Mục đích:
   Nâng cấp an toàn từ schema v1.9.0 lên phiên bản bảo đảm toàn vẹn quyết định,
   hợp đồng giao nhận thực tế, transactional outbox, partner API scopes,
   và trạng thái dùng chung giữa nhiều máy (F01, F02, F06, F08, F10, F11).

   Cách dùng an toàn (SQLCMD Mode bắt buộc chỉ rõ DB đích):
     sqlcmd -S <Server> -E -C -b -d <TargetDatabase> -v ExpectedDatabase=<TargetDatabase> -i database/patches/20261216_phase5_integrity_and_enterprise_readiness.sql

   Tính chất:
   - Chặn thực thi trên master, model, msdb, tempdb hoặc DB không khớp ExpectedDatabase.
   - Kiểm tra schema nền v1.9.0 trước khi chạy DDL bất kỳ.
   - Idempotent: an toàn khi chạy lại nhiều lần mà không mất dữ liệu cũ.
   ===================================================================== */

SET NOCOUNT ON;
SET XACT_ABORT ON;

-- 0. SAFETY GUARD: Kiểm tra DB đích và schema nền trước DDL
DECLARE @CurrentDb NVARCHAR(128) = DB_NAME();
DECLARE @ExpectedDb NVARCHAR(128) = NULLIF(LTRIM(RTRIM(N'$(ExpectedDatabase)')), N'$' + N'(ExpectedDatabase)');

IF LOWER(@CurrentDb) IN (N'master', N'model', N'msdb', N'tempdb')
BEGIN
    RAISERROR(N'ABORTED: Refusing to run upgrade patch on system database [%s]. Specify -d <TargetDatabase>.', 16, 1, @CurrentDb);
    SET NOEXEC ON;
END

IF @ExpectedDb IS NOT NULL AND @ExpectedDb <> N'' AND @CurrentDb <> @ExpectedDb
BEGIN
    RAISERROR(N'ABORTED: Connected database [%s] does not match ExpectedDatabase [%s].', 16, 1, @CurrentDb, @ExpectedDb);
    SET NOEXEC ON;
END

IF OBJECT_ID(N'dbo.EvaluationBatches', N'U') IS NULL
   OR OBJECT_ID(N'dbo.Approvals', N'U') IS NULL
   OR OBJECT_ID(N'dbo.BatchRoundSnapshots', N'U') IS NULL
   OR OBJECT_ID(N'dbo.PostContractReviews', N'U') IS NULL
BEGIN
    RAISERROR(N'ABORTED: Database [%s] does not contain required v1.9.0 baseline tables (EvaluationBatches, Approvals, BatchRoundSnapshots, PostContractReviews).', 16, 1, @CurrentDb);
    SET NOEXEC ON;
END
GO

-- 1. AHPResults: AhpMode + InputFingerprint + CK_AHPResults_Mode
IF COL_LENGTH(N'dbo.AHPResults', N'AhpMode') IS NULL
BEGIN
    ALTER TABLE dbo.AHPResults ADD AhpMode NVARCHAR(20) NULL;
END
GO

IF COL_LENGTH(N'dbo.AHPResults', N'InputFingerprint') IS NULL
BEGIN
    ALTER TABLE dbo.AHPResults ADD InputFingerprint NVARCHAR(64) NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_AHPResults_Mode' AND parent_object_id = OBJECT_ID(N'dbo.AHPResults'))
BEGIN
    ALTER TABLE dbo.AHPResults ADD CONSTRAINT CK_AHPResults_Mode CHECK (AhpMode IS NULL OR AhpMode IN (N'Single', N'Group'));
END
GO

-- 2. TopsisResults: InputFingerprint
IF COL_LENGTH(N'dbo.TopsisResults', N'InputFingerprint') IS NULL
BEGIN
    ALTER TABLE dbo.TopsisResults ADD InputFingerprint NVARCHAR(64) NULL;
END
GO

-- 3. BatchRoundSnapshots: ApprovalID + FK_BatchRoundSnapshots_Approval
IF COL_LENGTH(N'dbo.BatchRoundSnapshots', N'ApprovalID') IS NULL
BEGIN
    ALTER TABLE dbo.BatchRoundSnapshots ADD ApprovalID INT NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_BatchRoundSnapshots_Approval' AND parent_object_id = OBJECT_ID(N'dbo.BatchRoundSnapshots'))
BEGIN
    ALTER TABLE dbo.BatchRoundSnapshots ADD CONSTRAINT FK_BatchRoundSnapshots_Approval FOREIGN KEY (ApprovalID) REFERENCES dbo.Approvals(ApprovalID);
END
GO

-- 4. Bảng mới ContractAwardDeliveries
IF OBJECT_ID(N'dbo.ContractAwardDeliveries', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.ContractAwardDeliveries (
        DeliveryID              INT IDENTITY(1,1) NOT NULL,
        BatchID                 INT            NOT NULL,
        ApprovalID              INT            NOT NULL,
        SupplierID              INT            NOT NULL,
        ContractReference       NVARCHAR(100)  NOT NULL,
        DeliveryPeriod          NVARCHAR(30)   NOT NULL,
        AwardedQuantity         DECIMAL(18,4)  NULL,
        EvidenceSource          NVARCHAR(255)  NOT NULL,
        SplitAwardJustification NVARCHAR(500)  NULL,
        ConfirmedBy             INT            NOT NULL,
        ConfirmedAt             DATETIME2      NOT NULL CONSTRAINT DF_ContractDeliveries_ConfirmedAt DEFAULT (SYSDATETIME()),
        Status                  NVARCHAR(20)   NOT NULL CONSTRAINT DF_ContractDeliveries_Status DEFAULT (N'Confirmed'),
        CONSTRAINT PK_ContractAwardDeliveries PRIMARY KEY (DeliveryID),
        CONSTRAINT UQ_ContractDeliveries_Ref UNIQUE (BatchID, SupplierID, ContractReference),
        CONSTRAINT FK_ContractDeliveries_Batch    FOREIGN KEY (BatchID)     REFERENCES dbo.EvaluationBatches(BatchID),
        CONSTRAINT FK_ContractDeliveries_Approval FOREIGN KEY (ApprovalID)  REFERENCES dbo.Approvals(ApprovalID),
        CONSTRAINT FK_ContractDeliveries_Supplier FOREIGN KEY (SupplierID)  REFERENCES dbo.Suppliers(SupplierID),
        CONSTRAINT FK_ContractDeliveries_User     FOREIGN KEY (ConfirmedBy) REFERENCES dbo.Users(UserID),
        CONSTRAINT CK_ContractDeliveries_Qty      CHECK (AwardedQuantity IS NULL OR AwardedQuantity > 0),
        CONSTRAINT CK_ContractDeliveries_Status   CHECK (Status IN (N'Confirmed', N'Revoked'))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ContractDeliveries_Batch_Supplier' AND object_id = OBJECT_ID(N'dbo.ContractAwardDeliveries'))
BEGIN
    CREATE INDEX IX_ContractDeliveries_Batch_Supplier ON dbo.ContractAwardDeliveries(BatchID, SupplierID);
END
GO

-- 5. PostContractReviews: Cách ly KPI cũ và bổ sung ràng buộc hợp đồng thực tế
IF COL_LENGTH(N'dbo.PostContractReviews', N'DeliveryID') IS NULL
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD DeliveryID INT NULL;
END
GO

IF COL_LENGTH(N'dbo.PostContractReviews', N'ReviewPeriod') IS NULL
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD ReviewPeriod NVARCHAR(30) NULL;
END
GO

IF COL_LENGTH(N'dbo.PostContractReviews', N'EvidenceReference') IS NULL
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD EvidenceReference NVARCHAR(255) NULL;
END
GO

IF COL_LENGTH(N'dbo.PostContractReviews', N'ClientRequestId') IS NULL
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD ClientRequestId NVARCHAR(64) NULL;
END
GO

IF COL_LENGTH(N'dbo.PostContractReviews', N'IsVerified') IS NULL
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD IsVerified BIT NOT NULL CONSTRAINT DF_PostContract_IsVerified DEFAULT (0);
END
GO

-- Backfill dữ liệu KPI cũ (chỉ đánh dấu LEGACY cho các bản ghi chưa xác minh, không tự sinh hợp đồng giả)
UPDATE dbo.PostContractReviews
SET ReviewPeriod = CONCAT(N'LEGACY-', ReviewID)
WHERE ReviewPeriod IS NULL OR LTRIM(RTRIM(ReviewPeriod)) = N'';

UPDATE dbo.PostContractReviews
SET ClientRequestId = CONCAT(N'LEGACY-REQ-', ReviewID)
WHERE ClientRequestId IS NULL OR LTRIM(RTRIM(ClientRequestId)) = N'';
GO

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PostContractReviews') AND name = N'ReviewPeriod' AND is_nullable = 1)
BEGIN
    ALTER TABLE dbo.PostContractReviews ALTER COLUMN ReviewPeriod NVARCHAR(30) NOT NULL;
END
GO

IF EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.PostContractReviews') AND name = N'ClientRequestId' AND is_nullable = 1)
BEGIN
    ALTER TABLE dbo.PostContractReviews ALTER COLUMN ClientRequestId NVARCHAR(64) NOT NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = N'FK_PostContractReviews_Delivery' AND parent_object_id = OBJECT_ID(N'dbo.PostContractReviews'))
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD CONSTRAINT FK_PostContractReviews_Delivery FOREIGN KEY (DeliveryID) REFERENCES dbo.ContractAwardDeliveries(DeliveryID);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_PostContract_Delivery_Period' AND parent_object_id = OBJECT_ID(N'dbo.PostContractReviews'))
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD CONSTRAINT UQ_PostContract_Delivery_Period UNIQUE (DeliveryID, ReviewPeriod);
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'UQ_PostContract_RequestId' AND parent_object_id = OBJECT_ID(N'dbo.PostContractReviews'))
BEGIN
    ALTER TABLE dbo.PostContractReviews ADD CONSTRAINT UQ_PostContract_RequestId UNIQUE (ClientRequestId);
END
GO

-- 6. Bảng mới WebhookOutboxMessages, IntegrationApiClients, AuthLoginAttempts, DataProtectionKeys
IF OBJECT_ID(N'dbo.WebhookOutboxMessages', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.WebhookOutboxMessages (
        OutboxID         INT IDENTITY(1,1) NOT NULL,
        EventId          NVARCHAR(64)   NOT NULL,
        EventType        NVARCHAR(80)   NOT NULL,
        TargetUrl        NVARCHAR(500)  NOT NULL,
        PayloadJson      NVARCHAR(MAX)  NOT NULL,
        Status           NVARCHAR(25)   NOT NULL CONSTRAINT DF_WebhookOutbox_Status DEFAULT (N'Pending'),
        AttemptCount     INT            NOT NULL CONSTRAINT DF_WebhookOutbox_Attempts DEFAULT (0),
        MaxAttempts      INT            NOT NULL CONSTRAINT DF_WebhookOutbox_MaxAttempts DEFAULT (5),
        NextAttemptAtUtc DATETIME2      NOT NULL CONSTRAINT DF_WebhookOutbox_NextAttempt DEFAULT (SYSUTCDATETIME()),
        CreatedAtUtc     DATETIME2      NOT NULL CONSTRAINT DF_WebhookOutbox_CreatedAt DEFAULT (SYSUTCDATETIME()),
        DeliveredAtUtc   DATETIME2      NULL,
        LastHttpStatus   INT            NULL,
        LastError        NVARCHAR(500)  NULL,
        CONSTRAINT PK_WebhookOutboxMessages PRIMARY KEY (OutboxID),
        CONSTRAINT UQ_WebhookOutbox_Event_Target UNIQUE (EventId, TargetUrl),
        CONSTRAINT CK_WebhookOutbox_Status CHECK (Status IN (N'Pending', N'Processing', N'Delivered', N'DeadLetter'))
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_WebhookOutbox_Status_NextAttempt' AND object_id = OBJECT_ID(N'dbo.WebhookOutboxMessages'))
BEGIN
    CREATE INDEX IX_WebhookOutbox_Status_NextAttempt ON dbo.WebhookOutboxMessages(Status, NextAttemptAtUtc);
END
GO

IF OBJECT_ID(N'dbo.IntegrationApiClients', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.IntegrationApiClients (
        ClientID      INT IDENTITY(1,1) NOT NULL,
        ClientCode    NVARCHAR(50)   NOT NULL,
        ClientName    NVARCHAR(150)  NOT NULL,
        ApiKeyHash    NVARCHAR(128)  NOT NULL,
        AllowedScopes NVARCHAR(255)  NOT NULL,
        Status        NVARCHAR(20)   NOT NULL CONSTRAINT DF_IntegrationApiClients_Status DEFAULT (N'Active'),
        CreatedAtUtc  DATETIME2      NOT NULL CONSTRAINT DF_IntegrationApiClients_CreatedAt DEFAULT (SYSUTCDATETIME()),
        RevokedAtUtc  DATETIME2      NULL,
        LastUsedAtUtc DATETIME2      NULL,
        CONSTRAINT PK_IntegrationApiClients PRIMARY KEY (ClientID),
        CONSTRAINT UQ_IntegrationApiClients_Code UNIQUE (ClientCode),
        CONSTRAINT CK_IntegrationApiClients_Status CHECK (Status IN (N'Active', N'Revoked'))
    );
END
GO

IF OBJECT_ID(N'dbo.AuthLoginAttempts', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AuthLoginAttempts (
        AttemptKey         NVARCHAR(200) NOT NULL,
        FailedCount        INT           NOT NULL CONSTRAINT DF_AuthLoginAttempts_Count DEFAULT (0),
        WindowStartedAtUtc DATETIME2     NOT NULL,
        LockoutUntilUtc    DATETIME2     NULL,
        UpdatedAtUtc       DATETIME2     NOT NULL CONSTRAINT DF_AuthLoginAttempts_UpdatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_AuthLoginAttempts PRIMARY KEY (AttemptKey)
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AuthLoginAttempts_UpdatedAt' AND object_id = OBJECT_ID(N'dbo.AuthLoginAttempts'))
BEGIN
    CREATE INDEX IX_AuthLoginAttempts_UpdatedAt ON dbo.AuthLoginAttempts(UpdatedAtUtc);
END
GO

IF OBJECT_ID(N'dbo.DataProtectionKeys', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.DataProtectionKeys (
        KeyID        INT IDENTITY(1,1) NOT NULL,
        FriendlyName NVARCHAR(255)  NULL,
        XmlData      NVARCHAR(MAX)  NOT NULL,
        CreatedAtUtc DATETIME2      NOT NULL CONSTRAINT DF_DataProtectionKeys_CreatedAt DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_DataProtectionKeys PRIMARY KEY (KeyID)
    );
END
GO

-- 7. Tạo mới / cập nhật các Trigger bảo vệ toàn vẹn
CREATE OR ALTER TRIGGER TR_PostContractReviews_ValidateCompletedBatch
ON dbo.PostContractReviews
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

CREATE OR ALTER TRIGGER TR_AHPResults_ValidateBatchState
ON dbo.AHPResults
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

CREATE OR ALTER TRIGGER TR_AHPEvaluatorAssignments_ValidateBatchState
ON dbo.AHPEvaluatorAssignments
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

CREATE OR ALTER TRIGGER TR_ContractAwardDeliveries_ValidateCompletedBatch
ON dbo.ContractAwardDeliveries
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

SET NOEXEC OFF;
GO
PRINT N'[OK] Patch 20261216_phase5_integrity_and_enterprise_readiness.sql applied successfully.';
GO
