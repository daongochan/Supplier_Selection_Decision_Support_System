# Kiến trúc Hệ thống Supplier Selection DSS

Tài liệu này mô tả chi tiết kiến trúc tổng thể, thiết kế bảo mật, vòng đời nghiệp vụ và mô hình dữ liệu của hệ thống **Supplier Selection Decision Support System (DSS)**.

---

## 1. Kiến trúc Tổng thể (High-Level Architecture)

Hệ thống được xây dựng theo kiến trúc phân tầng (Layered Architecture) trên nền tảng **ASP.NET Core 10 (MVC)** kết hợp **Entity Framework Core 10** và cơ sở dữ liệu **Microsoft SQL Server**.

```mermaid
graph TD
    User["Người dùng (Web Browser)"] -->|HTTPS / Cookie Auth| WebApp["ASP.NET Core 10 MVC"]
    
    subgraph WebApp [Tầng Trình diễn & Điều hướng]
        Middleware["Security Headers / CSP Nonce / Rate Limiter / Antiforgery"]
        Controllers["Controllers & REST API v1 (/api/v1/*, Notifications)"]
        Views["Razor Views (EN/VI Localizer + Popover Notifications)"]
    end

    subgraph ServiceLayer [Tầng Nghiệp vụ & Thuật toán]
        AHPCalc["AHPCalculationService (RGMM, AIJ Group AHP, Consistency Repair)"]
        TOPSISCalc["TOPSISCalculationService (Vector Norm, Competition Ranking)"]
        CrossVal["McdmCrossValidationService (Entropy, VIKOR, Critical Thresholds)"]
        SensCalc["SensitivityAnalysisService (±10%, ±20% Weight Perturbation)"]
        AllocLP["OrderAllocationService (Discrete Branch-and-Bound LP, HHI)"]
        RiskML["SupplierRiskScoringService + PostContractReviewService (OLS, Closed-Loop KPI)"]
        AiCopilot["AiCopilotService + RfqDocumentParser (Brief, RFQ, AHP Coach)"]
        BizServices["AHPService, GroupAHPService, TOPSISService, WebhookOutboxService, ..."]
        ExportServices["QuestPDF (PDF Export), ClosedXML (Excel/CSV Export & Import)"]
    end

    subgraph AIProviders [AI Copilot & Integrations - Safe Defaults Off/Offline]
        GeminiAPI["Offline Copilot Default · Optional Gemini/OpenAI · Outbox Webhooks (Disabled Default)"]
    end

    subgraph DataLayer [Tầng Dữ liệu & Cache]
        EFContext["ApplicationDbContext (EF Core 10) + Atomic Login/DataProtection (Local or SQL MultiInstance)"]
        Storage["App_Data/reports (or Shared ReportsPath in Multi-Instance)"]
    end

    subgraph Database [Cơ sở Dữ liệu]
        SQLServer[("SQL Server (26 Tables, 12 Triggers, 2 Views, 27 Indexes)")]
    end

    Middleware --> Controllers
    Controllers --> Views
    Controllers --> BizServices
    Controllers --> AiCopilot
    BizServices --> AHPCalc
    BizServices --> TOPSISCalc
    BizServices --> CrossVal
    BizServices --> SensCalc
    BizServices --> AllocLP
    BizServices --> RiskML
    BizServices --> ExportServices
    AiCopilot -->|MultiProviderAiTransport| GeminiAPI
    BizServices -->|IWebhookDispatcher| GeminiAPI
    BizServices --> EFContext
    ExportServices --> Storage
    EFContext --> SQLServer
```

---

## 2. Vòng đời Nghiệp vụ Đợt Đánh giá (Evaluation Batch Lifecycle)

Mỗi đợt lựa chọn nhà cung cấp (`EvaluationBatch`) tuân thủ nghiêm ngặt máy trạng thái hữu hạn (Finite State Machine). Các trigger trong SQL Server và nghiệp vụ trong `EvaluationBatchService` đảm bảo không có bước nào bị nhảy cóc hoặc vi phạm toàn vẹn dữ liệu.

```mermaid
stateDiagram-v2
    [*] --> Draft : Tạo mới đợt đánh giá
    Draft --> Evaluating : Kích hoạt đánh giá (Có đủ NCC & Tiêu chí)
    Draft --> Cancelled : Hủy bỏ đợt đánh giá
    
    state Evaluating {
        [*] --> Scoring : Chấm điểm nhà cung cấp
        Scoring --> AHP_Matrix : Thiết lập ma trận so sánh cặp AHP
        AHP_Matrix --> AHP_Consistent : Tính trọng số (CR <= 0.10)
        AHP_Consistent --> TOPSIS_Run : Tính khoảng cách & Closeness (TOPSIS)
        TOPSIS_Run --> Decision_Review : Xem xếp hạng & Phân tích độ nhạy
    }
    
    Evaluating --> Completed : Phê duyệt kết quả chính thức (Approval)
    Evaluating --> Cancelled : Hủy bỏ đợt đánh giá
    Completed --> [*] : Xuất báo cáo (PDF / Excel)
    Cancelled --> [*]
```

### Ràng buộc trạng thái:
1. **Draft:** Chỉ cho phép thêm/bớt nhà cung cấp và tiêu chí thuộc nhóm hàng. Chưa cho phép chấm điểm.
2. **Evaluating:** Ma trận điểm được khóa cấu trúc. Chuyên gia nhập điểm và lập ma trận so sánh cặp AHP. Phải đạt $CR \le 0.10$ mới được phép kích hoạt tính TOPSIS.
3. **Completed:** Đã có phê duyệt cuối cùng (`IsFinal = 1`). Mọi dữ liệu điểm số, trọng số và xếp hạng trở thành chỉ đọc (Read-only).
4. **Cancelled:** Đợt đánh giá bị hủy, không thể chỉnh sửa hay phê duyệt tiếp.

---

## 3. Kiến trúc Bảo mật (Security Architecture)

Hệ thống được thiết kế theo nguyên lý **Phòng thủ theo chiều sâu (Defense-in-Depth)** phù hợp với ứng dụng nội bộ doanh nghiệp:

### 3.1. Xác thực & Quản lý Phiên (Authentication)
- **Cơ chế:** Cookie Authentication an toàn (`HttpOnly = true`, `SameSite = Lax`, `SecurePolicy = SameAsRequest`).
- **Mã hóa mật khẩu:** Sử dụng thuật toán chuẩn công nghiệp **BCrypt** (`workFactor = 11`).
- **Chống Timing Attack:** Tại `AccountController.Login`, khi tài khoản không tồn tại, hệ thống vẫn thực thi một hàm băm BCrypt giả lập để giữ thời gian phản hồi đồng nhất với trường hợp sai mật khẩu.
- **Chống Dò quét Tài khoản (User Enumeration):** Thông báo đăng nhập luôn đồng nhất: *"Tên đăng nhập hoặc mật khẩu không chính xác"*.
- **Giới hạn Thử sai (Account Lockout):** Khóa tạm thời 15 phút nếu nhập sai mật khẩu quá 5 lần liên tiếp.

### 3.2. Bảo vệ Tệp Báo cáo & Chống Leo quyền Thư mục (Directory Traversal)
- **Tách biệt WebRoot:** Toàn bộ báo cáo PDF và Excel được lưu trữ ngoài webroot tại `App_Data/reports` (được cấu hình qua `Reports:Directory`).
- **Chặn truy cập tĩnh:** `Program.cs` cấu hình `UseStaticFiles` ngăn chặn toàn bộ các yêu cầu trực tiếp vào đường dẫn `/reports/*`, trả về mã lỗi `404 Not Found`.
- **Cổng tải an toàn:** Mọi thao tác tải file bắt buộc đi qua Action `Report/Download/{id}` có kiểm tra quyền role và ghi nhật ký kiểm toán (Audit Log).
- **Chuẩn hóa đường dẫn:** Phương thức `ReportService.GetDownloadAsync` sử dụng `Path.GetFullPath` kết hợp kiểm tra tiền tố `StartsWith(canonicalReportsDir, OrdinalIgnoreCase)` để triệt tiêu hoàn toàn nguy cơ Path Traversal (`../../`).

### 3.3. Bảo vệ Tầng Mạng & Tiêu đề Phản hồi (Security Headers)
Tích hợp Middleware tùy biến tự động chèn các tiêu đề bảo mật vào mọi phản hồi HTTP:
- `X-Content-Type-Options: nosniff` (Chống MIME-type sniffing).
- `X-Frame-Options: SAMEORIGIN` (Chống Clickjacking).
- `Referrer-Policy: strict-origin-when-cross-origin` (Bảo vệ thông tin chuyển hướng).
- `Permissions-Policy`, `Cross-Origin-Opener-Policy: same-origin-allow-popups`, `Cross-Origin-Resource-Policy: same-origin`.
- **Per-Request Nonce CSP & Loại bỏ Inline Handler:** `CspExtensions` cấp nonce Base64Url ngẫu nhiên mỗi request cho `script-src 'self' 'nonce-{nonce}' 'report-sample'` (không `'unsafe-inline'`, đặt `object-src 'none'`, `base-uri 'none'`, `form-action 'self'`), còn toàn bộ hành động giao diện dùng chung chạy qua event listener trong `wwwroot/js/site.js`.
- **Kết thúc phiên toàn diện & Bền vững đa máy:** `POST /Account/Logout` phát tiêu đề `Clear-Site-Data: "cookies", "storage", "cache"`; chế độ 1 máy mặc định lưu DataProtection tại `App_Data/keys` (chặn HTTP `404`), còn chế độ `MultiInstance:Enabled=true` lưu khóa XML trên SQL (`dbo.DataProtectionKeys` qua `SqlXmlRepository`), khóa đăng nhập nguyên tử qua `dbo.AuthLoginAttempts` (`UPDLOCK, HOLDLOCK`) và chia sẻ kho báo cáo qua `MultiInstance:SharedReportsPath`.

### 3.4. Webhook Transactional Outbox HMAC-SHA256 & Scoped REST Integration API v1
- **`WebhookOutboxService` & `WebhookOutboxBackgroundWorker` (tắt mặc định `Webhooks:Enabled=false`):** Ghi nhận sự kiện (`batch.started`, `topsis.calculated`, `decision.approved`, `decision.rejected`, `decision.reevaluated`, `post_contract.reviewed`) vào bảng `WebhookOutboxMessages` **trong cùng transaction nghiệp vụ**, giữ nguyên `X-DSS-Event-Id` qua mọi lần thử lại, ký `X-DSS-Signature-256` (`sha256=...`), chuyển `DeadLetter` khi hết `MaxAttempts` và ép buộc HTTPS + HMAC secret tối thiểu khi bật.
- **`IntegrationApiController` (`/api/v1/*`) & Health Readiness Probes:** Các endpoint `/health/live`, `/health`, `/health/ready` và `/api/v1/health` kiểm tra cấu trúc 26 bảng và trạng thái các phân hệ (`aiCopilot`, `webhooks`, `multiInstance`, kèm propagation `X-Correlation-ID`); các endpoint `batches`, `batches/{batchId}/summary`, `suppliers/{supplierId}/scorecard` yêu cầu phiên Cookie hoặc `X-Api-Key` kiểm tra constant-time (`CryptographicOperations.FixedTimeEquals`) theo bản ghi `IntegrationApiClients` có phân quyền scope (`IntegrationApiScopes`).

### 3.5. Quản trị AI Copilot & Kiểm soát Đọc Tài liệu (Human-in-the-Loop)
- **Mặc định Offline & không lưu dữ liệu phía nhà cung cấp (`store: false`):** Hệ thống cấu hình mặc định `AiCopilot:Provider = Offline` và `AllowExternalProviders = false` (chỉ gọi API ngoài khi quản trị viên bật tường minh theo từng mục đích và cấu hình tối giản payload); các yêu cầu Gemini Interactions v1 ép đặt `"store": false` và tự động dự phòng sang **Built-in Analytical Copilot (Offline)** nếu thiếu key hoặc lỗi HTTP. Điểm rủi ro và chỉ số từ AI/hồi quy gắn nhãn tham khảo (`IsReferenceIndicatorOnly`).
- **Không tự động ghi đè CSDL:** Tài liệu RFQ trích xuất từ `/Evaluation/AiExtractRfq`, ma trận gợi ý từ `/EvaluationBatch/{batchId}/AHP/AiSuggest`, và dự thảo giải trình `/DecisionResult/GenerateOverrideDraft` chỉ điền tạm vào giao diện để người dùng kiểm duyệt trước khi bấm Lưu/Phê duyệt.
- **Chống XXE & Giới hạn tài nguyên:** `RfqDocumentParser` áp dụng `DtdProcessing.Prohibit`, giới hạn tối đa 10 MB/tệp và tối đa 10 tệp/lần phân tích.

---

## 4. Ma trận Phân quyền theo Vai trò (RBAC Matrix)

Hệ thống quản lý 4 vai trò người dùng chuẩn hóa trong `Constants/UserRole.cs`:

| Chức năng | Administrator | PurchasingStaff | Expert | Manager |
| :--- | :---: | :---: | :---: | :---: |
| Quản lý Người dùng (`/User/*`) | **Toàn quyền** | Không | Không | Không |
| Xem Nhật ký Kiểm toán (`/AuditLog`) | **Toàn quyền** | Không | Không | Không |
| Quản lý Danh mục Nhà cung cấp (`/Supplier/Index`, `Create`, `Edit`, `ToggleStatus`) | **Toàn quyền** | **Toàn quyền** | Không | Không |
| Xem Hồ sơ Năng lực Nhà cung cấp (`/Supplier/Details/{id}`) | Xem | Xem | Xem | Xem |
| Quản lý Nhóm hàng & Tiêu chí (`/ProductGroup/*`, `/Criteria/*`) | **Toàn quyền** | **Toàn quyền** | Không | Không |
| Xem Danh sách & Chi tiết Đợt đánh giá (`/EvaluationBatch`) | Xem | Xem | Xem | Xem |
| Tạo, Sửa Draft, Nhân bản & Bắt đầu Đợt đánh giá | **Thực hiện** | **Thực hiện** | Không | Không |
| Hủy Đợt đánh giá (`Draft` / `Evaluating`) | **Thực hiện** | Không | Không | **Thực hiện** |
| Chấm điểm, Tải mẫu Excel & Import Ma trận (`/Evaluation/*`) | Xem & Lưu | Xem & Lưu | Xem & Lưu | Chỉ xem |
| Lập Ma trận, Chấm Chuyên gia & Tính Trọng số AHP (`/AHP/*`) | **Toàn quyền** | Không | Chuyên gia được gán | Không |
| Cấu hình Hội đồng & Tổng hợp AIJ Group AHP | **Toàn quyền** | Không | Không | Không |
| Chạy & Xem Không gian TOPSIS (`/TOPSIS/*`) | **Toàn quyền** | Không | **Toàn quyền** | Không |
| Xem Kết quả Quyết định & Phân tích Độ nhạy (`/DecisionResult`) | Xem | Xem | Xem | Xem |
| Phê duyệt / Từ chối / Yêu cầu Đánh giá lại | **Quyết định** | Không | Không | **Quyết định** |
| Mô phỏng Phân bổ Đơn hàng Đa nguồn (`POST /DecisionResult/AllocateOrder`) | **Thực hiện** | **Thực hiện** | **Thực hiện** | **Thực hiện** |
| Ghi nhận Đánh giá KPI Sau Hợp đồng (`POST .../RecordPostContractReview`) | **Thực hiện** | **Thực hiện** | Không | **Thực hiện** |
| AI Decision Brief (`POST /DecisionResult/GenerateAiBrief`) | **Thực hiện** | **Thực hiện** | **Thực hiện** | **Thực hiện** |
| AI Override Justification Draft (`POST /DecisionResult/GenerateOverrideDraft`) | **Thực hiện** | Không | Không | **Thực hiện** |
| AI RFQ Score Extractor (`POST /Evaluation/AiExtractRfq`) | **Thực hiện** | **Thực hiện** | **Thực hiện** | Không |
| AI AHP Priority Coach (`POST .../AHP/AiSuggest`) | **Thực hiện** | Không | **Thực hiện** | Không |
| Xuất & Tải Báo cáo (PDF / Excel) (`/Report/*`) | **Toàn quyền** | Không | Không | **Toàn quyền** |
| Xuất Nhật ký Kiểm toán CSV / Excel (`/AuditLog/ExportCsv`, `ExportExcel`) | **Toàn quyền** | Không | Không | Không |
| Thông báo Quy trình & Đổi Ngôn ngữ UI (`/Notifications/Pending`, `/Account/SetLanguage`) | **Mọi vai trò đăng nhập** | **Mọi vai trò đăng nhập** | **Mọi vai trò đăng nhập** | **Mọi vai trò đăng nhập** |
| REST API Tích hợp (`/api/v1/batches`, `scorecard`) | Cookie hoặc `X-Api-Key` | Cookie hoặc `X-Api-Key` | Cookie hoặc `X-Api-Key` | Cookie hoặc `X-Api-Key` |

---

## 5. Sơ đồ Cơ sở Dữ liệu (Database Schema)

Cơ sở dữ liệu gồm **26 bảng, 12 triggers, 2 views và 27 chỉ mục `IX_%`** được thiết kế chuẩn hóa, sử dụng collation tiếng Việt `Vietnamese_CI_AS`:

```mermaid
erDiagram
    Users ||--o{ AuditLogs : "logs"
    Users ||--o{ EvaluationBatches : "creates"
    Users ||--o{ Approvals : "approves"
    Users ||--o{ BatchRoundSnapshots : "records"
    Users ||--o{ AHPEvaluatorAssignments : "assigned_to"
    Users ||--o{ AHPEvaluatorComparisons : "judges"
    Users ||--o{ ContractAwardDeliveries : "confirms_delivery"
    Users ||--o{ PostContractReviews : "reviews_execution"
    
    ProductGroups ||--o{ SupplierGroups : "links"
    Suppliers ||--o{ SupplierGroups : "assigned_to"
    ProductGroups ||--o{ EvaluationBatches : "applies_to"
    
    EvaluationBatches ||--o{ BatchSuppliers : "includes"
    EvaluationBatches ||--o{ BatchCriteria : "includes"
    EvaluationBatches ||--o{ EvaluationScores : "contains"
    EvaluationBatches ||--o{ AHPPairwiseComparisons : "evaluates"
    EvaluationBatches ||--o{ AHPEvaluatorAssignments : "assigns_committee"
    EvaluationBatches ||--o{ AHPEvaluatorComparisons : "collects_expert_matrices"
    EvaluationBatches ||--o{ AHPResults : "yields"
    EvaluationBatches ||--o{ AHPCriteriaWeights : "stores"
    EvaluationBatches ||--o{ TOPSISResults : "ranks"
    EvaluationBatches ||--o{ TOPSISIdealSolutions : "determines"
    EvaluationBatches ||--o{ Approvals : "finalizes"
    EvaluationBatches ||--o{ Reports : "exports"
    EvaluationBatches ||--o{ BatchRoundSnapshots : "snapshots"
    EvaluationBatches ||--o{ ContractAwardDeliveries : "records_delivery"
    EvaluationBatches ||--o{ PostContractReviews : "tracks_post_contract"
    
    Approvals ||--o{ ContractAwardDeliveries : "authorizes"
    ContractAwardDeliveries ||--o{ PostContractReviews : "evidences"

    Suppliers ||--o{ EvaluationScores : "evaluated"
    Suppliers ||--o{ TOPSISResults : "ranked"
    Suppliers ||--o{ Approvals : "selected"
    Suppliers ||--o{ ContractAwardDeliveries : "delivers"
    Suppliers ||--o{ PostContractReviews : "post_contract_kpi"
    
    Criteria ||--o{ EvaluationScores : "scored_on"
    Criteria ||--o{ AHPPairwiseComparisons : "compared_in"
    Criteria ||--o{ AHPEvaluatorComparisons : "expert_compared_in"
    Criteria ||--o{ AHPCriteriaWeights : "weighted"
    Criteria ||--o{ TOPSISIdealSolutions : "bounded"
```

### Bảng hạ tầng tích hợp & sẵn sàng vận hành (bổ sung ở v1.9.1):
- `WebhookOutboxMessages`: hàng đợi Transactional Outbox bền vững theo từng sự kiện (`Pending`, `Processing`, `Delivered`, `DeadLetter`) với cặp khóa duy nhất `(EventId, TargetUrl)`.
- `IntegrationApiClients`: quản lý đối tác API `/api/v1/*` kèm `ApiKeyHash`, `AllowedScopes` và trạng thái `Active` / `Revoked`.
- `AuthLoginAttempts`: bộ đếm khóa đăng nhập sai nguyên tử đa máy theo `AttemptKey`.
- `DataProtectionKeys`: kho khóa XML DataProtection trên SQL Server khi bật `MultiInstance:Enabled=true`.

### Các Trigger Kiểm soát Toàn vẹn Nghiệp vụ (12 Triggers):
1. `TR_EvaluationScores_ValidateCriteria`: Đảm bảo tiêu chí chấm điểm thuộc `BatchCriteria` và chặn sửa đổi điểm khi đợt đánh giá đã `Completed` hoặc `Cancelled`.
2. `TR_EvaluationScores_ValidateSupplier`: Đảm bảo nhà cung cấp chấm điểm thuộc `BatchSuppliers` và chặn sửa đổi điểm khi đợt đánh giá đã `Completed` hoặc `Cancelled`.
3. `TR_AHPPairwiseComparisons_ValidateCriteria`: Đảm bảo hai tiêu chí so sánh cặp thuộc `BatchCriteria` và chặn chỉnh sửa ma trận khi đợt đã `Completed` hoặc `Cancelled`.
4. `TR_AHPCriteriaWeights_ValidateCriteria`: Đảm bảo trọng số AHP thuộc `BatchCriteria` và chặn thay đổi khi đợt đã `Completed` hoặc `Cancelled`.
5. `TR_TopsisIdealSolutions_ValidateCriteria`: Đảm bảo giá trị PIS/NIS thuộc `BatchCriteria` và chặn thay đổi khi đợt đã `Completed` hoặc `Cancelled`.
6. `TR_TopsisResults_ValidateSupplier`: Đảm bảo kết quả TOPSIS thuộc `BatchSuppliers` và chặn thay đổi khi đợt đã `Completed` hoặc `Cancelled`.
7. `TR_Approvals_ValidateSupplier`: Đảm bảo `SelectedSupplierID` (nếu có) thuộc `BatchSuppliers` và ngăn thêm/sửa quyết định khi đợt đã chốt (`IsFinal = 1`, `Completed`) hoặc `Cancelled`.
8. `TR_AHPEvaluatorComparisons_ValidateCriteria`: Đảm bảo hai tiêu chí trong ma trận chuyên gia (`AHPEvaluatorComparisons`) thuộc `BatchCriteria` và chặn chỉnh sửa khi đợt đánh giá đã `Completed` hoặc `Cancelled`.
9. `TR_PostContractReviews_ValidateCompletedBatch`: Đảm bảo đánh giá sau hợp đồng chỉ được tạo khi đợt đánh giá đã đạt trạng thái `Completed`, nhà cung cấp thuộc `BatchSuppliers` và có liên kết xác thực phù hợp với `ContractAwardDeliveries`.
10. `TR_AHPResults_ValidateBatchState`: Ngăn thêm/sửa `AHPResults` khi đợt đánh giá đã `Completed` hoặc `Cancelled`.
11. `TR_AHPEvaluatorAssignments_ValidateBatchState`: Ngăn thêm/sửa phân công hội đồng `AHPEvaluatorAssignments` khi đợt đánh giá đã `Completed` hoặc `Cancelled`.
12. `TR_ContractAwardDeliveries_ValidateCompletedBatch`: Chỉ cho phép xác nhận giao hợp đồng cho đợt `Completed` có phê duyệt cuối (`IsFinal = 1`, `Status = 'Approved'`) và nhà cung cấp thuộc đợt đó.
