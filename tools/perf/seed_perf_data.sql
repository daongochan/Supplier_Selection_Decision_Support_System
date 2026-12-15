/* =====================================================================
   SUPPLIER SELECTION DSS - BENCHMARK SEED DATA (PERFORMANCE TESTING ONLY)
   Execution context is set by caller (e.g. sqlcmd -d <target_perf_db>)
   Triggers remain ENABLED throughout seeding.
   ===================================================================== */

SET NOCOUNT ON;

-- 1. Thêm các nhóm hàng hoá (ProductGroups) để đủ 10 nhóm
IF NOT EXISTS (SELECT 1 FROM ProductGroups WHERE GroupCode = N'PG02')
BEGIN
    INSERT INTO ProductGroups (GroupCode, GroupName, Description) VALUES
    (N'PG02', N'Linh kiện cơ khí chính xác', N'Gia công cơ khí, tiện, phay CNC và phụ kiện kim khí'),
    (N'PG03', N'Bao bì và thùng carton công nghiệp', N'Vật tư đóng gói tiêu chuẩn xuất khẩu'),
    (N'PG04', N'Hóa chất phụ trợ sản xuất', N'Dung môi, chất tẩy rửa công nghiệp và phụ gia tạo màu'),
    (N'PG05', N'Linh kiện điện tử bán dẫn', N'IC, vi điều khiển, tụ điện và bảng mạch PCB'),
    (N'PG06', N'Dịch vụ vận tải & logistics', N'Giao vận nội địa và logistics đường biển'),
    (N'PG07', N'Dụng cụ bảo hộ lao động', N'Trang thiết bị bảo hộ, nón, giày, găng tay chống tĩnh điện'),
    (N'PG08', N'Nhựa kỹ thuật & hạt nhựa PVC', N'Nguyên liệu ép phun và đùn ống kỹ thuật'),
    (N'PG09', N'Vật tư văn phòng phẩm & IT', N'Thiết bị mạng, máy in, mực in và văn phòng phẩm'),
    (N'PG10', N'Thiết bị đo lường & hiệu chuẩn', N'Thước kẹp, máy đo quang học, cảm biến kiểm tra KCS');
END
GO

-- 2. Thêm các tiêu chí mẫu (Criteria) để đủ 12 tiêu chí
IF NOT EXISTS (SELECT 1 FROM Criteria WHERE CriteriaCode = N'C07')
BEGIN
    INSERT INTO Criteria (CriteriaCode, CriteriaName, CriteriaType, Unit, Description) VALUES
    (N'C07', N'Tỷ lệ giao hàng đúng hẹn (OTIF)', N'Benefit', N'%', N'Tỷ lệ số đơn hàng giao đúng hạn và đầy đủ số lượng'),
    (N'C08', N'Thời hạn thanh toán công nợ',      N'Benefit', N'Ngày', N'Số ngày cho phép chậm trả sau khi nhận hóa đơn'),
    (N'C09', N'Chứng chỉ chất lượng quốc tế',     N'Benefit', N'Điểm', N'ISO 9001, ISO 14001, IATF 16949 (thang 0-10)'),
    (N'C10', N'Chi phí vận chuyển & bốc dỡ',       N'Cost',    N'VND',  N'Chi phí phụ trội cho vận chuyển đến kho nhà máy'),
    (N'C11', N'Mức độ linh hoạt thay đổi đơn',    N'Benefit', N'Điểm', N'Khả năng điều chỉnh tăng/giảm đơn gấp 3 ngày (thang 0-10)'),
    (N'C12', N'Tỷ lệ phế phẩm khi kiểm tra đầu vào', N'Cost',  N'%', N'Tỷ lệ phần trăm lô hàng lỗi qua kiểm định QA');
END
GO

-- 3. Sinh thêm Nhà cung cấp để tổng cộng đạt 200 nhà cung cấp (SUP001 -> SUP200)
DECLARE @CurSuppliers INT = (SELECT COUNT(*) FROM Suppliers);
IF @CurSuppliers < 200
BEGIN
    DECLARE @sIndex INT = 5;
    WHILE (SELECT COUNT(*) FROM Suppliers) < 200 AND @sIndex <= 400
    BEGIN
        DECLARE @sCode NVARCHAR(20) = N'SUP' + RIGHT('000' + CAST(@sIndex AS VARCHAR(10)), 3);
        DECLARE @sName NVARCHAR(200) = N'Công ty Cổ phần / TNHH Công nghiệp ' + CAST(@sIndex AS NVARCHAR(10));
        DECLARE @sCity NVARCHAR(100) = CASE (@sIndex % 5)
            WHEN 0 THEN N'Hà Nội'
            WHEN 1 THEN N'Bình Dương'
            WHEN 2 THEN N'Hải Phòng'
            WHEN 3 THEN N'Đồng Nai'
            ELSE N'Bắc Ninh'
        END;
        DECLARE @sContact NVARCHAR(100) = N'Đại diện KD số ' + CAST(@sIndex AS NVARCHAR(10));

        IF NOT EXISTS (SELECT 1 FROM Suppliers WHERE SupplierCode = @sCode)
        BEGIN
            INSERT INTO Suppliers (SupplierCode, SupplierName, Address, ContactPerson, Status)
            VALUES (@sCode, @sName, @sCity, @sContact, CASE WHEN @sIndex % 15 = 0 THEN N'Inactive' ELSE N'Active' END);
        END

        SET @sIndex = @sIndex + 1;
    END
END
GO

-- 4. Liên kết SupplierGroups
INSERT INTO SupplierGroups (SupplierID, GroupID)
SELECT s.SupplierID, g.GroupID
FROM Suppliers s
CROSS JOIN ProductGroups g
WHERE g.GroupID = ((s.SupplierID % (SELECT COUNT(*) FROM ProductGroups)) + 1)
  AND NOT EXISTS (
      SELECT 1 FROM SupplierGroups sg
      WHERE sg.SupplierID = s.SupplierID AND sg.GroupID = g.GroupID
  );
GO

-- 5. Sinh 40 Đợt đánh giá (EB01..EB40) trải dài 6 tháng qua
-- QUAN TRỌNG (F07): EB01..EB15 ban đầu ở trạng thái 'Evaluating' để tuân thủ trigger khi nạp Scores/AHP/TOPSIS,
-- rồi mới chốt Approvals + BatchRoundSnapshots và chuyển sang 'Completed'.
DECLARE @CurBatches INT = (SELECT COUNT(*) FROM EvaluationBatches);
IF @CurBatches < 40
BEGIN
    DECLARE @bIndex INT = 1;
    DECLARE @baseDate DATETIME2 = DATEFROMPARTS(YEAR(GETUTCDATE()), MONTH(GETUTCDATE()), 1);

    WHILE @bIndex <= 40
    BEGIN
        DECLARE @bCode NVARCHAR(20) = N'EB' + RIGHT('00' + CAST(@bIndex AS VARCHAR(10)), 2);
        DECLARE @bName NVARCHAR(200) = N'Đợt đánh giá định kỳ ' + @bCode;
        DECLARE @bGroup INT = (
            SELECT GroupID FROM (
                SELECT GroupID, ROW_NUMBER() OVER (ORDER BY GroupID) AS rn FROM ProductGroups
            ) g WHERE g.rn = ((@bIndex - 1) % (SELECT COUNT(*) FROM ProductGroups)) + 1
        );
        DECLARE @bStatus NVARCHAR(20);
        DECLARE @monthOffset INT;
        DECLARE @createdAt DATETIME2;
        DECLARE @cancelledAt DATETIME2 = NULL;

        IF @bIndex <= 15
        BEGIN
            -- Seed as Evaluating first so triggers allow EvaluationScores, AHP, TOPSIS without disabling triggers
            SET @bStatus = N'Evaluating';
            SET @monthOffset = -5 + ((@bIndex - 1) / 3);
            SET @createdAt = DATEADD(DAY, (@bIndex % 25) + 1, DATEADD(MONTH, @monthOffset, @baseDate));
        END
        ELSE IF @bIndex <= 30
        BEGIN
            SET @bStatus = N'Evaluating';
            SET @monthOffset = -1 + ((@bIndex - 16) / 8);
            SET @createdAt = DATEADD(DAY, ((@bIndex - 15) * 2) % 28 + 1, DATEADD(MONTH, @monthOffset, @baseDate));
        END
        ELSE IF @bIndex <= 36
        BEGIN
            SET @bStatus = N'Draft';
            SET @monthOffset = 0;
            SET @createdAt = DATEADD(DAY, (@bIndex - 30) * 3, @baseDate);
        END
        ELSE
        BEGIN
            SET @bStatus = N'Cancelled';
            SET @monthOffset = -3;
            SET @createdAt = DATEADD(DAY, (@bIndex - 36) * 5, DATEADD(MONTH, @monthOffset, @baseDate));
            SET @cancelledAt = DATEADD(DAY, 2, @createdAt);
        END

        IF NOT EXISTS (SELECT 1 FROM EvaluationBatches WHERE BatchCode = @bCode)
        BEGIN
            INSERT INTO EvaluationBatches
            (BatchCode, BatchName, Description, GroupID, StartDate, EndDate, Status, CreatedBy, CreatedAt, CompletedAt, CancelledAt)
            VALUES
            (@bCode, @bName, N'Dữ liệu giả lập đo kiểm hiệu năng Round 3', @bGroup,
             CAST(@createdAt AS DATE), CAST(DATEADD(DAY, 14, @createdAt) AS DATE),
             @bStatus, 2, @createdAt, NULL, @cancelledAt);
        END

        SET @bIndex = @bIndex + 1;
    END
END
GO

-- 6. Gán BatchCriteria và BatchSuppliers cho mỗi Batch
INSERT INTO BatchCriteria (BatchID, CriteriaID)
SELECT b.BatchID, c.CriteriaID
FROM EvaluationBatches b
CROSS JOIN (
    SELECT CriteriaID, ROW_NUMBER() OVER (ORDER BY CriteriaID) AS rn FROM Criteria
) c
WHERE c.rn <= (6 + (b.BatchID % 5))
  AND NOT EXISTS (
      SELECT 1 FROM BatchCriteria bc
      WHERE bc.BatchID = b.BatchID AND bc.CriteriaID = c.CriteriaID
  );
GO

INSERT INTO BatchSuppliers (BatchID, SupplierID)
SELECT b.BatchID, s.SupplierID
FROM EvaluationBatches b
JOIN SupplierGroups sg ON sg.GroupID = b.GroupID
JOIN Suppliers s ON s.SupplierID = sg.SupplierID
WHERE s.Status = N'Active'
  AND s.SupplierID <= 150
  AND (s.SupplierID % 5) = (b.BatchID % 5)
  AND NOT EXISTS (
      SELECT 1 FROM BatchSuppliers bs
      WHERE bs.BatchID = b.BatchID AND bs.SupplierID = s.SupplierID
  );
GO

-- Đảm bảo mỗi batch có ít nhất 6 nhà cung cấp
INSERT INTO BatchSuppliers (BatchID, SupplierID)
SELECT b.BatchID, s.SupplierID
FROM EvaluationBatches b
CROSS JOIN (SELECT TOP 6 SupplierID FROM Suppliers WHERE Status = N'Active' ORDER BY SupplierID) s
WHERE NOT EXISTS (
    SELECT 1 FROM BatchSuppliers bs WHERE bs.BatchID = b.BatchID AND bs.SupplierID = s.SupplierID
);
GO

-- 7. Sinh EvaluationScores cho EB01..EB25 khi tất cả đang ở trạng thái 'Evaluating'
INSERT INTO EvaluationScores (BatchID, SupplierID, CriteriaID, ScoreValue, EvaluatedBy, EvaluatedAt)
SELECT
    bs.BatchID,
    bs.SupplierID,
    bc.CriteriaID,
    CAST(
        CASE
            WHEN c.Unit = N'Điểm' THEN 5.0 + ((bs.SupplierID * 7 + bc.CriteriaID * 3) % 45) / 10.0
            WHEN c.Unit = N'VND' THEN 100000.0 + ((bs.SupplierID * 1000 + bc.CriteriaID * 500) % 50000)
            WHEN c.Unit = N'Ngày' THEN 3.0 + ((bs.SupplierID + bc.CriteriaID) % 15)
            WHEN c.Unit = N'%' THEN 80.0 + ((bs.SupplierID * 3 + bc.CriteriaID * 2) % 18)
            ELSE 7.5
        END AS DECIMAL(18,4)
    ) AS ScoreValue,
    3 AS EvaluatedBy,
    b.CreatedAt AS EvaluatedAt
FROM EvaluationBatches b
JOIN BatchSuppliers bs ON bs.BatchID = b.BatchID
JOIN BatchCriteria bc ON bc.BatchID = b.BatchID
JOIN Criteria c ON c.CriteriaID = bc.CriteriaID
WHERE b.BatchCode BETWEEN N'EB01' AND N'EB25'
  AND b.Status = N'Evaluating'
  AND NOT EXISTS (
      SELECT 1 FROM EvaluationScores es
      WHERE es.BatchID = bs.BatchID AND es.SupplierID = bs.SupplierID AND es.CriteriaID = bc.CriteriaID
  );
GO

-- 8. Sinh AHP Pairwise Comparisons, AHPResults, và AHPCriteriaWeights cho EB01..EB25
INSERT INTO AHPPairwiseComparisons (BatchID, CriteriaRowID, CriteriaColID, ComparisonValue, EvaluatedBy, EvaluatedAt)
SELECT
    bc1.BatchID,
    bc1.CriteriaID AS CriteriaRowID,
    bc2.CriteriaID AS CriteriaColID,
    CAST(
        CASE
            WHEN bc1.CriteriaID = bc2.CriteriaID THEN 1.0
            WHEN bc1.CriteriaID < bc2.CriteriaID THEN
                CASE ((bc1.CriteriaID + bc2.CriteriaID) % 3)
                    WHEN 0 THEN 2.0
                    WHEN 1 THEN 3.0
                    ELSE 1.0
                END
            ELSE
                1.0 / CASE ((bc1.CriteriaID + bc2.CriteriaID) % 3)
                    WHEN 0 THEN 2.0
                    WHEN 1 THEN 3.0
                    ELSE 1.0
                END
        END AS DECIMAL(10,4)
    ) AS ComparisonValue,
    3 AS EvaluatedBy,
    b.CreatedAt AS EvaluatedAt
FROM BatchCriteria bc1
JOIN BatchCriteria bc2 ON bc1.BatchID = bc2.BatchID
JOIN EvaluationBatches b ON b.BatchID = bc1.BatchID
WHERE b.BatchCode BETWEEN N'EB01' AND N'EB25'
  AND b.Status = N'Evaluating'
  AND NOT EXISTS (
      SELECT 1 FROM AHPPairwiseComparisons ahp
      WHERE ahp.BatchID = bc1.BatchID AND ahp.CriteriaRowID = bc1.CriteriaID AND ahp.CriteriaColID = bc2.CriteriaID
  );
GO

INSERT INTO AHPResults (BatchID, LambdaMax, CIValue, RIValue, CRValue, IsConsistent, n, CalculatedAt)
SELECT
    b.BatchID,
    CAST(bcCount.Cnt AS DECIMAL(10,6)) + 0.150000,
    0.030000,
    1.240000,
    0.024193,
    1,
    bcCount.Cnt,
    b.CreatedAt
FROM EvaluationBatches b
CROSS APPLY (SELECT COUNT(*) AS Cnt FROM BatchCriteria bc WHERE bc.BatchID = b.BatchID) bcCount
WHERE b.BatchCode BETWEEN N'EB01' AND N'EB25'
  AND b.Status = N'Evaluating'
  AND NOT EXISTS (SELECT 1 FROM AHPResults ar WHERE ar.BatchID = b.BatchID);
GO

INSERT INTO AHPCriteriaWeights (BatchID, CriteriaID, WeightValue)
SELECT
    bc.BatchID,
    bc.CriteriaID,
    CAST(1.0 / (SELECT COUNT(*) FROM BatchCriteria sub WHERE sub.BatchID = bc.BatchID) AS DECIMAL(10,6))
FROM BatchCriteria bc
JOIN EvaluationBatches b ON b.BatchID = bc.BatchID
WHERE b.BatchCode BETWEEN N'EB01' AND N'EB25'
  AND b.Status = N'Evaluating'
  AND NOT EXISTS (
      SELECT 1 FROM AHPCriteriaWeights w
      WHERE w.BatchID = bc.BatchID AND w.CriteriaID = bc.CriteriaID
  );
GO

-- 9. Sinh TopsisIdealSolutions và TopsisResults cho EB01..EB20 (đang ở trạng thái 'Evaluating')
INSERT INTO TopsisIdealSolutions (BatchID, CriteriaID, PISValue, NISValue)
SELECT
    bc.BatchID,
    bc.CriteriaID,
    0.350000,
    0.050000
FROM BatchCriteria bc
JOIN EvaluationBatches b ON b.BatchID = bc.BatchID
WHERE b.BatchCode BETWEEN N'EB01' AND N'EB20'
  AND b.Status = N'Evaluating'
  AND NOT EXISTS (
      SELECT 1 FROM TopsisIdealSolutions tis
      WHERE tis.BatchID = bc.BatchID AND tis.CriteriaID = bc.CriteriaID
  );
GO

;WITH RankedSuppliers AS (
    SELECT
        bs.BatchID,
        bs.SupplierID,
        ROW_NUMBER() OVER (PARTITION BY bs.BatchID ORDER BY bs.SupplierID) AS RankNo
    FROM BatchSuppliers bs
    JOIN EvaluationBatches b ON b.BatchID = bs.BatchID
    WHERE b.BatchCode BETWEEN N'EB01' AND N'EB20'
      AND b.Status = N'Evaluating'
)
INSERT INTO TopsisResults (BatchID, SupplierID, DistanceToPIS, DistanceToNIS, ClosenessCoefficient, RankNo, CalculatedAt)
SELECT
    rs.BatchID,
    rs.SupplierID,
    CAST(0.100000 + (rs.RankNo * 0.01) AS DECIMAL(18,6)),
    CAST(0.300000 - (rs.RankNo * 0.005) AS DECIMAL(18,6)),
    CAST(0.150000 + (0.800000 / (1.0 + (rs.RankNo * 0.2))) AS DECIMAL(10,6)),
    rs.RankNo,
    b.CreatedAt
FROM RankedSuppliers rs
JOIN EvaluationBatches b ON b.BatchID = rs.BatchID
WHERE NOT EXISTS (
    SELECT 1 FROM TopsisResults tr
    WHERE tr.BatchID = rs.BatchID AND tr.SupplierID = rs.SupplierID
);
GO

-- 10. Chốt Approvals & FinalApproval BatchRoundSnapshots (F06) cho EB01..EB15, rồi chuyển Status -> 'Completed'
INSERT INTO Approvals (BatchID, SelectedSupplierID, ApprovedBy, ApprovalDate, Notes, Status, IsFinal)
SELECT
    b.BatchID,
    winner.SupplierID,
    4 AS ApprovedBy,
    DATEADD(DAY, 7, b.CreatedAt),
    N'Phê duyệt nhà cung cấp hạng 1 theo khuyến nghị hệ thống DSS.',
    N'Approved',
    1
FROM EvaluationBatches b
OUTER APPLY (
    SELECT TOP 1 tr.SupplierID
    FROM TopsisResults tr
    WHERE tr.BatchID = b.BatchID AND tr.RankNo = 1
    ORDER BY tr.SupplierID
) winner
WHERE b.BatchCode BETWEEN N'EB01' AND N'EB15'
  AND NOT EXISTS (SELECT 1 FROM Approvals app WHERE app.BatchID = b.BatchID AND app.IsFinal = 1);
GO

INSERT INTO BatchRoundSnapshots (BatchID, ApprovalID, SnapshotType, SnapshotData, CreatedBy, CreatedAt)
SELECT
    b.BatchID,
    app.ApprovalID,
    N'FinalApproval' AS SnapshotType,
    (
        SELECT
            2 AS SchemaVersion,
            b.BatchID AS BatchId,
            b.BatchCode AS BatchCode,
            b.BatchName AS BatchName,
            pg.GroupCode AS GroupCode,
            pg.GroupName AS GroupName,
            1 AS RoundNumber,
            N'FinalApproval' AS SnapshotType,
            N'AHP-RGMM-v1+TOPSIS-EuclideanL2-v1' AS MethodVersion,
            app.ApprovalID AS ApprovalId,
            app.SelectedSupplierID AS SelectedSupplierId,
            selSup.SupplierCode AS SelectedSupplierCode,
            selSup.SupplierName AS SelectedSupplierName,
            app.ApprovedBy AS ApprovedBy,
            mgr.FullName AS ActorName,
            mgr.Username AS ActorUsername,
            mgr.Role AS ActorRole,
            app.ApprovalDate AS ApprovedAt,
            app.ApprovalDate AS DecidedAtUtc,
            app.Notes AS Notes,
            N'Single' AS AhpMode,
            JSON_QUERY((
                SELECT s.SupplierID AS SupplierId, s.SupplierCode AS SupplierCode, s.SupplierName AS SupplierName
                FROM BatchSuppliers bs
                JOIN Suppliers s ON s.SupplierID = bs.SupplierID
                WHERE bs.BatchID = b.BatchID
                ORDER BY s.SupplierID
                FOR JSON PATH
            )) AS Suppliers,
            JSON_QUERY((
                SELECT c.CriteriaID AS CriteriaId, c.CriteriaCode AS CriteriaCode, c.CriteriaName AS CriteriaName, c.CriteriaType AS CriteriaType, c.Unit AS Unit
                FROM BatchCriteria bc
                JOIN Criteria c ON c.CriteriaID = bc.CriteriaID
                WHERE bc.BatchID = b.BatchID
                ORDER BY c.CriteriaID
                FOR JSON PATH
            )) AS Criteria,
            JSON_QUERY((
                SELECT es.SupplierID AS SupplierId, s.SupplierCode AS SupplierCode, s.SupplierName AS SupplierName,
                       es.CriteriaID AS CriteriaId, c.CriteriaCode AS CriteriaCode, c.CriteriaName AS CriteriaName,
                       es.ScoreValue AS ScoreValue
                FROM EvaluationScores es
                JOIN Suppliers s ON s.SupplierID = es.SupplierID
                JOIN Criteria c ON c.CriteriaID = es.CriteriaID
                WHERE es.BatchID = b.BatchID
                ORDER BY es.SupplierID, es.CriteriaID
                FOR JSON PATH
            )) AS EvaluationScores,
            JSON_QUERY((
                SELECT ac.CriteriaRowID AS CriteriaRowId, cr.CriteriaCode AS CriteriaRowCode,
                       ac.CriteriaColID AS CriteriaColId, cc.CriteriaCode AS CriteriaColCode,
                       ac.ComparisonValue AS ComparisonValue
                FROM AHPPairwiseComparisons ac
                JOIN Criteria cr ON cr.CriteriaID = ac.CriteriaRowID
                JOIN Criteria cc ON cc.CriteriaID = ac.CriteriaColID
                WHERE ac.BatchID = b.BatchID
                FOR JSON PATH
            )) AS AhpComparisons,
            JSON_QUERY((
                SELECT ar.LambdaMax, ar.CIValue AS Civalue, ar.RIValue AS Rivalue, ar.CRValue AS Crvalue, ar.IsConsistent, ar.n AS N
                FROM AHPResults ar
                WHERE ar.BatchID = b.BatchID
                FOR JSON PATH, WITHOUT_ARRAY_WRAPPER
            )) AS AhpResult,
            JSON_QUERY((
                SELECT w.CriteriaID AS CriteriaId, c.CriteriaCode AS CriteriaCode, c.CriteriaName AS CriteriaName, w.WeightValue AS WeightValue
                FROM AHPCriteriaWeights w
                JOIN Criteria c ON c.CriteriaID = w.CriteriaID
                WHERE w.BatchID = b.BatchID
                ORDER BY w.CriteriaID
                FOR JSON PATH
            )) AS AhpWeights,
            JSON_QUERY((
                SELECT tis.CriteriaID AS CriteriaId, c.CriteriaCode AS CriteriaCode, c.CriteriaName AS CriteriaName,
                       c.CriteriaType AS CriteriaType, c.Unit AS Unit,
                       tis.PISValue AS Pisvalue, tis.NISValue AS Nisvalue
                FROM TopsisIdealSolutions tis
                JOIN Criteria c ON c.CriteriaID = tis.CriteriaID
                WHERE tis.BatchID = b.BatchID
                ORDER BY tis.CriteriaID
                FOR JSON PATH
            )) AS TopsisIdeals,
            JSON_QUERY((
                SELECT tr.SupplierID AS SupplierId, s.SupplierCode AS SupplierCode, s.SupplierName AS SupplierName,
                       tr.DistanceToPIS AS DistanceToPis, tr.DistanceToNIS AS DistanceToNis,
                       tr.ClosenessCoefficient AS ClosenessCoefficient, tr.RankNo AS RankNo
                FROM TopsisResults tr
                JOIN Suppliers s ON s.SupplierID = tr.SupplierID
                WHERE tr.BatchID = b.BatchID
                ORDER BY tr.RankNo
                FOR JSON PATH
            )) AS TopsisResults
        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER
    ) AS SnapshotData,
    app.ApprovedBy AS CreatedBy,
    app.ApprovalDate AS CreatedAt
FROM EvaluationBatches b
JOIN ProductGroups pg ON pg.GroupID = b.GroupID
JOIN Approvals app ON app.BatchID = b.BatchID AND app.IsFinal = 1
LEFT JOIN Suppliers selSup ON selSup.SupplierID = app.SelectedSupplierID
JOIN Users mgr ON mgr.UserID = app.ApprovedBy
WHERE b.BatchCode BETWEEN N'EB01' AND N'EB15'
  AND NOT EXISTS (
      SELECT 1 FROM BatchRoundSnapshots sn
      WHERE sn.BatchID = b.BatchID AND sn.SnapshotType = N'FinalApproval'
  );
GO

UPDATE EvaluationBatches
SET Status = N'Completed',
    CompletedAt = DATEADD(DAY, 7, CreatedAt)
WHERE BatchCode BETWEEN N'EB01' AND N'EB15'
  AND Status <> N'Completed';
GO

-- 11. Reports cho Completed Batches (EB01..EB15)
INSERT INTO Reports (BatchID, ReportType, GeneratedBy, GeneratedAt, FilePath)
SELECT
    b.BatchID,
    N'PDF',
    4,
    b.CompletedAt,
    N'App_Data/reports/' + b.BatchCode + N'_FinalReport.pdf'
FROM EvaluationBatches b
WHERE b.Status = N'Completed'
  AND NOT EXISTS (SELECT 1 FROM Reports r WHERE r.BatchID = b.BatchID AND r.ReportType = N'PDF');
GO

INSERT INTO Reports (BatchID, ReportType, GeneratedBy, GeneratedAt, FilePath)
SELECT
    b.BatchID,
    N'Excel',
    4,
    b.CompletedAt,
    N'App_Data/reports/' + b.BatchCode + N'_FinalReport.xlsx'
FROM EvaluationBatches b
WHERE b.Status = N'Completed'
  AND NOT EXISTS (SELECT 1 FROM Reports r WHERE r.BatchID = b.BatchID AND r.ReportType = N'Excel');
GO

-- 12. Sinh đủ 30,000 dòng AuditLogs bằng bảng tally
DECLARE @AuditCount INT = (SELECT COUNT(*) FROM AuditLogs);
IF @AuditCount < 30000
BEGIN
    PRINT N'Đang sinh AuditLogs giả lập để đạt tối thiểu 30,000 dòng...';

    ;WITH
    L0 AS (SELECT 1 AS c UNION ALL SELECT 1),
    L1 AS (SELECT 1 AS c FROM L0 AS A CROSS JOIN L0 AS B), -- 4
    L2 AS (SELECT 1 AS c FROM L1 AS A CROSS JOIN L1 AS B), -- 16
    L3 AS (SELECT 1 AS c FROM L2 AS A CROSS JOIN L2 AS B), -- 256
    L4 AS (SELECT 1 AS c FROM L3 AS A CROSS JOIN L3 AS B), -- 65536
    Nums AS (SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM L4)
    INSERT INTO AuditLogs (UserID, ActionType, TargetTable, TargetID, OldValue, NewValue, ActionTime, Description)
    SELECT TOP (30000 - @AuditCount)
        ((n % 4) + 1) AS UserID,
        CASE (n % 8)
            WHEN 0 THEN N'LOGIN'
            WHEN 1 THEN N'VIEW_DASHBOARD'
            WHEN 2 THEN N'SAVE_EVALUATION'
            WHEN 3 THEN N'CALCULATE_AHP'
            WHEN 4 THEN N'CALCULATE_TOPSIS'
            WHEN 5 THEN N'APPROVE_BATCH'
            WHEN 6 THEN N'EXPORT_REPORT'
            ELSE N'LOGOUT'
        END AS ActionType,
        CASE (n % 5)
            WHEN 0 THEN N'EvaluationBatches'
            WHEN 1 THEN N'EvaluationScores'
            WHEN 2 THEN N'AHPPairwiseComparisons'
            WHEN 3 THEN N'TopsisResults'
            ELSE N'Approvals'
        END AS TargetTable,
        ((n % 40) + 1) AS TargetID,
        NULL AS OldValue,
        NULL AS NewValue,
        DATEADD(SECOND, -(n * 500), SYSDATETIME()) AS ActionTime,
        N'Ghi nhận thao tác giả lập kiểm thử hiệu năng #' + CAST(n AS NVARCHAR(10)) AS Description
    FROM Nums;
END
GO
