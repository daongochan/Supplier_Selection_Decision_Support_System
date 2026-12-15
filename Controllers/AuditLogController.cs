using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SupplierSelectionDSS.Services;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Web.Extensions;

namespace SupplierSelectionDSS.Controllers;

[Authorize(Roles = UserRole.Administrator)]
public class AuditLogController : Controller
{
    private readonly AuditLogService _auditLogService;


    public AuditLogController(
        AuditLogService auditLogService)
    {
        _auditLogService =
            auditLogService;
    }


    // =========================================================
    // INDEX
    // =========================================================

    [HttpGet]
    public async Task<IActionResult> Index(
        string? keyword,
        string actionType = "All",
        int? userId = null,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int page = 1,
        int pageSize = 15)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Max(pageSize, 1);

        var model =
            await _auditLogService
                .SearchAsync(
                    keyword,
                    actionType,
                    userId,
                    page,
                    pageSize,
                    fromDate,
                    toDate);

        var (total, today, users, critical) = await _auditLogService.GetKpiSummaryAsync();
        model.TotalLogs = total;
        model.TodayLogs = today;
        model.ActiveUsersCount = users;
        model.CriticalActionsCount = critical;

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCsv(
        string? keyword,
        string actionType = "All",
        int? userId = null,
        DateTime? fromDate = null,
        DateTime? toDate = null)
    {
        var logs = await _auditLogService.ExportLogsAsync(
            keyword,
            actionType,
            userId,
            fromDate,
            toDate);

        await _auditLogService.LogAsync(
            User.GetUserId(),
            AuditActions.ExportAuditLogs,
            "AuditLogs",
            null,
            null,
            null,
            $"Exported {logs.Count} audit log records to CSV (ActionType={actionType}, From={fromDate:yyyy-MM-dd}, To={toDate:yyyy-MM-dd}).");

        var bytes = AuditLogService.BuildCsvBytes(logs);
        var fileName = $"audit-logs-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv";
        return File(bytes, "text/csv; charset=utf-8", fileName);
    }

    [HttpGet]
    public async Task<IActionResult> ExportExcel(
        string? keyword,
        string actionType = "All",
        int? userId = null,
        DateTime? fromDate = null,
        DateTime? toDate = null)
    {
        var logs = await _auditLogService.ExportLogsAsync(
            keyword,
            actionType,
            userId,
            fromDate,
            toDate);

        await _auditLogService.LogAsync(
            User.GetUserId(),
            AuditActions.ExportAuditLogs,
            "AuditLogs",
            null,
            null,
            null,
            $"Exported {logs.Count} audit log records to Excel (ActionType={actionType}, From={fromDate:yyyy-MM-dd}, To={toDate:yyyy-MM-dd}).");

        var bytes = AuditLogService.BuildExcelBytes(logs);
        var fileName = $"audit-logs-{DateTime.UtcNow:yyyyMMdd-HHmmss}.xlsx";
        return File(
            bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            fileName);
    }
}
