using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Constants;

namespace SupplierSelectionDSS.Services;

public class AuditLogService
{
    private readonly ApplicationDbContext _context;


    public static class Actions
    {
        public const string CreateUser = AuditActions.CreateUser;
        public const string UpdateUser = AuditActions.UpdateUser;
        public const string CreateBatch = AuditActions.CreateBatch;
        public const string UpdateBatch = AuditActions.UpdateBatch;
        public const string CloneBatch = AuditActions.CloneBatch;
        public const string StartBatch = AuditActions.StartBatch;
        public const string CancelBatch = AuditActions.CancelBatch;
        public const string SaveEvaluation = AuditActions.SaveEvaluation;
        public const string ImportEvaluation = AuditActions.ImportEvaluation;
        public const string SaveAHP = AuditActions.SaveAHP;
        public const string CalculateAHP = AuditActions.CalculateAHP;
        public const string ManageAHPCommittee = AuditActions.ManageAHPCommittee;
        public const string SaveExpertAHP = AuditActions.SaveExpertAHP;
        public const string SubmitExpertAHP = AuditActions.SubmitExpertAHP;
        public const string AggregateGroupAHP = AuditActions.AggregateGroupAHP;
        public const string CalculateTOPSIS = AuditActions.CalculateTOPSIS;
        public const string Approve = AuditActions.Approve;
        public const string Reject = AuditActions.Reject;
        public const string Reevaluate = AuditActions.Reevaluate;
        public const string GeneratePdf = AuditActions.GeneratePdf;
        public const string GenerateExcel = AuditActions.GenerateExcel;
        public const string DownloadPdf = AuditActions.DownloadPdf;
        public const string DownloadExcel = AuditActions.DownloadExcel;
        public const string GenerateAiDecisionBrief = AuditActions.GenerateAiDecisionBrief;
        public const string GenerateAiOverrideDraft = AuditActions.GenerateAiOverrideDraft;
        public const string ExtractAiRfqScores = AuditActions.ExtractAiRfqScores;
        public const string SuggestAiAhpMatrix = AuditActions.SuggestAiAhpMatrix;
        public const string SimulateOrderAllocation = AuditActions.SimulateOrderAllocation;
        public const string ConfirmContractDelivery = AuditActions.ConfirmContractDelivery;
        public const string RecordPostContractReview = AuditActions.RecordPostContractReview;
        public const string ExportAuditLogs = AuditActions.ExportAuditLogs;
    }

    private static readonly string[] SupportedActions = AuditActions.All;


    public AuditLogService(
        ApplicationDbContext context)
    {
        _context = context;
    }


    // =========================================================
    // WRITE LOG
    // =========================================================

    public async Task LogAsync(
        int? userId,
        string actionType,
        string? targetTable = null,
        int? targetId = null,
        string? oldValue = null,
        string? newValue = null,
        string? description = null)
    {
        if (string.IsNullOrWhiteSpace(actionType))
        {
            throw new ArgumentException(
                "ActionType không được để trống.",
                nameof(actionType));
        }


        var normalizedAction =
            actionType.Trim();


        var log =
            new AuditLog
            {
                UserId =
                    userId,

                ActionType =
                    normalizedAction,

                TargetTable =
                    NormalizeNullable(
                        targetTable),

                TargetId =
                    targetId,

                OldValue =
                    SanitizeSensitiveData(
                        NormalizeNullable(
                            oldValue)),

                NewValue =
                    SanitizeSensitiveData(
                        NormalizeNullable(
                            newValue)),

                ActionTime =
                    DateTime.UtcNow,

                Description =
                    NormalizeNullable(
                        description)
            };


        _context.AuditLogs.Add(
            log);


        await _context.SaveChangesAsync();
    }


    // =========================================================
    // SEARCH
    // =========================================================

    public async Task<AuditLogIndexViewModel>
        SearchAsync(
            string? keyword,
            string? actionType,
            int? userId,
            int pageNumber = 1,
            int pageSize = 15,
            DateTime? fromDate = null,
            DateTime? toDate = null)
    {
        pageNumber = Math.Max(pageNumber, 1);
        pageSize = Math.Clamp(pageSize, 1, 100);

        keyword = keyword?.Trim();
        actionType = string.IsNullOrWhiteSpace(actionType)
            ? "All"
            : actionType.Trim();

        var query = BuildFilteredQuery(keyword, actionType, userId, fromDate, toDate);

        var totalCount = await query.CountAsync();
        var totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
        if (totalPages > 0 && pageNumber > totalPages)
        {
            pageNumber = totalPages;
        }
        else if (totalPages == 0)
        {
            pageNumber = 1;
        }

        var skipLong = ((long)pageNumber - 1L) * pageSize;
        var skip = (int)Math.Clamp(skipLong, 0L, int.MaxValue);

        List<AuditLogListItemViewModel> logs;
        if (totalCount == 0)
        {
            logs = new List<AuditLogListItemViewModel>();
        }
        else
        {
            var pageIds = await query
                .OrderByDescending(x => x.ActionTime)
                .ThenByDescending(x => x.LogId)
                .Skip(skip)
                .Take(pageSize)
                .Select(x => x.LogId)
                .ToListAsync();

            if (pageIds.Count == 0)
            {
                logs = new List<AuditLogListItemViewModel>();
            }
            else
            {
                var rowsById = await ProjectToViewModels(
                    _context.AuditLogs
                        .AsNoTracking()
                        .Where(x => pageIds.Contains(x.LogId)))
                    .ToDictionaryAsync(x => x.LogId);

                logs = new List<AuditLogListItemViewModel>(pageIds.Count);
                foreach (var id in pageIds)
                {
                    if (rowsById.TryGetValue(id, out var row))
                    {
                        logs.Add(row);
                    }
                }
            }
        }

        SanitizeLogs(logs);

        var users =
            await _context.Users
                .AsNoTracking()
                .OrderBy(x => x.FullName)
                .ThenBy(x => x.Username)
                .Select(x => new AuditLogUserOptionViewModel
                {
                    UserId = x.UserId,
                    Username = x.Username,
                    FullName = x.FullName
                })
                .ToListAsync();

        return new AuditLogIndexViewModel
        {
            Keyword = keyword,
            ActionType = actionType,
            UserId = userId,
            FromDate = fromDate?.Date,
            ToDate = toDate?.Date,
            Logs = logs,
            Users = users,
            PageNumber = pageNumber,
            PageSize = pageSize,
            TotalCount = totalCount,
            TotalPages = totalPages
        };
    }

    public async Task<List<AuditLogListItemViewModel>> ExportLogsAsync(
        string? keyword,
        string? actionType,
        int? userId,
        DateTime? fromDate = null,
        DateTime? toDate = null,
        int maxRows = 5000)
    {
        maxRows = Math.Clamp(maxRows, 1, 10000);
        keyword = keyword?.Trim();
        actionType = string.IsNullOrWhiteSpace(actionType)
            ? "All"
            : actionType.Trim();

        var query = BuildFilteredQuery(keyword, actionType, userId, fromDate, toDate);
        var exportIds = await query
            .OrderByDescending(x => x.ActionTime)
            .ThenByDescending(x => x.LogId)
            .Take(maxRows)
            .Select(x => x.LogId)
            .ToListAsync();

        var logs = new List<AuditLogListItemViewModel>(exportIds.Count);
        const int chunkSize = 500;
        for (var offset = 0; offset < exportIds.Count; offset += chunkSize)
        {
            var chunk = exportIds.Skip(offset).Take(chunkSize).ToList();
            var rowsById = await ProjectToViewModels(
                _context.AuditLogs
                    .AsNoTracking()
                    .Where(x => chunk.Contains(x.LogId)))
                .ToDictionaryAsync(x => x.LogId);

            foreach (var id in chunk)
            {
                if (rowsById.TryGetValue(id, out var row))
                {
                    logs.Add(row);
                }
            }
        }

        SanitizeLogs(logs);
        return logs;
    }

    public static byte[] BuildCsvBytes(IReadOnlyList<AuditLogListItemViewModel> logs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("LogId,TimestampUtc,Username,FullName,ActionType,TargetTable,TargetId,Description,OldValue,NewValue");

        foreach (var log in logs)
        {
            var fields = new[]
            {
                log.LogId.ToString(CultureInfo.InvariantCulture),
                log.ActionTime.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                EscapeCsvField(log.Username),
                EscapeCsvField(log.FullName),
                EscapeCsvField(log.ActionType),
                EscapeCsvField(log.TargetTable),
                log.TargetId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                EscapeCsvField(log.Description),
                EscapeCsvField(log.OldValue),
                EscapeCsvField(log.NewValue)
            };
            sb.AppendLine(string.Join(",", fields));
        }

        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return utf8Bom.GetBytes(sb.ToString());
    }

    public static byte[] BuildExcelBytes(IReadOnlyList<AuditLogListItemViewModel> logs)
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Audit Logs");

        var headers = new[]
        {
            "Log ID",
            "Timestamp (UTC)",
            "Username",
            "Full Name",
            "Action Type",
            "Target Table",
            "Target ID",
            "Description",
            "Before (OldValue)",
            "After (NewValue)"
        };

        for (var col = 0; col < headers.Length; col++)
        {
            var cell = worksheet.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#EFF6FF");
        }

        for (var i = 0; i < logs.Count; i++)
        {
            var row = i + 2;
            var log = logs[i];
            worksheet.Cell(row, 1).Value = log.LogId;
            worksheet.Cell(row, 2).Value = log.ActionTime.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            worksheet.Cell(row, 3).Value = SanitizeSpreadsheetCell(log.Username);
            worksheet.Cell(row, 4).Value = SanitizeSpreadsheetCell(log.FullName);
            worksheet.Cell(row, 5).Value = SanitizeSpreadsheetCell(log.ActionType);
            worksheet.Cell(row, 6).Value = SanitizeSpreadsheetCell(log.TargetTable);
            worksheet.Cell(row, 7).Value = log.TargetId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            worksheet.Cell(row, 8).Value = SanitizeSpreadsheetCell(log.Description);
            worksheet.Cell(row, 9).Value = SanitizeSpreadsheetCell(log.OldValue);
            worksheet.Cell(row, 10).Value = SanitizeSpreadsheetCell(log.NewValue);
        }

        worksheet.Columns().AdjustToContents(1, 50);

        using var ms = new MemoryStream();
        workbook.SaveAs(ms);
        return ms.ToArray();
    }

    public static string SanitizeSpreadsheetCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var trimmed = value.TrimStart();
        if (value[0] is '\t' or '\r' ||
            (trimmed.Length > 0 && trimmed[0] is '=' or '+' or '-' or '@'))
        {
            return "'" + value;
        }

        return value;
    }

    private static string EscapeCsvField(string? value)
    {
        var safe = SanitizeSpreadsheetCell(value);
        if (safe.IndexOfAny([',', '"', '\r', '\n']) >= 0)
        {
            return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return safe;
    }

    private IQueryable<AuditLog> BuildFilteredQuery(
        string? keyword,
        string actionType,
        int? userId,
        DateTime? fromDate,
        DateTime? toDate)
    {
        var query =
            _context.AuditLogs
                .AsNoTracking()
                .AsQueryable();

        if (!string.IsNullOrWhiteSpace(keyword))
        {
            query = query.Where(x =>
                (x.Description != null && x.Description.Contains(keyword)) ||
                (x.TargetTable != null && x.TargetTable.Contains(keyword)) ||
                x.ActionType.Contains(keyword) ||
                (x.TargetId.HasValue && x.TargetId.Value.ToString().Contains(keyword)) ||
                (x.User != null && (x.User.Username.Contains(keyword) || x.User.FullName.Contains(keyword))));
        }

        if (actionType != "All" && SupportedActions.Contains(actionType))
        {
            query = query.Where(x => x.ActionType == actionType);
        }

        if (userId.HasValue && userId.Value > 0)
        {
            query = query.Where(x => x.UserId == userId.Value);
        }

        if (fromDate.HasValue)
        {
            var startUtc = DateTime.SpecifyKind(fromDate.Value.Date, DateTimeKind.Utc);
            query = query.Where(x => x.ActionTime >= startUtc);
        }

        if (toDate.HasValue)
        {
            var endExclusiveUtc = DateTime.SpecifyKind(toDate.Value.Date.AddDays(1), DateTimeKind.Utc);
            query = query.Where(x => x.ActionTime < endExclusiveUtc);
        }

        return query;
    }

    private static IQueryable<AuditLogListItemViewModel> ProjectToViewModels(IQueryable<AuditLog> query)
        => query.Select(x => new AuditLogListItemViewModel
        {
            LogId = x.LogId,
            UserId = x.UserId,
            Username = x.User != null ? x.User.Username : "System",
            FullName = x.User != null ? x.User.FullName : "System",
            ActionType = x.ActionType,
            TargetTable = x.TargetTable,
            TargetId = x.TargetId,
            OldValue = x.OldValue,
            NewValue = x.NewValue,
            ActionTime = x.ActionTime,
            Description = x.Description
        });

    private static void SanitizeLogs(List<AuditLogListItemViewModel> logs)
    {
        foreach (var item in logs)
        {
            item.OldValue = SanitizeSensitiveData(item.OldValue);
            item.NewValue = SanitizeSensitiveData(item.NewValue);
        }
    }


    // =========================================================
    // KPI SUMMARY
    // =========================================================

    public async Task<(int TotalLogs, int TodayLogs, int ActiveUsers, int CriticalActions)> GetKpiSummaryAsync()
    {
        var todayUtc = DateTime.UtcNow.Date;
        var total = await _context.AuditLogs.CountAsync();
        var today = await _context.AuditLogs.CountAsync(x => x.ActionTime >= todayUtc);
        var activeUsers = await _context.AuditLogs
            .Where(x => x.UserId.HasValue)
            .Select(x => x.UserId)
            .Distinct()
            .CountAsync();

        var criticalActions = await _context.AuditLogs.CountAsync(x =>
            x.ActionType == AuditActions.Approve ||
            x.ActionType == AuditActions.Reject ||
            x.ActionType == AuditActions.CancelBatch ||
            x.ActionType == AuditActions.CalculateTOPSIS ||
            x.ActionType == AuditActions.CalculateAHP);

        return (total, today, activeUsers, criticalActions);
    }


    // =========================================================
    // SUPPORT
    // =========================================================

    private static readonly Regex SensitiveJsonRegex = new(
        @"""(?<key>(?i:password|passwordhash|token|secret|jwt|apikey))""\s*:\s*""[^""]*""",
        RegexOptions.Compiled);

    public static string? SanitizeSensitiveData(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        return SensitiveJsonRegex.Replace(value, @"""${key}"": ""********""");
    }

    private static string? NormalizeNullable(
        string? value)
    {
        var normalized =
            value?.Trim();


        return string.IsNullOrWhiteSpace(
            normalized)
                ? null
                : normalized;
    }
}
