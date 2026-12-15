# SupplierSelectionDSS - SQL Deployment Scripts

Bộ script chuẩn đồng bộ 100% với `database/01_schema.sql` (**26 bảng, 2 views, 12 triggers, 27 chỉ mục `IX_%`**), được kiểm chứng tự động qua `tools/verify/verify_schema_sync.py`.

## Thứ tự chạy
1. `00_Create_Database.sql` (dùng cho `Run_All.sql` dev/reset) hoặc tạo DB trong `Run_Production.sql` (cho Production mới, 0 tài khoản mẫu)
2. `01_Master_Data.sql`
3. `02_Evaluation_Data.sql`
4. `03_AHP.sql`
5. `04_TOPSIS.sql`
6. `05_Approval_Reports_AuditLogs.sql`
7. `06_Triggers.sql`
8. `07_Indexes.sql`
9. `08_Views.sql`
10. `09_Seed_Data.sql` (chỉ trong `Run_All.sql` dev, không chạy ở Production)
11. `10_Verify_Database.sql` (xác minh 26 bảng / 2 views / 12 triggers / 27 `IX_%`)

Có thể chạy toàn bộ dev/reset bằng `Run_All.sql` hoặc cài mới Production bằng `Run_Production.sql -v DatabaseName=<TargetDb>`.

## Lưu ý
- `00_Create_Database.sql` chứa logic dừng/xóa database `SupplierSelectionDSS` (yêu cầu `ConfirmRecreate=YES`). Không chạy `Run_All.sql` trên database Production đã có dữ liệu — hãy dùng `database/patches/` theo hướng dẫn trong `database/README.md`.
- Thư mục `SupplierSelectionDSS_SQL` bên ngoài Git là bản lưu trữ lịch sử (`17` bảng), không dùng cho cài mới hoặc nâng cấp.
