/* =====================================================================
   PATCH: 20261208_phase2_group_ahp.sql
   Mục đích:
   1. Bổ sung bảng AHPEvaluatorAssignments & AHPEvaluatorComparisons phục vụ Group AHP đa chuyên gia (AIJ).
   2. Bổ sung trigger TR_AHPEvaluatorComparisons_ValidateCriteria bảo vệ phạm vi tiêu chí & trạng thái đóng.
   3. Bổ sung 2 index: IX_AHPEvaluator_Batch, IX_AHPEvalComp_Batch_User.
   Tính chất: Idempotent - an toàn khi chạy lại nhiều lần.
   ===================================================================== */

-- 1. Bảng AHPEvaluatorAssignments
IF NOT EXISTS (
    SELECT 1
    FROM sys.tables
    WHERE name = N'AHPEvaluatorAssignments'
)
BEGIN
    PRINT N'Đang tạo bảng AHPEvaluatorAssignments...';
    CREATE TABLE dbo.AHPEvaluatorAssignments (
        AssignmentID  INT IDENTITY(1,1) NOT NULL,
        BatchID       INT            NOT NULL,
        UserID        INT            NOT NULL,
        ExpertWeight  DECIMAL(5,4)   NOT NULL CONSTRAINT DF_AHPEvalAssign_Weight DEFAULT (1.0000),
        Status        NVARCHAR(20)   NOT NULL CONSTRAINT DF_AHPEvalAssign_Status DEFAULT (N'Assigned'),
        AssignedAt    DATETIME2      NOT NULL CONSTRAINT DF_AHPEvalAssign_AssignedAt DEFAULT (SYSDATETIME()),
        SubmittedAt   DATETIME2      NULL,
        IndividualCR  DECIMAL(10,6)  NULL,
        IsConsistent  BIT            NULL,
        CONSTRAINT PK_AHPEvaluatorAssignments PRIMARY KEY (AssignmentID),
        CONSTRAINT UQ_AHPEvaluator UNIQUE (BatchID, UserID),
        CONSTRAINT FK_AHPEvaluator_Batch FOREIGN KEY (BatchID) REFERENCES dbo.EvaluationBatches(BatchID),
        CONSTRAINT FK_AHPEvaluator_User  FOREIGN KEY (UserID)  REFERENCES dbo.Users(UserID),
        CONSTRAINT CK_AHPEvaluator_Weight CHECK (ExpertWeight > 0 AND ExpertWeight <= 10),
        CONSTRAINT CK_AHPEvaluator_Status CHECK (Status IN (N'Assigned', N'Draft', N'Submitted'))
    );
    PRINT N'Đã tạo bảng AHPEvaluatorAssignments thành công.';
END
ELSE
BEGIN
    PRINT N'Bảng AHPEvaluatorAssignments đã tồn tại. Bỏ qua.';
END
GO

-- 2. Bảng AHPEvaluatorComparisons
IF NOT EXISTS (
    SELECT 1
    FROM sys.tables
    WHERE name = N'AHPEvaluatorComparisons'
)
BEGIN
    PRINT N'Đang tạo bảng AHPEvaluatorComparisons...';
    CREATE TABLE dbo.AHPEvaluatorComparisons (
        EvaluatorComparisonID INT IDENTITY(1,1) NOT NULL,
        BatchID               INT            NOT NULL,
        UserID                INT            NOT NULL,
        CriteriaRowID         INT            NOT NULL,
        CriteriaColID         INT            NOT NULL,
        ComparisonValue       DECIMAL(10,4)  NOT NULL,
        EvaluatedAt           DATETIME2      NOT NULL CONSTRAINT DF_AHPEvalComp_EvaluatedAt DEFAULT (SYSDATETIME()),
        CONSTRAINT PK_AHPEvaluatorComparisons PRIMARY KEY (EvaluatorComparisonID),
        CONSTRAINT UQ_AHPEvalComp UNIQUE (BatchID, UserID, CriteriaRowID, CriteriaColID),
        CONSTRAINT FK_AHPEvalComp_Batch   FOREIGN KEY (BatchID)       REFERENCES dbo.EvaluationBatches(BatchID),
        CONSTRAINT FK_AHPEvalComp_User    FOREIGN KEY (UserID)        REFERENCES dbo.Users(UserID),
        CONSTRAINT FK_AHPEvalComp_CritRow FOREIGN KEY (CriteriaRowID) REFERENCES dbo.Criteria(CriteriaID),
        CONSTRAINT FK_AHPEvalComp_CritCol FOREIGN KEY (CriteriaColID) REFERENCES dbo.Criteria(CriteriaID),
        CONSTRAINT CK_AHPEvalComp_Value   CHECK (ComparisonValue BETWEEN 0.1111 AND 9),
        CONSTRAINT CK_AHPEvalComp_Diagonal CHECK (
            (CriteriaRowID = CriteriaColID AND ComparisonValue = 1)
            OR (CriteriaRowID <> CriteriaColID)
        )
    );
    PRINT N'Đã tạo bảng AHPEvaluatorComparisons thành công.';
END
ELSE
BEGIN
    PRINT N'Bảng AHPEvaluatorComparisons đã tồn tại. Bỏ qua.';
END
GO

-- 3. Trigger TR_AHPEvaluatorComparisons_ValidateCriteria
IF NOT EXISTS (
    SELECT 1
    FROM sys.triggers
    WHERE name = N'TR_AHPEvaluatorComparisons_ValidateCriteria'
)
BEGIN
    PRINT N'Đang tạo trigger TR_AHPEvaluatorComparisons_ValidateCriteria...';
    EXEC(N'
    CREATE TRIGGER TR_AHPEvaluatorComparisons_ValidateCriteria
    ON AHPEvaluatorComparisons
    AFTER INSERT, UPDATE
    AS
    BEGIN
        SET NOCOUNT ON;
        IF EXISTS (
            SELECT 1 FROM inserted i
            INNER JOIN EvaluationBatches eb ON eb.BatchID = i.BatchID
            WHERE eb.Status IN (N''Completed'', N''Cancelled'')
        )
        BEGIN
            RAISERROR(N''Không thể thay đổi ma trận AHP chuyên gia khi đợt đánh giá đã hoàn tất hoặc đã hủy.'', 16, 1);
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
            RAISERROR(N''CriteriaRowID và CriteriaColID phải thuộc danh sách BatchCriteria của Batch tương ứng.'', 16, 1);
            ROLLBACK TRANSACTION;
            RETURN;
        END
    END;');
    PRINT N'Đã tạo trigger TR_AHPEvaluatorComparisons_ValidateCriteria thành công.';
END
ELSE
BEGIN
    PRINT N'Trigger TR_AHPEvaluatorComparisons_ValidateCriteria đã tồn tại. Bỏ qua.';
END
GO

-- 4. Indexes cho Group AHP
IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_AHPEvaluator_Batch'
      AND object_id = OBJECT_ID(N'dbo.AHPEvaluatorAssignments')
)
BEGIN
    PRINT N'Đang tạo index IX_AHPEvaluator_Batch...';
    CREATE INDEX IX_AHPEvaluator_Batch ON dbo.AHPEvaluatorAssignments(BatchID, Status);
    PRINT N'Đã tạo index IX_AHPEvaluator_Batch thành công.';
END
GO

IF NOT EXISTS (
    SELECT 1
    FROM sys.indexes
    WHERE name = N'IX_AHPEvalComp_Batch_User'
      AND object_id = OBJECT_ID(N'dbo.AHPEvaluatorComparisons')
)
BEGIN
    PRINT N'Đang tạo index IX_AHPEvalComp_Batch_User...';
    CREATE INDEX IX_AHPEvalComp_Batch_User ON dbo.AHPEvaluatorComparisons(BatchID, UserID);
    PRINT N'Đã tạo index IX_AHPEvalComp_Batch_User thành công.';
END
GO
