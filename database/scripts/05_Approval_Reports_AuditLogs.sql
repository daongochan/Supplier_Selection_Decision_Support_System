/* =====================================================================
   5. NHÓM PHÊ DUYỆT / BÁO CÁO / NHẬT KÝ
   ===================================================================== */

-- 5.1. Phê duyệt lựa chọn nhà cung cấp
CREATE TABLE Approvals (
    ApprovalID          INT IDENTITY(1,1) NOT NULL,
    BatchID             INT            NOT NULL,
    SelectedSupplierID  INT            NULL,
    ApprovedBy          INT            NOT NULL,
    ApprovalDate        DATETIME2      NOT NULL CONSTRAINT DF_Approval_Date DEFAULT (SYSDATETIME()),
    Notes               NVARCHAR(500)  NULL,
    Status              NVARCHAR(25)   NOT NULL,
    IsFinal             BIT            NOT NULL CONSTRAINT DF_Approval_IsFinal DEFAULT (0),
    CONSTRAINT PK_Approvals PRIMARY KEY (ApprovalID),
    CONSTRAINT FK_Approval_Batch    FOREIGN KEY (BatchID)            REFERENCES EvaluationBatches(BatchID),
    CONSTRAINT FK_Approval_Supplier FOREIGN KEY (SelectedSupplierID) REFERENCES Suppliers(SupplierID),
    CONSTRAINT FK_Approval_User     FOREIGN KEY (ApprovedBy)         REFERENCES Users(UserID),
    CONSTRAINT CK_Approval_Status   CHECK (Status IN (N'Approved', N'Rejected', N'PendingReevaluation'))
);
GO

-- 5.2. Báo cáo xuất ra
CREATE TABLE Reports (
    ReportID     INT IDENTITY(1,1) NOT NULL,
    BatchID      INT            NOT NULL,
    ReportType   NVARCHAR(10)   NOT NULL,
    GeneratedBy  INT            NOT NULL,
    GeneratedAt  DATETIME2      NOT NULL CONSTRAINT DF_Report_GeneratedAt DEFAULT (SYSDATETIME()),
    FilePath     NVARCHAR(255)  NULL,
    CONSTRAINT PK_Reports PRIMARY KEY (ReportID),
    CONSTRAINT FK_Report_Batch FOREIGN KEY (BatchID)     REFERENCES EvaluationBatches(BatchID),
    CONSTRAINT FK_Report_User  FOREIGN KEY (GeneratedBy) REFERENCES Users(UserID),
    CONSTRAINT CK_Report_Type  CHECK (ReportType IN (N'PDF', N'Excel'))
);
GO

-- 5.3. Nhật ký hoạt động (Audit Log)
CREATE TABLE AuditLogs (
    LogID        INT IDENTITY(1,1) NOT NULL,
    UserID       INT            NULL,
    ActionType   NVARCHAR(50)   NOT NULL,
    TargetTable  NVARCHAR(50)   NULL,
    TargetID     INT            NULL,
    OldValue     NVARCHAR(MAX)  NULL,
    NewValue     NVARCHAR(MAX)  NULL,
    ActionTime   DATETIME2      NOT NULL CONSTRAINT DF_AuditLog_ActionTime DEFAULT (SYSDATETIME()),
    Description  NVARCHAR(500)  NULL,
    CONSTRAINT PK_AuditLogs PRIMARY KEY (LogID),
    CONSTRAINT FK_AuditLog_User FOREIGN KEY (UserID) REFERENCES Users(UserID)
);
GO

-- 5.4. Lưu vết ảnh chụp nhanh đợt đánh giá (Batch Round Snapshot)
CREATE TABLE BatchRoundSnapshots (
    SnapshotID          INT IDENTITY(1,1) NOT NULL,
    BatchID             INT            NOT NULL,
    ApprovalID          INT            NULL,
    SnapshotType        NVARCHAR(50)   NOT NULL,
    SnapshotData        NVARCHAR(MAX)  NOT NULL,
    CreatedAt           DATETIME2      NOT NULL CONSTRAINT DF_BatchRoundSnapshots_CreatedAt DEFAULT (SYSDATETIME()),
    CreatedBy           INT            NULL,
    CONSTRAINT PK_BatchRoundSnapshots PRIMARY KEY (SnapshotID),
    CONSTRAINT FK_BatchRoundSnapshots_Batch    FOREIGN KEY (BatchID)    REFERENCES EvaluationBatches(BatchID),
    CONSTRAINT FK_BatchRoundSnapshots_Approval FOREIGN KEY (ApprovalID) REFERENCES Approvals(ApprovalID),
    CONSTRAINT FK_BatchRoundSnapshots_User     FOREIGN KEY (CreatedBy)  REFERENCES Users(UserID)
);
GO

-- 5.5. Xác nhận giao nhận hợp đồng thực tế sau phê duyệt (Contract Award Deliveries)
CREATE TABLE ContractAwardDeliveries (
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
    CONSTRAINT FK_ContractDeliveries_Batch    FOREIGN KEY (BatchID)     REFERENCES EvaluationBatches(BatchID),
    CONSTRAINT FK_ContractDeliveries_Approval FOREIGN KEY (ApprovalID)  REFERENCES Approvals(ApprovalID),
    CONSTRAINT FK_ContractDeliveries_Supplier FOREIGN KEY (SupplierID)  REFERENCES Suppliers(SupplierID),
    CONSTRAINT FK_ContractDeliveries_User     FOREIGN KEY (ConfirmedBy) REFERENCES Users(UserID),
    CONSTRAINT CK_ContractDeliveries_Qty      CHECK (AwardedQuantity IS NULL OR AwardedQuantity > 0),
    CONSTRAINT CK_ContractDeliveries_Status   CHECK (Status IN (N'Confirmed', N'Revoked'))
);
GO

-- 5.6. Đánh giá hiệu suất thực hiện hợp đồng sau phê duyệt (Post-Contract Performance Feedback)
CREATE TABLE PostContractReviews (
    ReviewID                   INT IDENTITY(1,1) NOT NULL,
    BatchID                    INT            NOT NULL,
    SupplierID                 INT            NOT NULL,
    DeliveryID                 INT            NULL,
    ReviewedBy                 INT            NULL,
    ReviewPeriod               NVARCHAR(30)   NOT NULL,
    EvidenceReference          NVARCHAR(255)  NULL,
    ClientRequestId            NVARCHAR(64)   NOT NULL,
    IsVerified                 BIT            NOT NULL CONSTRAINT DF_PostContract_IsVerified DEFAULT (0),
    OnTimeDeliveryRate         DECIMAL(5,2)   NOT NULL,
    QualityAcceptanceRate      DECIMAL(5,2)   NOT NULL,
    PriceComplianceRate        DECIMAL(5,2)   NOT NULL,
    ServiceResponsivenessScore DECIMAL(4,2)   NOT NULL,
    OverallKpiScore            DECIMAL(5,2)   NOT NULL,
    ReviewNotes                NVARCHAR(500)  NULL,
    ReviewedAt                 DATETIME2      NOT NULL CONSTRAINT DF_PostContract_ReviewedAt DEFAULT (SYSDATETIME()),
    CONSTRAINT PK_PostContractReviews PRIMARY KEY (ReviewID),
    CONSTRAINT UQ_PostContract_Delivery_Period UNIQUE (DeliveryID, ReviewPeriod),
    CONSTRAINT UQ_PostContract_RequestId       UNIQUE (ClientRequestId),
    CONSTRAINT FK_PostContractReviews_Batch    FOREIGN KEY (BatchID)    REFERENCES EvaluationBatches(BatchID),
    CONSTRAINT FK_PostContractReviews_Supplier FOREIGN KEY (SupplierID) REFERENCES Suppliers(SupplierID),
    CONSTRAINT FK_PostContractReviews_Delivery FOREIGN KEY (DeliveryID) REFERENCES ContractAwardDeliveries(DeliveryID),
    CONSTRAINT FK_PostContractReviews_User     FOREIGN KEY (ReviewedBy) REFERENCES Users(UserID),
    CONSTRAINT CK_PostContract_OTD     CHECK (OnTimeDeliveryRate BETWEEN 0 AND 100),
    CONSTRAINT CK_PostContract_Quality CHECK (QualityAcceptanceRate BETWEEN 0 AND 100),
    CONSTRAINT CK_PostContract_Price   CHECK (PriceComplianceRate BETWEEN 0 AND 100),
    CONSTRAINT CK_PostContract_Service CHECK (ServiceResponsivenessScore BETWEEN 0 AND 10),
    CONSTRAINT CK_PostContract_Overall CHECK (OverallKpiScore BETWEEN 0 AND 100)
);
GO

-- 5.7. Hàng đợi Webhook giao dịch bền vững (Transactional Outbox)
CREATE TABLE WebhookOutboxMessages (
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
GO

-- 5.8. Quản lý khóa API đối tác tích hợp có phân quyền theo phạm vi (Scoped Integration Clients)
CREATE TABLE IntegrationApiClients (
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
GO

-- 5.9. Bộ đếm đăng nhập sai nguyên tử giữa nhiều máy (Multi-Instance Atomic Lockout)
CREATE TABLE AuthLoginAttempts (
    AttemptKey         NVARCHAR(200) NOT NULL,
    FailedCount        INT           NOT NULL CONSTRAINT DF_AuthLoginAttempts_Count DEFAULT (0),
    WindowStartedAtUtc DATETIME2     NOT NULL,
    LockoutUntilUtc    DATETIME2     NULL,
    UpdatedAtUtc       DATETIME2     NOT NULL CONSTRAINT DF_AuthLoginAttempts_UpdatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_AuthLoginAttempts PRIMARY KEY (AttemptKey)
);
GO

-- 5.10. Kho lưu khóa DataProtection dùng chung trên SQL Server
CREATE TABLE DataProtectionKeys (
    KeyID        INT IDENTITY(1,1) NOT NULL,
    FriendlyName NVARCHAR(255)  NULL,
    XmlData      NVARCHAR(MAX)  NOT NULL,
    CreatedAtUtc DATETIME2      NOT NULL CONSTRAINT DF_DataProtectionKeys_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_DataProtectionKeys PRIMARY KEY (KeyID)
);
GO
