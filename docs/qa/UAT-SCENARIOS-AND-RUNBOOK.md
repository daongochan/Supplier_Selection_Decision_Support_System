# UAT Scenarios, Operational Runbooks & Disaster Recovery Guide

- **Release / Branch:** `v1.9.1` · `main` (merged via PR #22 from `fix/decision-integrity-and-readiness`, baseline `v1.9.0` commit `e9e593e57b69826f1237227861bf0386e15ea565`)
- **Automated UAT Suite:** [BusinessUatScenarioSuiteTests.cs](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs) (**23/23 PASS**, `0 Skipped`, `0 Failed`)
- **Load Test Harness:** [run_load_test.py](../../tools/perf/run_load_test.py)
- **Full DR Drill Tool:** [test_dr_drill.py](../../tools/verify/test_dr_drill.py)

---

## 1. Danh mục 23 tình huống UAT tự động (Input, Kỳ vọng, Kết quả thực đo)

| ID | Vai trò chính | Đầu vào & Thao tác | Kỳ vọng nghiệp vụ | Kết quả quan sát | Tham chiếu kiểm thử |
|---|---|---|---|---|---|
| **UAT-01** | Cả 4 vai trò + Inactive | Đăng nhập 4 tài khoản Active (`Admin`, `Manager`, `PurchasingStaff`, `Expert`) qua `/Account/Login` và thử đăng nhập 1 tài khoản `Inactive` | 4 tài khoản hợp lệ vào `/Dashboard` HTTP `200`; tài khoản `Inactive` bị từ chối ở màn hình đăng nhập | **PASS** | [UAT01](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L247-L270) |
| **UAT-02** | Staff & Expert | `Staff` truy cập `/User`, POST `Approve`; `Expert` truy cập `/EvaluationBatch/Create` | Chặn RBAC chuyển hướng `/Account/AccessDenied` trên mọi điểm ngoài quyền | **PASS** | [UAT02](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L272-L297) |
| **UAT-03** | Purchasing Staff | Đợt mới có điểm nhưng chưa có AHP -> POST `/EvaluationBatch/{id}/TOPSIS/Calculate` | Chặn tính TOPSIS, 0 bản ghi `TopsisResults` được ghi xuống DB | **PASS** | [UAT03](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L299-L315) |
| **UAT-04** | Admin + 2 Experts | Hội đồng 2 chuyên gia, phiếu đối lập C01/C02, đổi tỷ trọng `9:1` sang `1:9` rồi tổng hợp AIJ & TOPSIS | Trọng số hội đồng đổi chiều theo AIJ (`Quality > Price`), cập nhật TOPSIS chính xác | **PASS** | [UAT04](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L317-L387) |
| **UAT-05** | Admin + Manager (`F01`) | Tổng hợp + TOPSIS xong -> lưu đổi tỷ trọng hội đồng `8:2 -> 2:8` không tính lại -> truy cập GET `/Result` và POST `/Approve` bằng `RowVersion` mới nhất | `GET /Result` chặn điều hướng (`302`); `POST /Approve` trực tiếp bị từ chối, đợt giữ nguyên `Evaluating`, không ghi `Approvals` | **PASS** | [UAT05](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L389-L448) |
| **UAT-06** | Expert / Admin (`F01`) | Đợt đã gán hội đồng Group AHP -> gọi tính Single AHP (`CalculateAsync`) | Ném `BusinessRuleException` chặn ghi đè hội đồng bằng luồng đơn | **PASS** | [UAT06](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L450-L467) |
| **UAT-07** | Purchasing Staff (`F01`) | Sửa điểm đánh giá của nhà cung cấp sau khi đã có AHP + TOPSIS | AHP giữ nguyên hợp lệ (`IsAhpReady=true`), TOPSIS tự động hết hiệu lực (`IsTopsisComplete=false`) | **PASS** | [UAT07](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L469-L491) |
| **UAT-08** | Expert | Ma trận AHP mâu thuẫn (`9, 9, 1/9`, CR > 0.10) -> cố tính TOPSIS | `IsConsistent=false`; TOPSIS ném `BusinessRuleException` cho đến khi CR <= 0.10 | **PASS** | [UAT08](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L493-L518) |
| **UAT-09** | Purchasing Staff / TOPSIS | Hai nhà cung cấp (`S2`, `S4`) điểm giống hệt nhau | Áp dụng Standard Competition Ranking: hạng `[1, 2, 2, 4]` | **PASS** | [UAT09](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L520-L530) |
| **UAT-10** | Manager | Phê duyệt ngoài hạng #1 (`S2`) với `notes="   "`, sau đó gửi lý do đầy đủ | Lần 1 bị chặn (`Evaluating`); lần 2 thành công (`Completed`), sinh `FinalApproval` snapshot | **PASS** | [UAT10](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L532-L563) |
| **UAT-11** | Manager + Admin (`F01`) | Hai phiên cùng đọc một `RowVersion`, phiên 1 chốt trước, phiên 2 gửi đè bằng token cũ | Phiên 2 bị từ chối với `BusinessRuleException`, chỉ 1 quyết định cuối tồn tại | **PASS** | [UAT11](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L565-L576) |
| **UAT-12** | Manager + Staff | Reject -> `RequestReevaluation` -> nhập điểm/AHP/TOPSIS vòng 2 -> Approve vòng 2 | Tạo đủ cả snapshot `Reevaluation` vòng 1 và `FinalApproval` vòng 2 | **PASS** | [UAT12](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L578-L629) |
| **UAT-13** | Manager (`F03`) | POST `/Result/AllocateOrder` cầu `100`, giá `100k`/`70k`, ngân sách `9.000.000`, bước `0.01` | HTTP `200`, `SolverStatus=Optimal`, `IsSimulationOnly=true`, tổng chi `8.999.800 <= 9.000.000` | **PASS** | [UAT13](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L631-L657) |
| **UAT-14** | Manager (`F03`) | POST `/AllocateOrder` với `SupplierId=999999`, ID trùng lặp, và cầu `100.5` ở chế độ nguyên | `400 BadRequest` cho ID ngoài đợt/trùng; `InvalidInput` cho cầu lẻ chế độ nguyên | **PASS** | [UAT14](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L659-L686) |
| **UAT-15** | Staff & Manager (`F02`) | Duyệt `S1` -> ghi KPI `40` cho `S2` khi chưa có xác nhận giao hợp đồng | Chặn với `BusinessRuleException`; `RiskScore` của `S2` giữ nguyên không đổi | **PASS** | [UAT15](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L688-L716) |
| **UAT-16** | Staff & Manager (`F02`) | Xác nhận dòng giao `S1`, thử lại cùng `ClientRequestId`, ghi tiếp kỳ `2026-Q2`, Manager duyệt split-award `S2` | Retry idempotent giữ đúng 1 bản ghi; kỳ mới hợp lệ; split-award bởi Manager được xác nhận | **PASS** | [UAT16](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L718-L785) |
| **UAT-17** | Manager (`F04`) | Xuất PDF & Excel ở thư mục tùy chỉnh rồi tải qua `/Report/Download/{id}` | Cả PDF và Excel tải về HTTP `200`, khớp 100% SHA-256 trên ổ đĩa | **PASS** | [UAT17](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L787-L814) |
| **UAT-18** | Manager (`F06`) | Đợt đã hoàn tất nhưng `SnapshotData` JSON bị hỏng | `CanGenerate=false`, `NeedsReconciliation=true`, chặn xuất PDF chính thức | **PASS** | [UAT18](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L816-L838) |
| **UAT-19** | Hệ thống / Ops (`F05`) | Gửi `X-Correlation-Id: uat19-corr-check` tới `/health/live` & gọi `/api/v1/health` | Phản hồi giữ đúng `X-Correlation-Id` và trả HTTP `200` khi DB sẵn sàng | **PASS** | [UAT19](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L840-L853) |
| **UAT-20** | Purchasing Staff | Chuyển ngôn ngữ `vi` -> kiểm tra parse thập phân dấu chấm -> chuyển lại `en` | Chuyển đổi ngôn ngữ lưu cookie an toàn, `8.75` parse đúng bất biến | **PASS** | [UAT20](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L855-L881) |
| **UAT-21** | Administrator | Nhật ký chứa công thức `=HYPERLINK(...)` -> `/AuditLog/ExportCsv` | Giá trị CSV được chèn dấu `'` đứng trước (`'=HYPERLINK`) chống Formula Injection | **PASS** | [UAT21](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L883-L896) |
| **UAT-22** | Manager | Tải HTML `/Result` & kiểm tra ngữ nghĩa bàn phím + CSP | Có `<main`, `<h1`, `tabindex="0"`, `role="region"`, không có `onclick="`, nonce CSP khớp thẻ `<script>` | **PASS** | [UAT22](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L898-L917) |
| **UAT-23** | Manager (`F01`) | POST `/Result/Approve` bỏ trống `rowVersion` | Bị từ chối và giữ nguyên đợt ở trạng thái `Evaluating` | **PASS** | [UAT23](../../SupplierSelectionDSS.Tests/Integration/BusinessUatScenarioSuiteTests.cs#L919-L942) |

---

## 2. Checklist nghiệm thu dành cho người dùng thật (CHƯA KÝ — Chờ chủ nghiệp vụ xác nhận)

> [!IMPORTANT]
> Bảng dưới đây dành cho nhân sự nghiệp vụ thật ký xác nhận trên môi trường UAT. Kỹ sư/hệ thống **không** tự đánh dấu hoàn thành thay cho người nghiệm thu.

- [ ] **Purchasing Staff (`staff01`):** Tạo đợt, gán NCC/tiêu chí, nhập điểm tay & import Excel, kiểm tra thông báo lỗi khi bỏ qua bước AHP/TOPSIS.
- [ ] **Evaluation Experts (`expert01`, `expert02`):** Đánh giá cặp tiêu chí (cả trường hợp `CR <= 0.10` và `CR > 0.10`), xem cảnh báo đồng thuận AIJ và chứng kiến việc sửa tỷ trọng hội đồng khóa phê duyệt cho đến khi tính lại.
- [ ] **Procurement Manager / Director (`mgr01`):** Xem xếp hạng hòa `1-2-2-4`, thử duyệt hạng #2 không lý do (bị chặn) và có lý do, thử mở lại Vòng 2 (`Reevaluation`), xác nhận dòng giao hợp đồng & split-award, chạy mô phỏng LP ngân sách `9.000.000` (bước `0.01` và nguyên chiếc).
- [ ] **IT Admin / DBA (`admin`):** Kiểm tra quản trị người dùng, vô hiệu hóa tài khoản đang có cookie, xuất nhật ký CSV/Excel có bộ lọc ngày, kiểm tra tải/xuất PDF & Excel ở thư mục cấu hình ngoài repo, chứng kiến `/health/ready` chuyển `503 -> 200` khi ngắt/nối SQL Server.
- [ ] **Ký xác nhận mở phạm vi hẹp (ký & ghi ngày):** Chủ quy trình mua hàng: `__________________` · Trưởng kỹ thuật/Vận hành: `__________________`

---

## 3. Quy trình Vận hành: Dừng ghi (Write-Freeze), Đối soát & Quay lui (Rollback)

### 3.1 Quy trình Dừng ghi (Write-Freeze) khi phát hiện sự cố quyết định/dữ liệu
1. **Kích hoạt tức thì:** Khi nghi ngờ có phê duyệt sai phiên bản, mất snapshot, sai lệch tổng phân bổ, hoặc KPI ngoài hợp đồng:
   - Ngắt quyền truy cập người dùng cuối ở reverse proxy/load balancer hoặc bật trang bảo trì (read-only), giữ nguyên DB đang chạy để thu giữ bằng chứng.
   - Ghi lại `X-Correlation-Id`, `BatchID`, `ApprovalID`, và thời điểm xảy ra sự cố từ log ứng dụng và bảng `AuditLogs`.
2. **Khoanh vùng dữ liệu:** Không xóa bản ghi `Approvals`, `AuditLogs`, `BatchRoundSnapshots`, hoặc `Reports`. Thực hiện sao lưu chụp nguyên trạng (`BACKUP DATABASE ... WITH CHECKSUM, COPY_ONLY`) trước mọi thao tác điều chỉnh.

### 3.2 Quy trình Đối soát Đợt Hoàn tất (`NeedsReconciliation`)
1. Liệt kê toàn bộ đợt ở trạng thái `Completed` nhưng không có `Approval (IsFinal = 1)` hoặc thiếu/hỏng `BatchRoundSnapshots (SnapshotType = 'FinalApproval')`.
2. Đối chiếu với chứng từ phê duyệt gốc ngoài hệ thống (biên bản ký duyệt/ERP) và lịch sử `AuditLogs`.
3. Chỉ sau khi chủ quy trình mua hàng phê duyệt bằng văn bản, sử dụng thủ tục khôi phục snapshot có kiểm soát (hoặc mở lại `Reevaluation` vòng mới nếu quyết định cần tính lại), ghi rõ người phê duyệt và lý do vào `AuditLogs`.

### 3.3 Quy trình Quay lui Ứng dụng (Application Rollback)
1. Luôn giữ tương thích tiến của schema: chỉ quay lui gói ứng dụng về phiên bản tương thích với schema DB hiện hành (`v1.9.1+` / schema 26 bảng).
2. **Không** phục hồi đè toàn bộ backup DB cũ lên DB đang hoạt động nếu đã phát sinh giao dịch hợp lệ mới. Phải phục hồi bản backup sang DB riêng biệt để trích xuất, đối chiếu từng `BatchID`, và đồng bộ có kiểm duyệt.

---

## 4. Kết quả Thử tải (`run_load_test.py`) & Quy trình Diễn tập Khôi phục (DR)

### 4.1 Kết quả chạy `smoke` trên Kestrel cô lập (với `SupplierSelectionDSS_Perf_Audit`)
- Điều kiện: 1 node Kestrel local (`Development` logging `Warning` để tránh nghẽn I/O stdout, cookies qua HTTP loopback), 6 VU đồng thời trong 12 giây kết nối `SupplierSelectionDSS_Perf_Audit` (`200` NCC, `40` đợt, `30.000` log), `AiCopilot:Provider=Offline`, `Webhooks:Enabled=false`.
- Kết quả nghiêm ngặt (`NoRedirectHandler` — chỉ đếm `HTTP 200` thật, từ chối mọi `302` chuyển hướng Login):
  - **Tổng request:** `387` (`health_ready`, `dashboard`, `batch_list`, `scores`, `ahp`, `topsis`, `decision_result`, `lp_simulate`, `reports`, `audit_log`).
  - **Lỗi 5xx / Network / Non-200:** **`0` (`0.000%`)**.
  - **p95 đo được cao nhất:** `audit_log` = `1015.0 ms` (p50 `389.1 ms`), `lp_simulate` = `764.5 ms` (p50 `323.3 ms`), `decision_result` = `411.5 ms` (p50 `310.9 ms`) — tất cả đạt dưới ngưỡng `< 2000 ms` trong kịch bản `smoke`.
- **Trạng thái bài tải tham khảo (`--profile reference`: 25 VU x 30 phút -> 50 VU x 10 phút):** **CHƯA NGHIỆM THU** (chỉ cung cấp công cụ trong `tools/perf/run_load_test.py` để chạy trên hạ tầng staging đủ tài nguyên).

### 4.2 Diễn tập Khôi phục Toàn phần (`test_dr_drill.py`) & Mục tiêu RPO/RTO Đề xuất
- Đã diễn tập cô lập hoàn toàn trên `(localdb)\DSSAudit20261215` + thư mục báo cáo + DataProtection key ring (xóa hoàn toàn DB nguồn và xóa thư mục báo cáo + khóa nguồn trước khi khôi phục sang đích mới):
  - SQL `BACKUP WITH CHECKSUM` -> `RESTORE VERIFYONLY` -> `RESTORE DATABASE` -> `DBCC CHECKDB`: **0 lỗi**, bảo toàn nguyên vẹn `BatchRoundSnapshots`.
  - Kho báo cáo PDF & Excel: **100% khớp SHA-256** trước và sau khôi phục.
  - DataProtection XML Key Ring: giải mã thành công dữ liệu đã mã hóa trước sự cố chỉ từ thư mục khóa vừa khôi phục ở tiến trình mới.
  - Thời gian đo trên mẫu nhỏ cô lập: **Backup `0.40s` | Restore + Verify `1.55s`**.
- **Ngưỡng mục tiêu đề xuất (cần chủ hệ thống xác nhận theo dung lượng thực tế):**
  - **RPO đề xuất <= 15 phút** (Full backup hằng ngày + Differential theo giờ + Transaction Log backup mỗi 10–15 phút trên Recovery Model `FULL`, đồng bộ kho báo cáo & DataProtection keys về vùng lưu trữ dự phòng cùng chu kỳ).
  - **RTO đề xuất <= 2 giờ** trên môi trường thật; cần đo lại định kỳ theo dung lượng DB và kho tệp thực tế khi vận hành.
