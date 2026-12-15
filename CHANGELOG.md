# CHANGELOG — Nhật Ký Thay Đổi Dự Án

Toàn bộ các thay đổi quan trọng về kiến trúc, thuật toán, bảo mật và tính năng của hệ thống **Supplier Selection DSS** được ghi nhận tại đây theo chuẩn [Keep a Changelog](https://keepachangelog.com/en/1.0.0/).

---

## [1.9.1-remediation] - 2026-12-16 (Local Working Branch `fix/decision-integrity-and-readiness`)

### Phase 1 — Decision Integrity, Snapshot Traceability, Contract KPI Governance & Quantized LP Order Allocation (`F01`, `F02`, `F03`, `F06`)

- **Decision Lineage Fingerprinting & Stale Approval Blocking (`F01`):**
  - Bổ sung `DecisionLineageHelper` tính dấu vân tay SHA-256 chuỗi tuyến tính (Scores -> Single/Group AHP -> Committee -> TOPSIS); bất kỳ thay đổi nào về trọng số, phiếu đánh giá viên, thành viên hội đồng, chế độ đơn/nhóm, tiêu chí hoặc điểm đều đánh dấu AHP/TOPSIS hết hiệu lực trong cùng giao dịch (`GroupAHPService`, `AHPService`, `CriteriaService`, `SupplierService`, `EvaluationBatchService`), ngăn luồng đơn ghi đè hội đồng và chặn phê duyệt bảng hạng cũ tại `DecisionResultService`, `BatchWorkflowReadinessService`, UI và API.
- **Atomic Decision Auditability & Immutable Historical Exports (`F06`):**
  - Mở rộng `BatchRoundSnapshotData` v2 (`Models/BatchSnapshotPayload.cs`) ghi nhận đầy đủ danh sách hội đồng, trọng số/phiếu thực dùng, điểm số, hạng, người duyệt, lý do, dấu vân tay và thời gian UTC; ghi `Approvals`, `BatchRoundSnapshots`, và `AuditLogs` nguyên tử trong cùng giao dịch (`DecisionResultService`), loại bỏ khối nuốt lỗi audit tại `DecisionResultController`, và chặn xuất báo cáo chính thức thiếu/hỏng snapshot (`NeedsReconciliation`) thay vì âm thầm đọc dữ liệu sống (`ReportService`, `QuestPdfReportExporter`).
- **Delivery-Backed Post-Contract KPI Governance (`F02`):**
  - Thêm bảng `ContractAwardDeliveries` + trigger `TR_PostContractReviews_ValidateCompletedBatch`, luồng `ConfirmContractDeliveryAsync` (yêu cầu chứng từ hợp lệ và giải trình Manager/Admin khi chia đơn split-award), chống gửi lặp (`ClientRequestId` + khóa duy nhất `(DeliveryId, ReviewPeriod)`), chặn ghi KPI cho nhà cung cấp chưa được giao hàng, và cô lập bản ghi cũ chưa xác minh (`IsVerified = 0`) khỏi `SupplierService` / `SupplierRiskScoringService`.
- **Quantized Multi-Sourcing Order Allocation (`F03`):**
  - Chuyển `OrderAllocationService` và `tools/verify/verify_mcdm.py` từ làm tròn hậu kỳ sang bộ giải **Two-Phase Simplex LP Relaxation + Best-First Branch-and-Bound rời rạc** theo bước lượng cấu hình (`QuantityStep = 0.01m`, hỗ trợ chế độ nguyên chiếc `RequireIntegerQuantities = true`), tính lại toàn bộ tổng tiền bằng `decimal` kèm post-condition gate, phân biệt `Optimal`/`Feasible`/`Infeasible`/`Unresolved`/`InvalidInput`, chặn trùng `SupplierId`/`SupplierCode` và đơn giá chưa xác thực dưới trần ngân sách, và giữ nhãn mô phỏng `IsSimulationOnly = true` (mốc `phase4_order_allocation_lp`: `[290.91, 449.99, 259.10, 0.00]`, tổng chi `115,999.88`, `TVP = 724.4534`).

### Phase 2 — Operational Readiness, Health Probes, Performance Seeding/Pagination & SQL Migrations (`F04`, `F05`, `F07`, `F08`)

- **Unified Report Storage Resolution & Orphan Cleanup (`F04`):**
  - Hợp nhất phân giải `Reports:Directory` / `MultiInstance:SharedReportsDirectory` / `App_Data/reports` với `Path.TrimEndingDirectorySeparator(Path.GetFullPath(...))`, sinh tên tệp duy nhất UTC ms + 8 ký tự GUID, hỗ trợ đọc tương thích dữ liệu cũ trong thư mục cho phép, chặn path traversal và xóa tệp mồ côi khi ghi DB thất bại mà không xóa tệp có sẵn (`ReportService`).
- **Separated Liveness/Readiness Probes & Correlation Tracing (`F05`):**
  - Giữ `/health/live` nhẹ (`200 Alive`), bổ sung `DatabaseReadinessProbe` cho `/health`, `/health/ready`, và `/api/v1/health` kiểm tra kết nối SQL + đủ **26** bảng `dbo` trong timeout `3s` (trả `503` khi thiếu DB/schema không lộ connection string, phục hồi `200`), tắt `StatusCodePages` trên `/health*` và `/api*`, và gắn `CorrelationIdMiddleware` (`X-Correlation-Id`) toàn luồng HTTP/audit/report.
- **Trigger-Compliant Perf Seeding & Deferred-Join Log Pagination (`F07`):**
  - Sửa `tools/perf/seed_perf_data.sql` và `tools/perf/setup_perf_db.py` nạp đầy đủ điểm, AHP, TOPSIS, phê duyệt và snapshot trong trạng thái `Evaluating` trước khi chốt `Completed` (giữ nguyên toàn bộ **12** trigger, nạp `200` NCC, `40` đợt, `30.000` `AuditLogs`), chuẩn hóa `PerfFactAttribute` + biến `DSS_PERF_CONNECTION_STRING`, và tối ưu `AuditLogService` sang deferred-join phân trang ID trước giúp loại bỏ chờ bộ nhớ `RESOURCE_SEMAPHORE`.
- **Unified Schema Synchronization & Safe Upgrade Patch (`F08`):**
  - Đồng bộ schema chuẩn lên **26 bảng, 2 views, 12 triggers, 27 chỉ mục `IX_%`** trên `database/01_schema.sql`, `database/scripts/*`, `ApplicationDbContext` và bản vá idempotent `database/patches/20261216_phase5_integrity_and_enterprise_readiness.sql` có khóa an toàn bắt buộc chỉ rõ `-d <TargetDb> -v ExpectedDatabase=<TargetDb>` trước DDL; bổ sung `tools/verify/test_upgrade_patch.py` diễn tập v1.9.0 có dữ liệu -> nâng cấp -> backup `WITH CHECKSUM` -> `RESTORE VERIFYONLY` -> restore -> `DBCC CHECKDB`.

### Phase 3 — Business UAT Readiness, Smoke Load Testing & Full Disaster Recovery Drill

- Bổ sung bộ 23 kịch bản tự động `BusinessUatScenarioSuiteTests` (`UAT-01`..`UAT-23`) phủ đủ 4 vai trò, RBAC, Group AHP AIJ, đồng hạng, F01–F06, song ngữ `EN`/`VI`, xuất CSV an toàn và kiểm tra HTML/ARIA/CSP.
- Bổ sung `tools/perf/run_load_test.py` (`smoke` với `NoRedirectHandler` bắt buộc `HTTP 200` và hồ sơ tham khảo `reference` 25->50 VU / 40 phút cho hạ tầng staging), `tools/verify/test_dr_drill.py` + `DrDrillVerificationTests` diễn tập khôi phục SQL + kho tệp báo cáo + vòng khóa DataProtection sau khi xóa gốc, và tài liệu quy trình `docs/qa/UAT-SCENARIOS-AND-RUNBOOK.md` (giữ checklist UAT người thật chưa ký).

### Phase 4 & CI/Doc Sync — Controlled Expansion & Verification Hygiene (`F09`, `F10`, `F11`, `F12`)

- **AI Copilot Governance (`F09`):** Cố định `AiCopilot:Provider = "Offline"` và `AllowExternalProviders = false` làm mặc định an toàn; thêm quyền bật theo từng mục đích (`EnableDecisionBrief`, `EnableOverrideDraft`, `EnableRfqExtraction`, `EnableAhpCoach`, `AllowRawDocumentUpload`), tối thiểu hóa dữ liệu gửi ngoài (`MinimizeExternalPayload = true`), chặn gửi ra ngoài ngay cả khi tồn tại `GEMINI_API_KEY` môi trường, xác nhận trích xuất RFQ trước khi lưu, và gắn nhãn điểm rủi ro nhà cung cấp là chỉ số tham khảo phân tích (`IsReferenceIndicatorOnly = true`).
- **Transactional Webhook Outbox & Scoped Partner API (`F10`):** Giữ `Webhooks:Enabled = false` mặc định; khi bật yêu cầu `https://` + `SigningSecret >= 16` ký tự, xếp hàng `WebhookOutboxMessages` nguyên tử cùng giao dịch nghiệp vụ (`IWebhookOutboxService`) với `X-DSS-Event-Id` tất định ổn định, gửi nền kèm backoff giới hạn (`WebhookOutboxDeliveryService`, `WebhookOutboxBackgroundWorker`) và chuyển `DeadLetter` khi hết lượt thử; nâng cấp `/api/v1/*` xác thực partner API keys băm SHA-256 theo từng scope (`batches:read`, `decisions:read`, `suppliers:scorecard`), trả `403`/`401` rõ ràng và cập nhật `LastUsedAtUtc`.
- **Multi-Instance Readiness (`F11`):** Giữ chế độ 1 máy độc lập (`MultiInstance:Enabled = false`, khóa tại `App_Data/keys`); thêm `MultiInstanceOptions`, `SqlXmlRepository` lưu khóa DataProtection vào `dbo.DataProtectionKeys` (hỗ trợ chứng chỉ mã hóa X.509 tùy chọn `KeyEncryptionCertificatePath`), kiểm tra fail-fast cấu hình đa máy khi khởi động, chia sẻ thư mục báo cáo chung, và chuyển `LoginAttemptService` sang giao dịch SQL `UPDLOCK, HOLDLOCK` nguyên tử trên `dbo.AuthLoginAttempts` giữa nhiều tiến trình/máy.
- **CI, Real Infrastructure Skips & Documentation Sync (`F12`):** Tách bài demo bằng `[DemoDatabaseFact]` (`DSS_DEMO_CONNECTION_STRING`) và cô lập `DSS_DEMO_REPORTS_DIR`, thêm mã thoát lỗi `RAISERROR` cho `tools/demo/verify_demo.sql`, nâng cấp `.github/workflows/ci.yml` với đầy đủ kiểm tra schema/mutation/MCDM/publish, script nâng cấp/DR, khẳng định đủ 10 ca SQL bắt buộc và xác minh demo end-to-end; đồng bộ tài liệu (`README.md`, `docs/*`, `database/*`, `docs/qa/AUDIT-REMEDIATION.md`).

---

## [1.9.0] - 2026-12-15

### Phase 4 — Enterprise Scale, Multi-Sourcing LP, Post-Contract KPI Feedback, Webhooks, REST API v1 & CSP Hardening

- **Database Schema Upgrade & Distributed Infrastructure (`21` tables, `9` triggers, `2` views, `24` indexes):**
  - Bổ sung bảng `PostContractReviews`, chỉ mục `IX_PostContractReviews_Supplier_Date` và trigger `TR_PostContractReviews_ValidateCompletedBatch` (chặn ghi nhận đánh giá khi đợt chưa `Completed` hoặc nhà cung cấp không thuộc đợt) đồng bộ trên `01_schema.sql`, `Run_All.sql`, `scripts/05`, `06`, `07`, `10_Verify_Database.sql` và bản vá idempotent `database/patches/20261215_phase4_post_contract_reviews.sql`.
  - Đăng ký `AddDistributedMemoryCache()` cùng vòng đời khóa DataProtection bền vững tại `App_Data/keys` (chặn truy cập tĩnh `/keys/*`, `/app_data/*`), mở rộng `LoginAttemptService` và `DashboardService` hỗ trợ `IDistributedCache` tùy chọn.
- **Per-Request Nonce CSP & Session Termination Security:**
  - Áp dụng `Content-Security-Policy` cấp nonce mã hóa URL-safe sinh mới mỗi request (`CspExtensions`) thay thế `'unsafe-inline'` trên `script-src`, kết hợp `Permissions-Policy`, `Cross-Origin-Opener-Policy`, `Cross-Origin-Resource-Policy` và `Clear-Site-Data: "cookies", "storage", "cache"` trên endpoint `POST /Account/Logout`.
  - Loại bỏ toàn bộ `onclick=` nội tuyến trong các partial dùng chung (`_ConfirmationModal`, `_Toast`, `Error`) chuyển sang DOM listeners trong `wwwroot/js/site.js`.
- **Multi-Sourcing Order Allocation Optimization (LP + HHI):**
  - Xây dựng `OrderAllocationService` giải bài toán quy hoạch tuyến tính Two-Phase Simplex (quy tắc Bland) tối đa hóa Total Value of Purchasing $\sum CC_i Q_i$ dưới ràng buộc tổng cầu, sàn/trần công suất, trần tỷ trọng đa dạng hóa (`MaxSupplierSharePercent`), trần ngân sách (`BudgetCeiling`) và thời gian giao hàng bình quân gia quyền tối đa (`MaxWeightedLeadTime`).
  - Tính chỉ số tập trung Herfindahl-Hirschman (`HHI`) cùng bảng đối chiếu Single-Source Rank #1 qua route `POST /DecisionResult/AllocateOrder`.
- **Post-Contract Performance Feedback & Closed-Loop Scorecard:**
  - Xây dựng `PostContractReviewService` với endpoint `POST /DecisionResult/RecordPostContractReview`, tính điểm KPI thực thi tổng hợp (`0.35*OTD + 0.35*QA + 0.20*PC + 0.10*(10*SR)`) và dự phòng an toàn khi bảng chưa cấp phát (`SqlException` 208/207).
  - Tích hợp vòng hồi tiếp vào `SupplierService` & `SupplierRiskScoringService`: KPI hậu hợp đồng mạnh ($\ge 90$) giảm tối đa `6` điểm rủi ro, KPI yếu ($< 75$) cộng tối đa `15` điểm rủi ro trên Scorecard `/Supplier/Details/{id}`.
- **Enterprise Governance, Notifications, Webhooks, Localization & REST API v1:**
  - Triển khai `OutboundWebhookDispatcher` ký `HMAC-SHA256` (`X-DSS-Event`, `X-DSS-Timestamp`, `X-DSS-Signature-256`) cho sự kiện `batch.started`, `topsis.calculated`, `decision.*`, và `post_contract.reviewed`.
  - Thêm `WorkflowNotificationService` (`GET /Notifications/Pending`) gắn Popover API + Anchor Positioning trên Topbar; thêm bộ chuyển đổi `EN | VI` (`POST /Account/SetLanguage`, mặc định `en`); bổ sung lọc khoảng ngày (`FromDate`/`ToDate`) và xuất CSV/Excel chống Formula Injection trên `/AuditLog`.
  - Mở `IntegrationApiController` (`/api/v1/health`, `/api/v1/batches`, `/api/v1/batches/{batchId}/summary`, `/api/v1/suppliers/{supplierId}/scorecard`) xác thực Cookie hoặc `X-Api-Key` so sánh constant-time.
- **Verification & Automated Tests:**
  - Mở rộng `tools/verify/verify_mcdm.py` (`solve_order_allocation_lp`) và `McdmBenchmarkParityTests` đối chiếu chéo LP Two-Phase Simplex & HHI.
  - Bổ sung 4 bộ kiểm thử xUnit: `OrderAllocationOptimizationTests`, `PostContractFeedbackAndAuditExportTests`, `WorkflowNotificationAndWebhookTests`, và `EnterpriseSecurityCspAndApiTests`.

---

## [1.8.0] - 2026-12-09

### Phase 3 — Multi-Provider AI Copilot, RFQ Document Extraction, AHP Elicitation Coach & Statistical Risk Scoring

- **Multi-Provider AI Copilot Core & Zero-Schema-Change Auditability (`20` tables, `8` triggers, `2` views, `23` indexes):**
  - Xây dựng kiến trúc transport thống nhất `IAiCopilotTransport` & `MultiProviderAiTransport` hỗ trợ 3 chế độ qua cấu hình `"AiCopilot"`: **Google Gemini Interactions v1 API** (`store: false`, tự động chuẩn hóa model cũ sang `gemini-4-hydrogen`, hỗ trợ đính kèm tài liệu nhị phân), **OpenAI-Compatible / Local Ollama** (`/v1/chat/completions`), và **Built-in Analytical Copilot (Offline)** dự phòng tự động khi mất mạng hoặc lỗi API.
  - Bổ sung 4 hằng số kiểm toán trong `AuditActions` & `AuditLogService.Actions` (`GenerateAiDecisionBrief`, `GenerateAiOverrideDraft`, `ExtractAiRfqScores`, `SuggestAiAhpMatrix`) tuân thủ giới hạn `NVARCHAR(50)` mà không làm thay đổi schema SQL Server.
- **Pillar 1 — AI Executive Decision Brief, Override Draft Copilot & PDF Synthesis:**
  - Hiện thực hóa `AiCopilotService.GenerateDecisionBriefAsync` & `GenerateOverrideDraftAsync` kết hợp các endpoint `POST /DecisionResult/GenerateAiBrief` và `POST /DecisionResult/GenerateOverrideDraft` trên `DecisionResultController`, ép ràng buộc tóm tắt giải trình ghi đè $\le 500$ ký tự.
  - Tự động tích hợp tóm tắt điều hành `ExecutiveBrief` vào Section 2 của báo cáo PDF xuất qua `QuestPdfReportExporter`.
- **Pillar 2 — AI RFQ Document-to-Score Extraction Copilot (Human-in-the-Loop):**
  - Bổ sung `RfqDocumentParser` hỗ trợ trích xuất văn bản an toàn từ `.pdf` (stream `FlateDecode` và text không nén), `.xlsx` (ClosedXML), `.docx` (`XmlReader` với `DtdProcessing.Prohibit`), `.csv`/`.tsv`/`.txt`/`.md` (giới hạn 10 MB/tệp, tối đa 10 tệp).
  - Thêm route `POST /Evaluation/AiExtractRfq` và modal kiểm duyệt đề xuất điểm trên `/Evaluation`: chỉ điền vào ô biểu mẫu để người dùng rà soát, **tuyệt đối không tự lưu** vào bảng `EvaluationScores`.
- **Pillar 3 — AI AHP Priority Elicitation & Transitivity Cycle Coach:**
  - Bổ sung `POST /EvaluationBatch/{batchId}/AHP/AiSuggest`, trình chiếu trọng số ưu tiên (hỗ trợ cả tiếng Anh và tiếng Việt) thành ma trận Saaty đối xứng nghịch đảo bảo đảm $CR \le 0.10$, và bộ phát hiện chu trình bắc cầu `AHPCalculationService.DetectTransitivityCycles` hiển thị trên màn hình `/AHP`.
- **Pillar 4 — Statistical Evaluator Bias Diagnostics & Predictive Supplier Risk Classifier:**
  - Nâng cấp `GroupAHPService` tính chỉ số phân kỳ logarit từng chuyên gia $D_k$, tỷ lệ phán đoán cực đoan ($\ge 7$ hoặc $\le 1/7$), và cờ cảnh báo `Aligned` / `Moderate Divergence` / `High Divergence` trong bảng đánh giá viên.
  - Xây dựng `SupplierRiskScoringService` tính hồi quy tuyến tính OLS (dự báo $CC_{t+1}$, độ dốc $\beta_1$, độ lệch chuẩn $\sigma$) cùng mô hình rủi ro 4 thành phần (`0..100`) hiển thị trên `/Supplier/Details/{id}`.
- **Verification & Automated Tests:**
  - Mở rộng `tools/verify/verify_mcdm.py` và `McdmBenchmarkParityTests` (`phase3_ml_diagnostics`) kiểm chứng parity C# $\leftrightarrow$ Python cho $D_k$, OLS slope/forecast và Risk Score.
  - Bổ sung 4 bộ test mới: `AiCopilotMultiProviderTests`, `RfqDocumentExtractionTests`, `AhpElicitationAndBiasDetectionTests`, và `SupplierRiskScoringTests`.

---

## [1.7.0] - 2026-12-08

### Phase 2 — Multi-Expert Group AHP, Excel Evaluation Import, Cross-Method MCDM & Supplier Scorecard

- **Database Schema & Patch Upgrade (`20` tables, `8` triggers, `2` views, `23` indexes):**
  - Thêm 2 bảng `AHPEvaluatorAssignments` và `AHPEvaluatorComparisons`, trigger `TR_AHPEvaluatorComparisons_ValidateCriteria`, cùng 2 index (`IX_AHPEvaluator_Batch`, `IX_AHPEvalComp_Batch_User`) đồng bộ giữa `database/01_schema.sql`, `database/scripts/Run_All.sql`, các script module (`03_AHP.sql`, `06_Triggers.sql`, `07_Indexes.sql`, `10_Verify_Database.sql`), và `tools/verify/test_production_runner.py`.
  - Tạo patch idempotent `database/patches/20261208_phase2_group_ahp.sql` để nâng cấp database đang chạy mà không mất dữ liệu; bổ sung fallback `SqlException` (`208`) khi chạy trên DB cũ chưa vá.
  - Bổ sung entity `AhpevaluatorAssignment`, `AhpevaluatorComparison` và hằng số kiểm toán `AuditActions` (`ManageAHPCommittee`, `SaveExpertAHP`, `SubmitExpertAHP`, `AggregateGroupAHP`, `ImportEvaluation`).
- **Pillar 1 — Multi-Expert Group AHP (AIJ Geometric Mean + $\sigma_{ij}$ Consensus):**
  - Bổ sung `AHPCalculationService.CalculateGroupAIJ` tổng hợp ma trận so sánh cặp từ $\ge 2$ chuyên gia theo trung bình nhân có trọng số (AIJ), đồng thời tính độ lệch chuẩn hình học từng cặp $\sigma_{ij}$ (cảnh báo $\sigma_{ij} > 1.5$) và chỉ số đồng thuận hội đồng (`ConsensusScorePercent`).
  - Xây dựng `GroupAHPService`, `GroupAHPViewModels`, các action `SaveCommittee`, `SaveExpert`, `AggregateCommittee` trong `AHPController`, giao diện tab truy cập chuẩn ARIA trên `Views/AHP/Index.cshtml` + `_PairwiseMatrixCard.cshtml` và reset vòng đánh giá lại (`RequestReevaluationAsync`) cho tiến trình chuyên gia.
- **Pillar 2 — Evaluation Matrix Excel Template, Import/Preview, Clipboard Paste & Outlier Warnings:**
  - Bổ sung `EvaluationService.BuildExcelTemplateBytesAsync` (xuất file `.xlsx` kèm điểm hiện có qua ClosedXML), `PreviewImportAsync` / `ImportAndSaveAsync` hỗ trợ `.xlsx`, `.csv`, `.tsv`, dán bảng TSV từ Excel trực tiếp (`wwwroot/js/pages/evaluation.js`), và phát hiện điểm ngoại lai thống kê `DetectColumnOutliers` (cảnh báo tỷ lệ $\ge 5\times$, giá trị `0`, hoặc Modified Z-score $> 3.5$ cho tiêu chí phi-Rating).
- **Pillar 3 — Critical Weight Thresholds & Cross-Method MCDM Validation:**
  - Bổ sung `McdmCrossValidationService` tích hợp vào `DecisionResultService` & `Views/DecisionResult/Index.cshtml`:
    - Tìm ngưỡng trọng số tới hạn (Critical Weight Thresholds) bằng thuật toán chia đôi (bisection) xác định mức thay đổi nhỏ nhất gây đảo hạng `#1`.
    - Đối chiếu đa phương pháp giữa **AHP-TOPSIS**, **AHP-VIKOR** ($S_i, R_i, Q_i$, kiểm tra $C_1$ Acceptable Advantage & $C_2$ Acceptable Stability), **Hybrid 50/50 TOPSIS**, và **Shannon Entropy TOPSIS** kèm hệ số tương quan hạng **Spearman $\rho$** và **Kendall $\tau_b$**.
- **Pillar 4 — Supplier Scorecard & Historical Performance Profile:**
  - Bổ sung `SupplierScorecardViewModel`, `SupplierService.GetScorecardAsync` (thống kê số đợt, Win Rate, thứ hạng trung bình, quỹ đạo $CC_i$, điểm chuẩn tiêu chí theo đúng chiều Cost/Benefit so với trung bình cùng đợt), và màn hình `GET /Supplier/Details/{id}` mở cho cả 4 vai trò trong khi vẫn khóa CRUD `/Supplier` cho `Administrator` & `PurchasingStaff`.
- **Verification & Automated Tests:**
  - Mở rộng `tools/verify/verify_mcdm.py` và `McdmBenchmarkParityTests` kiểm chứng parity C# ↔ Python cho Group AHP AIJ, Shannon Entropy, Hybrid 50/50, VIKOR, Spearman $\rho$ và Kendall $\tau_b$.
  - Bổ sung 4 bộ test mới: `GroupAhpWorkflowTests`, `EvaluationImportAndOutlierTests`, `CrossValidationAndCriticalityTests`, và `SupplierScorecardTests`.

---

## [1.6.0] - 2026-12-08

### Phase 1 — Workflow Completeness, Decision Transparency & Executive Reporting

- **Technical Hygiene, `MethodVersion`, RBAC UI Fixes & Documentation Sync:**
  - Chuẩn hóa hằng số `BatchSnapshotPayload.CurrentMethodVersion = "AHP-RGMM-v1+TOPSIS-EuclideanL2-v1"` thay cho chuỗi `"AHP-PrincipalEigenvector-v1+..."` để phản ánh chính xác thuật toán RGMM hiện hành.
  - Sửa sai lệch hiển thị nút thao tác trên `Views/EvaluationBatch/Details.cshtml`: nút `Start Evaluation` chỉ hiển thị cho `Administrator` / `PurchasingStaff`; nút `Cancel Batch` hiển thị cho `Administrator` / `Manager` khớp tuyệt đối với thuộc tính `[Authorize]` ở Controller.
  - Đồng bộ `docs/ARCHITECTURE.md` (18 bảng, 7 triggers thực tế từ `database/01_schema.sql`, ER diagram bổ sung `SupplierGroups` & `BatchRoundSnapshots`, ma trận RBAC khớp code), `docs/WORKFLOW-AND-PERMISSIONS.md`, và nâng phiên bản trong `SupplierSelectionDSS.csproj` lên `1.6.0`.
- **Edit Draft Batch & Clone Evaluation Batch:**
  - Bổ sung quy tắc trạng thái `EvaluationBatchStateRules.CanEdit` / `EnsureCanEdit`, hằng số kiểm toán `AuditActions.UpdateBatch` & `AuditActions.CloneBatch`.
  - Hiện thực hóa `EvaluationBatchService.GetForEditAsync`, `UpdateDraftAsync` (kiểm soát `RowVersion` trước khi cập nhật, đối chiếu lại `BatchSuppliers` và `BatchCriteria`), và `BuildCloneViewModelAsync` (lọc giữ nhóm hàng/NCC/tiêu chí còn `Active`, tự sinh mã clone duy nhất tối đa 20 ký tự).
  - Thêm màn hình `Views/EvaluationBatch/Edit.cshtml`, banner thông tin clone trên `Create.cshtml`, và nút thao tác `Edit Draft` / `Clone Batch` trên `Index.cshtml` và `Details.cshtml`.
- **AHP Live Consistency Preview, Repair Coach & Consistent Matrix Templates:**
  - Bổ sung `AHPCalculationService.AnalyzeInconsistencies` phân tích cặp sai lệch lớn nhất khi `CR > 0.10` và tính toán chính xác `ProjectedCR` cho từng đề xuất sửa.
  - Thêm endpoint JSON `GET /EvaluationBatch/{batchId}/AHP/Template/{sourceBatchId}` cùng `AHPService.GetCompatibleTemplateBatchesAsync` / `GetTemplateComparisonsAsync` tự động đảo nghịch đảo nếu chiều cặp lưu ngược.
  - Nâng cấp `Views/AHP/Index.cshtml` và `wwwroot/js/pages/ahp.js`: tính thử RGMM & `CR` trực tiếp trên trình duyệt theo thời gian thực, tô sáng các ô gây mâu thuẫn, gợi ý sửa 1-click (`Apply suggestion`), và tải nhanh ma trận mẫu từ các đợt nhất quán trước đó.
- **Sensitivity Matrix, Interactive What-If Weight Simulator & Round-to-Round Diff:**
  - Mở rộng `DecisionResultViewModel` và `DecisionResultService` cung cấp dữ liệu `WhatIfData` (hỗ trợ cả trạng thái `Evaluating` và snapshot đóng băng khi `Completed`) và `ComparableRounds`.
  - Tách logic sang `wwwroot/js/pages/decision-result.js`: bổ sung biểu đồ `Chart.js` độ vững bền độ nhạy + bảng kịch bản chi tiết `±10% / ±20%`, bộ mô phỏng thanh trượt What-If tái cân bằng trọng số tức thời và phát hiện đảo hạng (`Rank Reversal`), cùng công cụ so sánh sai khác giữa 2 vòng đánh giá (`Round A` vs `Round B`).
- **Executive PDF & Live-Formula Excel Exports:**
  - Nâng cấp `QuestPdfReportExporter`: thiết kế hồ sơ Navy + Gold chuyên nghiệp, bảng ma trận điểm thích ứng số lượng tiêu chí, thanh tiến trình vector cho trọng số & `CC`, cảnh báo override hạng #1, bảng kịch bản độ nhạy, khung ký duyệt 3 cấp, dấu vân tay `SHA-256` của snapshot và đánh số trang `Page X of Y`.
  - Nâng cấp `ClosedXmlExcelReportExporter`: bổ sung công thức Excel sống (`SUMSQ`, `SQRT`, `MAX`, `MIN`, `IF`, `SUMPRODUCT`, `SUM`) liên kết xuyên sheet `Evaluation` → `Normalized Matrix` → `Weighted Matrix` → `TOPSIS`, định dạng bảng chuẩn kiểm toán và tô màu trạng thái độ nhạy.
- **Automated Tests:**
  - Bổ sung bộ test mới `BatchEditAndCloneTests`, `AHPInconsistencyRepairTests`, `DecisionResultPhase1Tests`, và `ReportExportersPhase1Tests`.

---

## [1.5.2] - 2026-10-24

### Production Runner Hardening, Semantic Schema Verifier & Test Hygiene Completion

- **Production Runner & Safe Provisioning (Priority 1):**
  - Chuyển ngữ cảnh rõ ràng sang database đích `USE [$(DatabaseName)]` và xác thực `DB_NAME()` trước mọi câu lệnh DDL trong `database/scripts/Run_Production.sql` và `00_Create_Database_Production.sql`.
  - Thiết kế runner fresh provisioning từ chối database đã tồn tại trước mọi thay đổi; loại bỏ hoàn toàn nguy cơ ghi đè, đổi recovery model hay tạo bảng nhầm vào database đang có.
  - Phân tách rõ ràng giữa fresh provisioning và nâng cấp qua patches; loại bỏ hoàn toàn dữ liệu seed demo khỏi luồng production.
  - Bổ sung chỉ thị `GO` sau các câu lệnh `PRINT` trước `CREATE TRIGGER` và `CREATE VIEW` để tuân thủ nghiêm ngặt quy tắc batch của SQL Server.
  - Cập nhật `10_Verify_Database.sql` lọc các chỉ mục hệ thống của SQL Server 2025 (`t.is_ms_shipped = 0`), kiểm tra đúng 18 bảng, 7 triggers, 2 views, 21 user performance indexes, và 0 tài khoản demo.
  - Xây dựng bộ kiểm thử tự động `tools/verify/test_production_runner.py` kiểm chứng toàn diện 6 kịch bản bắt buộc (a-f) trên SQL Server instance thật.
- **Trình Xác Minh Ngữ Nghĩa CSDL & Mutation Tests (Priority 2):**
  - Nâng cấp `tools/verify/verify_schema_sync.py` thành parser ngữ nghĩa cấp độ AST: so sánh chi tiết tên cột, kiểu dữ liệu, precision/scale (`DECIMAL(10,4)` vs `DECIMAL(10,3)`), nullability, identity, default constraints, PK/FK/UQ/CK, indexes, triggers, và views.
  - Loại bỏ hardcode số lượng đối tượng; suy diễn động trực tiếp từ schema chuẩn `01_schema.sql`.
  - Phân tách rõ ràng 4 nhóm kết quả: Safety Guards, Semantic Equivalence, Seed Isolation, và File Hygiene.
  - Bổ sung bộ kiểm thử đột biến `tools/verify/test_schema_sync_mutations.py` với 8 kịch bản kiểm thử (bắt được toàn bộ thay đổi ngữ nghĩa, zero false positives đối với format/comments).
- **Loại Bỏ False Pass trong Kiểm Thử SQL Server (Priority 3):**
  - Hiện thực hóa thuộc tính xUnit tùy biến `[SqlServerFact]` kế thừa từ `FactAttribute`, tự động báo cáo trạng thái `[SKIP]` / `Skipped` trong test runner khi môi trường thiếu SQL Server, xóa bỏ hoàn toàn hiện tượng false pass (trả về xanh giả khi thiếu SQL).
  - Khi bật `DSS_REQUIRE_SQL=1` (hoặc trong job CI có SQL Server), kiểm thử bắt buộc thực thi và fail ngay lập tức nếu không kết nối được hoặc không tạo được đối tượng.
  - Chuẩn hóa vòng đời test: cấu hình timeout chống nghẽn I/O disk zeroing, tự động dọn dẹp database tạm ngay lập tức nếu khởi tạo schema thất bại, ghi log chi tiết tên database nếu dọn dẹp thất bại để tránh rò rỉ.
  - Khắc phục lỗi masked exception trong `TOPSISService.cs` khi gọi `RollbackAsync()` trên transaction đã bị hủy bởi SQL Server.
  - Cập nhật CI workflow kiểm tra số lượng SQL integration tests thực thi $> 0$, không cho phép skip ngầm trong pipeline có SQL Server.
- **Bảo Vệ Tài Nguyên Ngoại Tuyến & Checksum Manifest (Priority 4):**
  - Bổ sung bảng mã băm SHA-256 manifest cho toàn bộ 8 tệp font và icon cục bộ (Bootstrap Icons v1.11.3 và Source Serif 4).
  - Tự động quét kiểm tra `wwwroot/css/`: xác nhận 0 external `@import` waterfall, và mọi `url(...)` trỏ tới font đều phân giải được đến tệp cục bộ và khớp mã băm SHA-256.
- **Xác Minh An Toàn Phụ Thuộc (Dependency Security Audit):**
  - Kiểm tra và đính chính các nhận định cũ về `Microsoft.AspNetCore.OpenApi 9.0.0`, `System.Text.Json 8.0.5`, `Dapper 2.1.35` (không có trong cây phụ thuộc hiện tại).
  - Nhận diện lỗ hổng bắc cầu thực tế tại `System.Security.Cryptography.Pkcs 9.0.11` (qua `Microsoft.Data.SqlClient 6.1.6`), ghim trực tiếp phiên bản an toàn `9.0.21`, đưa số lượng vulnerable packages về 0.

---

## [1.5.1] - 2026-10-24

### Repository Cleanup, Build Determinism & Test Hygiene Hardening

- **Deterministic CSS & Asset Pipeline:**
  - Tách triệt để reset và utilities khỏi tệp xuất xưởng thành nguồn độc lập `wwwroot/css/base/utilities.css`.
  - Chuyển bộ đóng gói sang `tools/assets/bundle_css.py` với quy tắc nguồn cố định, UTF-8, LF line endings và cờ kiểm tra `--check`. Khắc phục triệt để lỗi không tái lập (non-idempotent) khi chạy bundler.
  - Tái tạo `wwwroot/css/site.css` đồng bộ 100% mã băm SHA-256, tích hợp đầy đủ các design tokens mới (`--shadow-elevated`, `--brand-primary`, `--primary`, `--shadow-sm`).
  - Chuyển `tools/perf/localize_fonts.py` sang `tools/assets/localize_fonts.py`, loại bỏ đường dẫn máy cá nhân cứng (`D:\DEAN\Projects\...`), ghim phiên bản và giấy phép nguồn mở (Bootstrap Icons MIT, Source Serif 4 OFL 1.1), bổ sung chế độ kiểm tra ngoại tuyến `--check`.
  - Thiết lập shim tương thích ngược có cảnh báo deprecation tại `tools/perf/bundle_css.py` và `tools/perf/localize_fonts.py`.
- **Chuẩn Hóa Cơ Sở Dữ Liệu & Một Nguồn Sự Thật Duy Nhất (Single Source of Truth):**
  - Xác nhận `database/01_schema.sql` là nguồn sự thật duy nhất cho schema (18 bảng, 7 triggers, 2 views, 21 indexes) và `database/02_seed.sql` là nguồn duy nhất cho dữ liệu khởi tạo phát triển (băm BCrypt cost 11).
  - Loại bỏ hoàn toàn dữ liệu seed chứa mật khẩu placeholder `<hash>` khỏi `Run_All.sql` và chuyển hướng tệp tham chiếu cũ `09_Seed_Data.sql` về `02_seed.sql`.
  - Hiện thực hóa runner triển khai Production thực tế tại `database/scripts/Run_Production.sql` sử dụng lệnh SQLCMD `:r` kèm cơ chế fail-fast `:On Error exit`.
  - Bảo toàn và ghi chép rõ ràng điều kiện áp dụng các bản vá trong `database/patches/` phục vụ nâng cấp database đang vận hành mà không mất dữ liệu.
  - Tăng cường công cụ `tools/verify/verify_schema_sync.py` kiểm tra đối chiếu chi tiết từng cột của 18 bảng giữa schema tổng hợp và các script module.
  - Tham số hóa máy chủ trong `tools/perf/setup_perf_db.py`, thêm cờ `-b`, thiết lập chốt an toàn nghiêm ngặt chỉ cho phép thao tác trên các database kiểm thử có hậu tố `_Perf` hoặc `_Test`.
- **Bảo Vệ Kiểm Thử Tích Hợp & CI/CD Pipeline:**
  - Khắc phục lỗi rò rỉ database tạm trong `SqlServerConcurrencyAndTriggerTests`, bảo đảm `DisposeAsync` luôn dọn dẹp sạch sẽ database kiểm thử ngay cả khi quá trình áp dụng schema ban đầu thất bại.
  - Chấm dứt hiện tượng hiển thị kết quả kiểm thử xanh giả khi thiếu SQL Server; bổ sung cơ chế kiểm tra môi trường `EnsureSqlAvailable()` xuất thông báo skip minh bạch và bắt buộc fail khi có biến `DSS_REQUIRE_SQL=1`.
  - Gắn nhãn `[Trait("Category", "SqlServer")]` và `[Trait("Category", "Integration")]` phân định rõ ràng các tầng kiểm thử.
  - Cập nhật workflow CI (`.github/workflows/ci.yml`) bổ sung job chạy dịch vụ SQL Server 2022 container thực tế, bước kiểm tra sai lệch CSS bundle (`bundle_css.py --check`), bước kiểm tra font ngoại tuyến (`localize_fonts.py --check`) và kiểm tra vệ sinh đóng gói `dotnet publish`.
  - Khai báo `UserSecretsId` ổn định (`dss-supplier-selection-system-2026`) và đồng bộ `Version=1.5.0` trong `SupplierSelectionDSS.csproj`.
  - Cấu hình `DefaultItemExcludes` ngăn chặn các thư mục test, docs, database, tools và artifacts bị đóng gói nhầm khi phát hành.
  - Gộp mapping chuỗi trạng thái `EvaluationBatchStatus` sang hằng số chuẩn `BatchStatus` kèm bộ kiểm thử xác nhận 1-1.
- **Tổ Chức Lại Tài Liệu & Bằng Chứng Benchmark:**
  - Hợp nhất toàn bộ quy chuẩn giao diện vào tài liệu `docs/DESIGN-SYSTEM.md`.
  - Thiết lập mục lục điều hướng trung tâm tại `docs/README.md`.
  - Di chuyển các bản kế hoạch đã hoàn thành và báo cáo audit thời điểm vào `docs/archive/` kèm banner ghi nhận commit gốc và trạng thái superseded.
  - Di chuyển đề xuất Group AHP sang `docs/proposals/GROUP-AHP-PROPOSAL.md` kèm thông báo chưa triển khai trong mã nguồn hiện hành.
  - Di chuyển các tệp kết quả đo lường benchmark sang `docs/qa/evidence/performance/`.
  - Viết lại toàn diện `README.md` ở thư mục gốc phản ánh chính xác 100% hiện trạng mã nguồn.

---

## [1.5.0] - 2026-10-24

### Full-Sweep QA Audit & Blank Screen (P0) Remediation

- **Tiệt trừ triệt để 100% lỗi Màn hình trắng (Blank Screen - P0):**
  - **Tái hiện thực nghiệm:** Quét tự động 230 route × role combinations, phát hiện và lập danh mục chính xác 73 trường hợp trả về HTTP 404 với 0 byte body rỗng (`Content-Length: 0`).
  - **Cấu hình Pipeline:** Kích hoạt `app.UseStatusCodePagesWithReExecute("/Home/Error", "?statusCode={0}")` bắt toàn bộ HTTP status code 400-599 rỗng body cho các truy vấn GET/HEAD, đảm bảo 100% route bị lỗi đều hiển thị trang HTML hợp lệ, có cấu trúc `#main-content`, logo và điều hướng.
  - **Bảo vệ Endpoint POST:** Bổ sung middleware giới hạn `StatusCodePages` chỉ áp dụng cho GET/HEAD để bảo toàn status code gốc cho các form POST bị từ chối CSRF (HTTP 400 Bad Request).
- **Thiết kế lại Giao diện Trang Lỗi (`Views/Shared/Error.cshtml`):**
  - Thiết kế card giao diện theo phong cách Executive Navy+Gold sang trọng, đồng bộ với hệ thống Design System.
  - Bản địa hóa thông điệp lỗi tiếng Việt thân thiện, rõ ràng theo từng mã phản hồi: 404 (Không tìm thấy trang), 403 (Truy cập bị từ chối), 400 (Yêu cầu không hợp lệ / CSRF hết hạn), 429 (Quá nhiều yêu cầu), 500 (Lỗi máy chủ nội bộ).
  - Tích hợp nút thao tác nhanh: "Quay lại", "Về bảng điều khiển", cùng hiển thị mã `RequestId` tra cứu log.
- **Sửa Broken Link trên Dashboard (P0):**
  - Sửa liên kết `ApprovalController` không tồn tại tại `Views/Dashboard/Index.cshtml:796` thành `DecisionResultController.Index` với `batchId`, đưa người quản lý đến đúng màn hình phê duyệt đợt đánh giá.
- **Graceful Routing cho MCDM Controllers (AHP, TOPSIS, DecisionResult, Evaluation, Report):**
  - Bổ sung route mặc định không truyền `batchId` (`/AHP`, `/TOPSIS`, `/DecisionResult`, `/Evaluation`, `/Report`).
  - Thay thế hành vi `NotFound()` bằng `RedirectToAction("Index", "EvaluationBatch")` kèm thông báo `TempData["WarningMessage"]` hướng dẫn người dùng chọn đợt đánh giá.
- **Bổ sung CSS Design Tokens & Dark Theme Palette (`tokens.css`):**
  - Bổ sung 5 tokens CSS còn thiếu: `--brand-primary`, `--primary`, `--muted-dark`, `--shadow-elevated`, `--shadow-sm`.
  - Bổ sung toàn bộ biến `[data-theme="dark"]` / `[data-bs-theme="dark"]` với độ tương phản cao, triệt tiêu nguy cơ chữ trắng trên nền trắng khi trình duyệt bật dark mode.
- **Cấu hình Request Localization:**
  - Thiết lập `vi-VN` với `NumberDecimalSeparator = "."` và `NumberGroupSeparator = ","` để model binder phân giải chính xác số thập phân từ cả input HTML5 và định dạng văn bản.
- **Mở rộng Test Suite:**
  - Bổ sung bộ test tích hợp `SupplierSelectionDSS.Tests/Integration/RouteSmokeAndBlankScreenSweepTests.cs`.
  - Tăng tổng số test tự động từ 190 lên **199 tests**, 100% Passed.
  - Quét lại crawler: **0 trường hợp màn hình trắng** trên toàn bộ 230 route × role combinations.

---

## [1.4.2] - 2026-10-23

### AHP Reciprocal Input Overhaul & Workflow Hardening

- **AHP Pairwise Scale Centralization & Reciprocal Mapping (Priority 1):**
  - Added `Constants/SaatyScale.cs` with the complete 17-point Saaty scale (`1/9` to `9`), providing bidirectional mapping, exact 4-decimal fractions (`0.3333m` <-> `3.0000m`, `0.1111m` <-> `9.0000m`), and automated reciprocal calculation.
  - Replaced decimal inputs in `Views/AHP/Index.cshtml` with discrete dropdowns defaulting to `"Select..."`, featuring instant lower-triangle reciprocal mirroring and real-time natural language pair explanations.
  - Resolved floating point reciprocal drift that previously caused `1 / 0.1111 = 9.0009m`, strictly satisfying database constraint `CK_AHPComp_Value (BETWEEN 0.1111 AND 9)`.
  - Adjusted `AHPCalculationService.ReciprocityTolerance` to `0.01` to safely accommodate standard 4-decimal fraction representations.
  - Replaced technical RowVersion warning with a user-friendly concurrency advisory banner.
- **Criteria Creation Blank Screen Fix:**
  - Added `@section Styles` referencing `criteria.css` in `Views/Criteria/Create.cshtml`.
  - Loaded base jQuery in `Views/Shared/_ValidationScriptsPartial.cshtml` before unobtrusive validation to eliminate `ReferenceError: jQuery is not defined`.
  - Added top header back navigation and standardized validation feedback messages in English.
- **Report Route HTTP 404 Resolution:**
  - Corrected report view link in `Views/Dashboard/Index.cshtml` to target `Index` with `batchId`.
  - Added backward-compatible `[HttpGet] [Route("Report/ViewReport")]` and `[Route("Report/Index")]` endpoints in `ReportController` to smoothly redirect legacy link structures.
- **Product Group Supplier Assignment Overhaul:**
  - Replaced collapsed inline checkbox list with a modern 2-column responsive card grid in `Views/ProductGroup/Suppliers.cshtml` and `wwwroot/css/pages/product-group.css`.
  - Added instant search text filtering, selected counter badge, bulk selection controls ("Select All Visible", "Clear All"), full-card clickability, and unsaved changes navigation warnings.
  - Preserved already-assigned inactive suppliers with dedicated `(Inactive)` badges.
- **Audit Log Sensitive Credential Masking & Diff Pre-formatting:**
  - Added regex sanitization in `AuditLogService` redacting `PasswordHash`, `password`, `token`, and `secret` in both logging and search workflows.
  - Formatted JSON diff views in `Views/AuditLog/Index.cshtml` with scrollable `<pre class="audit-change-pre">` containers.
- **English UI Synchronization & Automated Test Suite Expansion:**
  - Localized remaining Vietnamese UI strings across Criteria, Report, AHP, and Product Group screens into clean English.
  - Expanded automated test suite from 164 to **190 passing xUnit tests** with `CriteriaWorkflowTests` and `SaatyScaleAndWorkflowHardeningTests`.

---

## [1.4.1] - 2026-10-23

### UI Assets, Layout Consistency & English Workspace Synchronization

- **Bootstrap Icons Font Path Fix:**
  - Corrected `@font-face` URL in `wwwroot/css/bootstrap-icons.css` from `fonts/bootstrap-icons.woff2` to `../fonts/bootstrap-icons/bootstrap-icons.woff2` (and `.woff`), resolving HTTP 404/decode failures and restoring all glyph icons across sidebar, breadcrumbs, buttons, KPI cards, tables, and empty states.
- **Product Groups & Shared Layout Polish:**
  - Promoted `.filter-card` with consistent padding (`20px 24px`) and bottom margin (`24px`) into shared `wwwroot/css/components/cards.css` and `product-group.css`, eliminating border flushness and table contact.
  - Standardized `.btn-action-dots` across shared `wwwroot/css/components/buttons.css` and `product-group.css`, replacing unstyled browser-native buttons with refined dropdown triggers.
  - Added `aria-haspopup="true"`, dynamic `aria-expanded` attributes, and `Escape` key focus restoration to dropdown menus in both `ProductGroup/Index.cshtml` and `Supplier/Index.cshtml`.
- **CSS Pipeline & Typography Unification:**
  - Modernized typography token `--font-serif` to clean enterprise sans-serif (`-apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif`) across all headers, cards, and labels.
  - Added `font-variant-numeric: tabular-nums` to `table`, `.data-table`, `.card-value`, `.ranking-score`, `.kpi-value`, and metric cells for aligned financial/operational numbers.
  - Made `tools/perf/bundle_css.py` portable across all operating systems using repository-relative root calculation, and regenerated `wwwroot/css/site.css` (77.6 KB).
- **Dashboard Data Clarity & English UI Synchronization:**
  - Synchronized complete English UI across Suppliers, Product Groups, and Dashboard views (page headers, KPI labels, filters, table headers, status badges, confirmation modals, and empty states).
  - Clarified trend chart metric as **Supplier Participations** across batches with subtitle `"Monthly batch count and total supplier participations across batches"`.
  - Upgraded donut legend and tooltip percentages to decimal formatting (`(val * 100.0 / total).ToString("0.#") + "%"`), resolving integer division truncation.
  - Consolidated duplicate empty boxes into a single informative 2-column card (`.panel-card-span2`) when TOPSIS calculations are pending, providing clear guidance and role-aware action links.
  - Made workflow next-step links and action buttons role-aware, gracefully falling back to `EvaluationBatch/Details` for unauthorized roles to prevent 403 errors.
  - Updated `AGENTS.md` language guidelines to standardize on English administrative UI.

---

## [1.4.0] - 2026-10-23

### Comprehensive System Audit Remediation (Security, Concurrency, Auditability & UX)

- **Security & Session Integrity (P0 — F01, F04):**
  - Replaced all `innerHTML` string interpolation in `Views/EvaluationBatch/Create.cshtml` with safe DOM creation (`createElement`, `textContent`, `replaceChildren`) to eliminate stored DOM XSS sinks.
  - Added `UserCookieSecurityStamp` (`dss:security_stamp`) and `CookieAuthenticationOptions.Events.OnValidatePrincipal` in `Program.cs` to validate active user status, password hash stamp, and live role on every request; added safe local `ReturnUrl` redirection on login.
- **Aggregate Concurrency & Data Integrity (P0/P1 — F02, F03, F10):**
  - Updated `EvaluationController.Save` and `EvaluationService.SaveAsync` to inspect `ModelState.IsValid`, preserve raw invalid inputs without deleting existing scores, require explicit `ClearedCells` flags to delete cells, and treat unchanged score saves as no-ops.
  - Added `BatchConcurrencyHelper` to verify and atomically bump `EvaluationBatch.RowVersion` (`WHERE BatchID = @id AND RowVersion = @rv`) inside transactions across all batch, score, AHP, TOPSIS, and decision mutations.
  - Updated SQL Server triggers (`01_schema.sql`, `Run_All.sql`, `07_Triggers.sql`, `20261023_trigger_batch_state_locks.sql`) to block child table mutations when a batch is `Completed` or `Cancelled`.
  - Wrapped administrator role/status updates in `IsolationLevel.Serializable` transactions in `UserService` to prevent concurrent demotions from leaving zero active administrators.
- **Immutable Decision History & Frozen Snapshots (P1 — F05, F06):**
  - Removed `RemoveRange` on non-final `Approvals`; decision events remain append-only and are marked as `[Superseded ...]` when scores or AHP weights change.
  - Upgraded `BatchRoundSnapshotData` (`SchemaVersion = 2`) to store full supplier/criterion metadata, raw scores, AHP weights, TOPSIS matrices, ranking, and sensitivity stability; updated `DecisionResultService` and `ReportService` to serve completed batches directly from frozen snapshots.
- **Workflow Readiness, UX & Accessibility (P1/P2 — F07, F08, F09, F11, F12):**
  - Introduced `BatchWorkflowReadinessService` shared across `EvaluationBatch/Details` and `DashboardService`.
  - Rendered `_Topbar.cshtml` in `_Layout.cshtml` with `#sidebarToggle` (`aria-controls="appSidebar"`, `aria-expanded`) for viewports `<= 900px`.
  - Added `AbortController`, request sequence counter, and supplier selection preservation in `Views/EvaluationBatch/Create.cshtml`.
  - Added Shared Batch Matrix disclosure banner in `Views/AHP/Index.cshtml`, progressive disclosure (`<details>`) in `Views/TOPSIS/Index.cshtml`, and native `checkValidity()`/`requestSubmit()` + keyboard focus trap in `wwwroot/js/site.js`.
- **Performance, Pagination & Automated Verification (P2 — F13, F14, F15):**
  - Eliminated duplicate `TOPSISService.GetWorkspaceAsync` calls in `DecisionResultService` and `ReportService`, gated `PerfBenchmarkRunner` behind `DSS_RUN_PERF=1`, and protected pagination against `int` overflow.
  - Expanded automated test suite to **164 passing xUnit tests**, including `McdmBenchmarkParityTests`, `AuditFindingsRegressionTests`, and disposable SQL Server `SqlServerConcurrencyAndTriggerTests`.

## [1.3.0] - 2026-10-22

### Tối Ưu Hiệu Năng, Giao Diện & Toàn Vẹn Luồng Nghiệp Vụ (Round 3 Optimization)

- **Đo lường & Tối ưu truy vấn dữ liệu (Data Access Optimization):**
  - **Dashboard:** Giảm 53% số lệnh SQL (từ 17 xuống 8 câu lệnh), loại bỏ tích Descartes (`Suppliers` × `Criteria`), bổ sung bộ đệm `IMemoryCache` (30 giây) cho 6 KPI hệ thống, giới hạn dropdown `Take(50)`. Thời gian phản hồi p50 giảm từ **25.649,8 ms** xuống **155,2 ms** (nhanh hơn **165 lần / giảm 99,4%**).
  - **Audit Log:** Bổ sung chỉ mục `IX_AuditLogs_ActionTime` trên 10.000 dòng nhật ký. Thời gian phản hồi p50 giảm từ **580,4 ms** xuống **40,1 ms** (nhanh hơn **14,5 lần / giảm 93,1%**).
  - **Split Queries:** Áp dụng `.AsSplitQuery()` cho các truy vấn nạp đồng thời `Suppliers` và `Criteria` tại `EvaluationService`, `ReportService`, và `TOPSISService`, ngăn ngừa bùng nổ dữ liệu truyền tải.
- **Tối ưu Tài nguyên tĩnh & Phân phối (Static Asset Delivery):**
  - **Cục bộ hóa Font & Icon 100%:** Tải và nhúng toàn bộ font Source Serif 4 (WOFF2) và Bootstrap Icons v1.11.3 vào kho cục bộ (`wwwroot/fonts/`), loại bỏ hoàn toàn các liên kết CDN (`fonts.googleapis.com`, `cdn.jsdelivr.net`), giúp hệ thống chạy độc lập 100% trong môi trường mạng nội bộ (intranet/offline).
  - **Xóa bỏ thác nước `@import`:** Đóng gói toàn bộ token, kiểu chữ, bố cục và component vào `site.css` (76 KB), xóa bỏ chuỗi 26 file con nạp tuần tự. Các view nạp CSS đặc thù qua `@section Styles` kèm `asp-append-version="true"`.
  - **Nén phản hồi & Bộ đệm:** Kích hoạt nén Brotli + Gzip (`CompressionLevel.Fastest`) và cấu hình `Cache-Control: public, max-age=31536000, immutable` cho tài nguyên tĩnh gắn mã phiên bản.
  - **Chuyển đổi hình ảnh WebP:** Giảm 75,2% dung lượng ảnh hệ thống (`access-denied-duck.webp` 4,1 KB, `login-left.webp` 18,7 KB, `sidebar-bg.webp` 2,9 KB) kèm thẻ `<picture>` fallback.
- **Khả năng tiếp cận (Accessibility - A11y) & Trải nghiệm người dùng (UX):**
  - Bổ sung **Skip-link** (`#main-content`) và chuẩn hóa `:focus-visible` phục vụ điều hướng hoàn toàn bằng bàn phím.
  - Thanh bên di động (Mobile Sidebar) được trang bị backdrop làm mờ, khóa cuộn thân trang (`overflow: hidden`), hỗ trợ đóng bằng phím `Escape` hoặc khi bấm ngoài.
  - Ma trận so sánh AHP được bổ sung `scope="col"`, `scope="row"`, nhãn `aria-label` chi tiết cho từng ô thang đo Saaty, tiêu đề hàng/cột cố định (`position: sticky`) khi cuộn ngang/dọc.
  - Các biểu đồ Dashboard được gắn `role="img"`, `aria-label` và bảng tóm tắt số liệu ẩn cho trình đọc màn hình (`.sr-only`).
  - Tách toàn bộ script nội tuyến của trang AHP sang `wwwroot/js/pages/ahp.js` và dọn dẹp 35 thuộc tính `style="..."` tĩnh trên Dashboard vào class CSS trong `dashboard.css`.
  - Hỗ trợ chuẩn người dùng nhạy cảm chuyển động qua `@media (prefers-reduced-motion: reduce)`.
- **Toàn vẹn Nghiệp vụ & Dữ liệu (Business Logic Hardening):**
  - **Lưu vết Snapshot vòng đánh giá (C1):** Bổ sung bảng `BatchRoundSnapshots` lưu trữ toàn vẹn JSON UTF-8 của đợt đánh giá khi yêu cầu **Đánh giá lại (Re-evaluation)** hoặc **Phê duyệt chính thức (Final Approval)**, không làm mất dữ liệu lịch sử các vòng trước.
  - **Tự động hủy phê duyệt chờ khi sửa điểm/trọng số (C2):** Tự động vô hiệu hóa các bản ghi `Approvals` chưa hoàn tất khi lưu điểm đánh giá hoặc cập nhật ma trận AHP.
  - **Bắt buộc giải trình khi chọn NCC ngoài Top 1 (C4):** Yêu cầu nhập lý do giải trình khi phê duyệt nhà cung cấp không xếp hạng 1 TOPSIS (`RankNo != 1`), bổ sung badge cảnh báo trực quan trên giao diện phê duyệt.
  - **Kiểm soát đồng thời lạc quan (C5):** Bắt `DbUpdateConcurrencyException` và dịch thành thông báo tiếng Việt thân thiện trên toàn bộ các tác vụ lưu điểm, lưu AHP và phê duyệt.
  - **Khóa đơn vị đo tiêu chí đang sử dụng (C6):** Ngăn chặn chỉnh sửa thuộc tính `Unit` trên các tiêu chí đã có điểm đánh giá hoặc dữ liệu AHP/TOPSIS.
  - **Tái sử dụng báo cáo sẵn có (A5):** Cung cấp nút tải tức thì báo cáo PDF/Excel đã sinh kèm nút "Tạo lại" khi cần cập nhật.
- **Đề xuất Kiến trúc Hội đồng Đa Chuyên gia (Group AHP Proposal):**
  - Soạn thảo tài liệu thiết kế học thuật `docs/proposals/GROUP-AHP-PROPOSAL.md` theo phương pháp Trung bình nhân (Geometric Mean - AIJ của Thomas L. Saaty), gồm thiết kế DDL 2 bảng `AHPEvaluatorAssignments` và `AHPEvaluatorComparisons`, công thức toán học và chỉ số đồng thuận nhóm.
- **Đồng bộ Cơ sở dữ liệu & Kiểm thử:**
  - Đồng bộ 100% CSDL qua bản vá `database/patches/20261022_round3_indexes_and_snapshots.sql`, cập nhật `01_schema.sql` và `database/scripts/*`.
  - Đạt 100% qua công cụ kiểm tra `python tools/verify/verify_schema_sync.py` (18 bảng, 21 chỉ mục, 7 triggers, 2 views).
  - Bộ kiểm thử tự động tăng lên **151 ca kiểm thử** (`151 passed, 0 failed`).

## [1.2.0] - 2026-10-22

### Củng Cố Toàn Diện & Tự Động Hóa CI (Round 2 Hardening)
- **Khắc phục lỗi biên dịch & CI Xanh 100%:** Sửa lỗi kiểu trả về P0 của `PagedResult<T>.CreateAsync`, cục bộ hóa assets CSS/font và dọn dẹp cảnh báo EOL.
- **An toàn Cơ sở Dữ liệu & Đồng bộ Schema:**
  - Bổ sung chốt an toàn `SET NOEXEC ON` và `@ConfirmRecreate = 'YES'` cho các script tạo/xóa database.
  - Bổ sung công cụ `tools/verify/verify_schema_sync.py` đối chiếu tự động 17 bảng, 7 triggers, 2 views, 16 indexes.
  - Thay thế toàn bộ liên kết tuyệt đối `file:///` bằng relative links.
- **Bảo mật & Tách biệt Trách nhiệm (Security & Hardening):**
  - Tách `ILoginAttemptService` & `LoginAttemptService` sử dụng `IMemoryCache` có giới hạn (`SizeLimit = 10,000`, 15 phút, khóa theo `IP + Username`) kết hợp ASP.NET Core IP `RateLimiter` (`"LoginLimiter"`).
  - Thay hash mật khẩu demo bằng BCrypt chuẩn `$2a$11$...`.
  - Triển khai middleware chặn truy cập tĩnh `/reports/*` trước `UseStaticFiles()` trả về HTTP 404 Not Found.
  - Thêm 11 test bảo mật tích hợp (`LoginAttemptServiceTests`, `SecurityIntegrationTests`).
- **Nâng cao Chất lượng & Xử lý Ngoại lệ:**
  - Loại bỏ chuỗi ma thuật `"PDF"`/`"Excel"`, inject `ILogger<T>` cho toàn bộ service và controller.
  - Dọn dẹp policy thừa, tạo lớp `BusinessRuleException` chuẩn hóa thông báo lỗi thân thiện.
- **Kiểm soát Đồng thời Lạc quan (Optimistic Concurrency Control):**
  - Bổ sung cột `RowVersion ROWVERSION NOT NULL` trên bảng `EvaluationBatches`.
  - Cấu hình EF Core `[Timestamp]` / `IsRowVersion()` và xử lý `DbUpdateConcurrencyException`.
  - Bổ sung script vá `database/patches/20261022_add_rowversion.sql` và unit test kiểm chứng concurrency.
- **Kiểm chứng Thuật toán & Đo lường Coverage:**
  - Thu thập Cobertura coverage thực tế: **141 tests** (141 passed).
  - Độ bao phủ: `TOPSISCalculationService` 94.95% dòng (89.02% nhánh), `SensitivityAnalysisService` 95.20% dòng (90.62% nhánh), `AHPCalculationService` 85.48% dòng (80.88% nhánh).
  - Độc lập kiểm chứng sai số RGMM vs Eigenvector qua `tools/verify/verify_mcdm.py` ($\approx 1.2 \times 10^{-3}$).
  - Soạn thảo tài liệu dọn dẹp lịch sử Git an toàn `docs/HISTORY_CLEANUP.md`.

## [1.1.0] - 2026-10-22

### Phase 1: Vệ sinh Kho mã nguồn (Repository Hygiene)
- Bổ sung `.gitignore` chuẩn hóa cho .NET và Visual Studio, ngăn chặn rò rỉ `.vs/`, `bin/`, `obj/`, `*.user`, `*.suo`, và các tệp báo cáo cá nhân.
- Gỡ bỏ theo dõi (untrack) khỏi chỉ mục Git các tệp rác và tệp dữ liệu cá nhân (`.vs/`, `obj/`, `SupplierSelectionDSS.csproj.user`, `wwwroot/reports/*.pdf|xlsx`).
- Thêm `.gitattributes` để chuẩn hóa EOL (CRLF/LF) và mã hóa UTF-8.
- Bổ sung tệp giấy phép phần mềm mã nguồn mở `LICENSE` (MIT License).
- Thêm cấu hình `.editorconfig` chuẩn hóa phong cách viết mã C# và Razor.

### Phase 2: Tái lập Môi trường & Cơ sở Dữ liệu (Reproducibility)
- Tích hợp dự án kiểm thử `SupplierSelectionDSS.Tests` trực tiếp vào repo dưới định dạng xUnit, đồng bộ cấu trúc solution `.slnx`.
- Cấu hình `<DefaultItemExcludes>` trong `SupplierSelectionDSS.csproj` để loại trừ mã test khỏi tiến trình biên dịch chính.
- Chuyển `Moq` và các thư viện kiểm thử ra khỏi dự án web chính; hạ phiên bản `FluentAssertions` về `7.2.0` (giấy phép Apache-2.0 an toàn).
- Tạo thư mục `database/` chứa tệp kịch bản `01_schema.sql` (17 bảng, 7 triggers kiểm soát tính toàn vẹn, 2 views thống kê) và `02_seed.sql` (dữ liệu mẫu: nhóm hàng, 8 tiêu chí Benefit/Cost, 5 NCC, 4 tài khoản người dùng băm BCrypt).
- Bổ sung tệp hướng dẫn `AGENTS.md` và `database/README.md`.

### Phase 3: Khóa Thuật toán bằng Kiểm thử Độc lập (Algorithm Lock)
- **TOPSIS - Xử lý cột toàn 0 (Zero-variance criteria):**
  - *Hành vi trước:* Ném `InvalidOperationException` làm dừng toàn bộ tiến trình đánh giá nếu có một tiêu chí mà tất cả NCC đều có giá trị bằng 0 (ví dụ: tỷ lệ lỗi = 0% ở mọi NCC).
  - *Hành vi sau:* Không ném lỗi. Chuẩn hóa cột này về 0, ghi nhận chỉ số tiêu chí vào `ZeroVarianceCriteriaIndices` trong `TOPSISCalculationResult` để cảnh báo rằng tiêu chí này không có khả năng phân biệt giữa các nhà cung cấp.
- **TOPSIS - Hạng khi Closeness Coefficient bằng nhau:**
  - *Hành vi trước:* Gán thứ hạng tuần tự (1, 2, 3, 4) ngay cả khi hai nhà cung cấp có cùng CC và khoảng cách $D^+$.
  - *Hành vi sau:* Áp dụng xếp hạng chuẩn thi đấu (Standard Competition Ranking - 1, 2, 2, 4). Cung cấp cờ `HasTies = true` khi có đồng hạng.
- **TOPSIS - Trường hợp $D^+ + D^- = 0$ (Các nhà cung cấp giống hệt nhau):**
  - *Hành vi trước:* Gán $CC = 0.0$ nhưng vẫn gán hạng tuần tự 1, 2, 3.
  - *Hành vi sau:* Bắt buộc tối thiểu 2 nhà cung cấp. Khi tất cả NCC có điểm giống hệt nhau trên mọi tiêu chí, toàn bộ nhận $CC = 0.0$ và đồng hạng 1 (`IsIndistinguishable = true`).
- **TOPSIS - Ràng buộc số lượng nhà cung cấp:**
  - Yêu cầu tối thiểu 2 nhà cung cấp để thực hiện so sánh đa tiêu chí TOPSIS.
- **Bộ Kiểm Thử Độc Lập:**
  - Bổ sung công cụ kiểm chứng độc lập bằng Python & NumPy (`tools/verify/verify_mcdm.py`).
  - Đối chiếu trọng số AHP giữa Geometric Mean và Principal Eigenvector (sai số $< 0.0015$).
  - Đối chiếu 100% số liệu trung gian của TOPSIS (PIS, NIS, $D^+$, $D^-$, CC, Rank) với bộ benchmark độc lập.
  - Kiểm thử các tính chất bất biến toán học: tính bất biến theo tỷ lệ nhân dương (Scale Invariance), tính bất biến theo hoán vị hàng (Permutation Invariance).
  - Đạt 114 test vượt qua với độ bao phủ nhánh thuật toán tuyệt đối.

### Phase 4: Bảo mật & Độ Bền Vững (Security & Hardening)
- **Bảo vệ tệp báo cáo:** Chuyển toàn bộ nơi lưu trữ báo cáo ra ngoài webroot vào thư mục cách ly `App_Data/reports` (hỗ trợ cấu hình tùy biến qua `appsettings.json`).
- **Chặn truy cập tĩnh:** Cấu hình middleware `UseStaticFiles` chặn hoàn toàn việc gọi trực tiếp URL tĩnh `/reports/*` khi chưa xác thực, trả về HTTP `404 Not Found`.
- **Chống leo quyền thư mục (Path Traversal):** Áp dụng `Path.GetFullPath` và đối chiếu tiền tố thư mục chuẩn hóa tại `ReportService.GetDownloadAsync`.
- **Bảo vệ Đăng nhập:**
  - Chống User Enumeration: Chuẩn hóa thông báo lỗi chung cho cả hai trường hợp sai tài khoản và sai mật khẩu.
  - Chống Timing Attack: Thực thi xác thực BCrypt giả lập khi người dùng không tồn tại.
  - Khóa tài khoản (Lockout): Tự động khóa đăng nhập 15 phút sau 5 lần thử sai liên tiếp.
  - Ghi nhật ký kiểm toán (Audit Log) và hệ thống log `ILogger` cho mọi lượt thử đăng nhập.
- **Bảo vệ vai trò Quản trị viên:** Chặn việc vô hiệu hóa hoặc hạ quyền tài khoản Administrator hoạt động cuối cùng của hệ thống trong `UserService.UpdateAsync`.
- **Bộ lọc CSRF toàn cục:** Bổ sung `AutoValidateAntiforgeryTokenAttribute` cho toàn bộ các yêu cầu HTTP `POST`, `PUT`, `DELETE`.
- **Security Response Headers:** Tự động chèn `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`, `Referrer-Policy: strict-origin-when-cross-origin`.
- **Health Check:** Bổ sung endpoint `/health` kiểm tra trạng thái hoạt động của hệ thống.

### Phase 5: Nâng Cao Chất Lượng Mã Nguồn (Code Quality)
- Loại bỏ các chuỗi ký tự ma thuật (magic strings), chuẩn hóa thành các hằng số rõ ràng:
  - `Constants/CriteriaUnits.cs`: Hằng số `Rating = "Điểm"` kèm phương thức kiểm tra thang đo.
  - `Constants/ReportTypes.cs`: Hằng số `Pdf = "PDF"` và `Excel = "Excel"`.
- Giới hạn tham số phân trang `pageSize` trong `PagedResult.CreateAsync` (`Math.Clamp(pageSize, 1, 100)`).
- Xử lý triệt để toàn bộ cảnh báo trình biên dịch nullable (CS8602, CS8604), đưa số lượng cảnh báo compiler của dự án về mức **0 cảnh báo, 0 lỗi**.

### Phase 6: Tính Năng Học Thuật (Academic Features)
- **Hiển thị Bảng Trung Gian TOPSIS:**
  - Bổ sung cấu trúc dữ liệu `TOPSISMatrixRowViewModel`.
  - Hiển thị Ma trận Chuẩn hóa Vector ($R = [r_{ij}]$) và Ma trận Chuẩn hóa có trọng số ($V = [v_{ij}]$) trực quan trên giao diện `Views/TOPSIS/Index.cshtml`.
  - Tích hợp thêm các sheet "Normalized Matrix" và "Weighted Matrix" vào tệp xuất Excel (ClosedXML).
- **Phân Tích Độ Nhạy (Sensitivity Analysis):**
  - Xây dựng `SensitivityAnalysisService` mô phỏng biến thiên trọng số từng tiêu chí $\pm 10\%, \pm 20\%$.
  - Tái cân bằng tỷ lệ các tiêu chí còn lại để tổng trọng số luôn bảo toàn đúng bằng 1.0.
  - Đánh giá tính ổn định của nhà cung cấp dẫn đầu (#1), phát hiện các tiêu chí nhạy cảm, tính toán phần trăm độ vững bền (`RobustnessPercentage`).
  - Hiển thị bảng phân tích độ nhạy trên giao diện TOPSIS, trang Quyết định Phê duyệt (`DecisionResult`), tệp xuất Excel và báo cáo PDF (QuestPDF).
  - Bổ sung bộ unit test tự động cho `SensitivityAnalysisService` (nâng tổng số test lên 123 tests).

### Phase 7: Tài Liệu Học Thuật & CI Pipeline (Documentation & CI)
- Soạn thảo tài liệu toán học chuyên sâu `docs/ALGORITHMS.md`.
- Soạn thảo tài liệu kiến trúc phần mềm, bảo mật và vòng đời nghiệp vụ `docs/ARCHITECTURE.md`.
- Soạn thảo `README.md` song ngữ (Anh - Việt) kèm hướng dẫn dựng dự án trên máy trống.
- Cập nhật toàn bộ trạng thái trong báo cáo kiểm toán độc lập `docs/AUDIT.md`.
- Thiết lập CI Pipeline tự động bằng GitHub Actions `.github/workflows/ci.yml` trên nền .NET 10.
