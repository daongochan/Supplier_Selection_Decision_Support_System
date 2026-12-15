using Microsoft.EntityFrameworkCore;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Infrastructure.Exports;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SupplierSelectionDSS.Constants;

namespace SupplierSelectionDSS.Services;

public class ReportService
{
    private readonly ApplicationDbContext _context;

    private readonly IWebHostEnvironment _environment;

    private readonly AuditLogService _auditLogService;

    private readonly IConfiguration _configuration;

    private readonly ILogger<ReportService> _logger;
    private readonly TOPSISService _topsisService;

    public ReportService(
        ApplicationDbContext context,
        IWebHostEnvironment environment,
        AuditLogService auditLogService,
        IConfiguration configuration,
        ILogger<ReportService> logger,
        TOPSISService topsisService)
    {
        _context = context;
        _environment = environment;
        _auditLogService = auditLogService;
        _configuration = configuration;
        _logger = logger;
        _topsisService = topsisService;
    }



    // =========================================================
    // GET REPORT WORKSPACE
    // =========================================================

    public async Task<ReportIndexViewModel?>
        GetWorkspaceAsync(
            int batchId)
    {
        var batch =
            await _context.EvaluationBatches
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x =>
                        x.BatchId ==
                        batchId);


        if (batch == null)
        {
            return null;
        }


        var reports =
            await _context.Reports
                .AsNoTracking()
                .Include(
                    x =>
                        x.GeneratedByNavigation)
                .Where(
                    x =>
                        x.BatchId ==
                        batchId)
                .OrderByDescending(
                    x =>
                        x.GeneratedAt)
                .Select(
                    x =>
                        new ReportHistoryItemViewModel
                        {
                            ReportId =
                                x.ReportId,

                            BatchId =
                                x.BatchId,

                            BatchCode =
                                batch.BatchCode,

                            ReportType =
                                x.ReportType,

                            GeneratedBy =
                                x.GeneratedBy,

                            GeneratedByName =
                                x.GeneratedByNavigation!
                                    .FullName,

                            GeneratedAt =
                                x.GeneratedAt,

                            FilePath =
                                x.FilePath
                        })
                .ToListAsync();


        var isCompleted =
            string.Equals(
                batch.Status,
                BatchStatus.Completed,
                StringComparison.OrdinalIgnoreCase);

        var hasValidApproval = false;
        var hasValidSnapshot = false;
        string? generationMessage = null;

        if (!isCompleted)
        {
            generationMessage = "Chỉ có thể tạo báo cáo khi Batch đã hoàn tất phê duyệt.";
        }
        else
        {
            var finalApproval = await _context.Approvals
                .AsNoTracking()
                .Where(a => a.BatchId == batchId && a.IsFinal && a.Status == ApprovalStatus.Approved)
                .OrderByDescending(a => a.ApprovalDate)
                .ThenByDescending(a => a.ApprovalId)
                .FirstOrDefaultAsync();

            var finalSnapRow = await _context.BatchRoundSnapshots
                .AsNoTracking()
                .Where(s => s.BatchId == batchId && s.SnapshotType == "FinalApproval")
                .OrderByDescending(s => s.CreatedAt)
                .ThenByDescending(s => s.SnapshotId)
                .FirstOrDefaultAsync();

            BatchSnapshotPayload? parsedSnap = null;
            if (finalSnapRow != null && !string.IsNullOrWhiteSpace(finalSnapRow.SnapshotData))
            {
                try
                {
                    parsedSnap = JsonSerializer.Deserialize<BatchSnapshotPayload>(finalSnapRow.SnapshotData, SnapshotJsonOptions);
                }
                catch
                {
                    parsedSnap = null;
                }
            }

            hasValidApproval = finalApproval != null;
            hasValidSnapshot = hasValidApproval &&
                               BatchWorkflowReadinessService.IsSnapshotPayloadComplete(parsedSnap, finalApproval);

            if (!hasValidApproval || !hasValidSnapshot)
            {
                generationMessage = !hasValidApproval
                    ? "Official report generation is blocked because this Completed batch has no final Approved decision record. Audit reconciliation is required."
                    : "Official report generation is blocked because the immutable FinalApproval snapshot is missing or corrupted. Audit reconciliation is required.";
            }
        }

        var canGenerate = isCompleted && hasValidApproval && hasValidSnapshot;
        var needsReconciliation = isCompleted && !canGenerate;

        return new ReportIndexViewModel
        {
            BatchId =
                batch.BatchId,

            BatchCode =
                batch.BatchCode,

            BatchName =
                batch.BatchName,

            BatchStatus =
                batch.Status,

            CanGenerate =
                canGenerate,

            NeedsReconciliation =
                needsReconciliation,

            GenerationMessage =
                generationMessage,

            Reports =
                reports
        };
    }


    // =========================================================
    // GENERATE PDF
    // =========================================================

    public async Task<GeneratedReportResult>
        GeneratePdfAsync(
            int batchId,
            int generatedBy)
    {
        var data =
            await LoadReportDataAsync(
                batchId);


        ValidateCanGenerate(
            data.Batch);


        var reportsDirectory =
            GetReportsDirectory();


        Directory.CreateDirectory(
            reportsDirectory);


        var fileName =
            BuildFileName(
                data.Batch,
                "pdf",
                "pdf");


        var filePath =
            Path.Combine(
                reportsDirectory,
                fileName);


        var existedBeforeWrite =
            File.Exists(
                filePath);


        QuestPdfReportExporter.ExportToFile(
            data,
            filePath);


        var generatedAt =
            DateTime.UtcNow;


        var report =
            new Report
            {
                BatchId =
                    batchId,

                ReportType =
                    ReportTypes.Pdf,

                GeneratedBy =
                    generatedBy,

                GeneratedAt =
                    generatedAt,

                FilePath =
                    BuildStoredFilePath(
                        reportsDirectory,
                        fileName)
            };


        try
        {
            _context.Reports.Add(
                report);


            await _context.SaveChangesAsync();
        }
        catch
        {
            CleanupOrphanReportFile(
                filePath,
                existedBeforeWrite);
            throw;
        }

        _logger.LogInformation(
            "Generated PDF report {ReportId} for Batch #{BatchId} at {FilePath}",
            report.ReportId,
            batchId,
            report.FilePath);


        // =====================================================
        // AUDIT LOG
        // =====================================================

        await WriteReportAuditAsync(
            report,
            data.Batch,
            generatedBy,
            fileName,
            generatedAt);


        return new GeneratedReportResult
        {
            ReportId =
                report.ReportId,

            ReportType =
                ReportTypes.Pdf,

            FileName =
                fileName,

            AbsolutePath =
                filePath
        };
    }


    // =========================================================
    // GENERATE EXCEL
    // =========================================================

    public async Task<GeneratedReportResult>
        GenerateExcelAsync(
            int batchId,
            int generatedBy)
    {
        var data =
            await LoadReportDataAsync(
                batchId);


        ValidateCanGenerate(
            data.Batch);


        var reportsDirectory =
            GetReportsDirectory();


        Directory.CreateDirectory(
            reportsDirectory);


        var fileName =
            BuildFileName(
                data.Batch,
                "excel",
                "xlsx");


        var filePath =
            Path.Combine(
                reportsDirectory,
                fileName);


        var existedBeforeWrite =
            File.Exists(
                filePath);


        ClosedXmlExcelReportExporter.ExportToFile(
            data,
            filePath);


        var generatedAt =
            DateTime.UtcNow;


        var report =
            new Report
            {
                BatchId =
                    batchId,

                ReportType =
                    ReportTypes.Excel,

                GeneratedBy =
                    generatedBy,

                GeneratedAt =
                    generatedAt,

                FilePath =
                    BuildStoredFilePath(
                        reportsDirectory,
                        fileName)
            };


        try
        {
            _context.Reports.Add(
                report);


            await _context.SaveChangesAsync();
        }
        catch
        {
            CleanupOrphanReportFile(
                filePath,
                existedBeforeWrite);
            throw;
        }

        _logger.LogInformation(
            "Generated Excel report {ReportId} for Batch #{BatchId} at {FilePath}",
            report.ReportId,
            batchId,
            report.FilePath);


        // =====================================================
        // AUDIT LOG
        // =====================================================

        await WriteReportAuditAsync(
            report,
            data.Batch,
            generatedBy,
            fileName,
            generatedAt);


        return new GeneratedReportResult
        {
            ReportId =
                report.ReportId,

            ReportType =
                ReportTypes.Excel,

            FileName =
                fileName,

            AbsolutePath =
                filePath
        };
    }


    // =========================================================
    // WRITE REPORT AUDIT
    // =========================================================

    private async Task WriteReportAuditAsync(
        Report report,
        EvaluationBatch batch,
        int generatedBy,
        string fileName,
        DateTime generatedAt)
    {
        try
        {
            var newValue =
                JsonSerializer.Serialize(
                    new
                    {
                        ReportId =
                            report.ReportId,

                        BatchId =
                            report.BatchId,

                        BatchCode =
                            batch.BatchCode,

                        BatchName =
                            batch.BatchName,

                        ReportType =
                            report.ReportType,

                        FileName =
                            fileName,

                        FilePath =
                            report.FilePath,

                        GeneratedBy =
                            generatedBy,

                        GeneratedAt =
                            generatedAt
                    });


            var actionType =
                string.Equals(
                    report.ReportType,
                    ReportTypes.Pdf,
                    StringComparison.OrdinalIgnoreCase)
                    ? "Generate PDF"
                    : "Generate Excel";


            var description =
                string.Equals(
                    report.ReportType,
                    ReportTypes.Pdf,
                    StringComparison.OrdinalIgnoreCase)
                    ? $"Tạo báo cáo PDF cho Batch {batch.BatchCode}."
                    : $"Tạo báo cáo Excel cho Batch {batch.BatchCode}.";


            await _auditLogService
                .LogAsync(
                    generatedBy,
                    actionType,
                    "Reports",
                    report.ReportId,
                    null,
                    newValue,
                    description);
        }
        catch
        {
            // =================================================
            // IMPORTANT
            // =================================================
            //
            // Báo cáo đã được tạo thành công.
            // Audit Log không được làm hỏng thao tác Generate.
            //
        }
    }


    // =========================================================
    // GET FILE
    // =========================================================

    public async Task<ReportDownloadResult?>
        GetDownloadAsync(
            int reportId)
    {
        var report =
            await _context.Reports
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x =>
                        x.ReportId ==
                        reportId);


        if (report == null)
        {
            return null;
        }


        if (
            string.IsNullOrWhiteSpace(
                report.FilePath))
        {
            return null;
        }


        var reportsDir = GetReportsDirectory();
        var defaultAppDataDir = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.Combine(_environment.ContentRootPath, "App_Data", "reports")));
        var legacyWwwrootDir = string.IsNullOrWhiteSpace(_environment.WebRootPath)
            ? null
            : Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(Path.Combine(_environment.WebRootPath, "reports")));

        var rawPath = report.FilePath.Replace('/', Path.DirectorySeparatorChar).Trim();

        var candidatePaths = new List<string>();
        if (Path.IsPathRooted(rawPath))
        {
            candidatePaths.Add(rawPath);
        }
        else if (rawPath.StartsWith("App_Data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(rawPath);
            candidatePaths.Add(Path.Combine(reportsDir, fileName));
            candidatePaths.Add(Path.Combine(_environment.ContentRootPath, rawPath));
        }
        else if (rawPath.StartsWith("reports" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            var fileName = Path.GetFileName(rawPath);
            candidatePaths.Add(Path.Combine(reportsDir, fileName));
            if (legacyWwwrootDir != null)
            {
                candidatePaths.Add(Path.Combine(_environment.WebRootPath, rawPath));
            }
        }
        else
        {
            candidatePaths.Add(Path.Combine(reportsDir, rawPath));
        }

        var allowedRoots = new List<string> { reportsDir, defaultAppDataDir };
        if (legacyWwwrootDir != null)
        {
            allowedRoots.Add(legacyWwwrootDir);
        }

        string? resolvedPath = null;
        var hasAllowedCandidate = false;
        foreach (var candidate in candidatePaths)
        {
            var canonical = Path.GetFullPath(candidate);
            var isInsideAllowed = allowedRoots.Any(root =>
                canonical.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

            if (!isInsideAllowed)
            {
                continue;
            }

            hasAllowedCandidate = true;
            if (File.Exists(canonical))
            {
                resolvedPath = canonical;
                break;
            }
        }

        if (!hasAllowedCandidate)
        {
            _logger.LogWarning("Phát hiện nguy cơ Path Traversal đối với ReportID {ReportId}: {FilePath}", reportId, report.FilePath);
            return null;
        }

        if (resolvedPath == null)
        {
            _logger.LogWarning("File báo cáo không tồn tại trên ổ đĩa cho ReportID {ReportId}: {FilePath}", reportId, report.FilePath);
            return null;
        }

        var canonicalPath = resolvedPath;

        var contentType =
            string.Equals(
                report.ReportType,
                ReportTypes.Pdf,
                StringComparison.OrdinalIgnoreCase)
                ? "application/pdf"
                : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        var downloadName =
            Path.GetFileName(
                canonicalPath);

        return new ReportDownloadResult
        {
            ReportType =
                report.ReportType,

            FilePath =
                canonicalPath,

            ContentType =
                contentType,

            DownloadName =
                downloadName
        };
    }


    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    // =========================================================
    // LOAD REPORT DATA
    // =========================================================

    private async Task<ReportData>
        LoadReportDataAsync(
            int batchId)
    {
        var batch =
            await _context.EvaluationBatches
                .AsNoTracking()
                .AsSplitQuery()
                .Include(
                    x =>
                        x.Group)
                .Include(
                    x =>
                        x.Suppliers)
                .Include(
                    x =>
                        x.Criteria)
                .FirstOrDefaultAsync(
                    x =>
                        x.BatchId ==
                        batchId);


        if (batch == null)
        {
            throw new InvalidOperationException(
                "Evaluation Batch không tồn tại.");
        }

        if (string.Equals(batch.Status, BatchStatus.Completed, StringComparison.OrdinalIgnoreCase))
        {
            var liveApproval = await _context.Approvals
                .AsNoTracking()
                .Include(x => x.ApprovedByNavigation)
                .Where(x => x.BatchId == batchId && x.IsFinal && x.Status == ApprovalStatus.Approved)
                .OrderByDescending(x => x.ApprovalDate)
                .ThenByDescending(x => x.ApprovalId)
                .FirstOrDefaultAsync();

            if (liveApproval == null)
            {
                throw new BusinessRuleException(
                    "Official report generation is blocked: this Completed batch has no final Approved decision record. Audit reconciliation is required.");
            }

            var finalSnapshotRow = await _context.BatchRoundSnapshots
                .AsNoTracking()
                .Include(x => x.CreatedByNavigation)
                .Where(x => x.BatchId == batchId && x.SnapshotType == "FinalApproval")
                .OrderByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.SnapshotId)
                .FirstOrDefaultAsync();

            if (finalSnapshotRow == null || string.IsNullOrWhiteSpace(finalSnapshotRow.SnapshotData))
            {
                throw new BusinessRuleException(
                    "Official report generation is blocked: immutable FinalApproval snapshot is missing. Live evaluation tables will not be substituted; audit reconciliation is required.");
            }

            BatchSnapshotPayload? snap = null;
            try
            {
                snap = JsonSerializer.Deserialize<BatchSnapshotPayload>(finalSnapshotRow.SnapshotData, SnapshotJsonOptions);
            }
            catch (JsonException ex)
            {
                throw new BusinessRuleException(
                    $"Official report generation is blocked: FinalApproval snapshot JSON is corrupted ({ex.Message}). Audit reconciliation is required.");
            }

            if (!BatchWorkflowReadinessService.IsSnapshotPayloadComplete(snap, liveApproval))
            {
                throw new BusinessRuleException(
                    "Official report generation is blocked: FinalApproval snapshot data is incomplete or inconsistent with the final approval record. Audit reconciliation is required.");
            }

            return await BuildReportDataFromSnapshotAsync(batch, finalSnapshotRow, snap!, liveApproval);
        }

        // =====================================================
        // EVALUATION SCORES
        // =====================================================

        var scores =
            await _context.EvaluationScores
                .AsNoTracking()
                .Include(
                    x =>
                        x.Supplier)
                .Include(
                    x =>
                        x.Criteria)
                .Where(
                    x =>
                        x.BatchId ==
                        batchId)
                .OrderBy(
                    x =>
                        x.Supplier.SupplierCode)
                .ThenBy(
                    x =>
                        x.Criteria.CriteriaCode)
                .ToListAsync();


        // =====================================================
        // AHP RESULT
        // =====================================================

        var ahpResult =
            await _context.Ahpresults
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    x =>
                        x.BatchId ==
                        batchId);


        var ahpWeights =
            await (
                from weight
                    in _context.AhpcriteriaWeights
                join criterion
                    in _context.Criteria
                        on weight.CriteriaId
                            equals criterion.CriteriaId
                where
                    weight.BatchId ==
                    batchId
                orderby
                    criterion.CriteriaCode
                select new ReportAHPWeight
                {
                    CriteriaCode =
                        criterion.CriteriaCode,

                    CriteriaName =
                        criterion.CriteriaName,

                    WeightValue =
                        weight.WeightValue
                })
                .AsNoTracking()
                .ToListAsync();


        // =====================================================
        // AHP PAIRWISE COMPARISONS
        // =====================================================

        var ahpComparisons =
            await _context.AhppairwiseComparisons
                .AsNoTracking()
                .Include(
                    x =>
                        x.CriteriaRow)
                .Include(
                    x =>
                        x.CriteriaCol)
                .Where(
                    x =>
                        x.BatchId ==
                        batchId)
                .OrderBy(
                    x =>
                        x.CriteriaRow.CriteriaCode)
                .ThenBy(
                    x =>
                        x.CriteriaCol.CriteriaCode)
                .ToListAsync();


        // =====================================================
        // TOPSIS IDEAL
        // =====================================================

        var ideals =
            await _context.TopsisIdealSolutions
                .AsNoTracking()
                .Include(
                    x =>
                        x.Criteria)
                .Where(
                    x =>
                        x.BatchId ==
                        batchId)
                .OrderBy(
                    x =>
                        x.Criteria.CriteriaCode)
                .ToListAsync();


        // =====================================================
        // TOPSIS RESULTS
        // =====================================================

        var topsis =
            await _context.TopsisResults
                .AsNoTracking()
                .Include(
                    x =>
                        x.Supplier)
                .Where(
                    x =>
                        x.BatchId ==
                        batchId)
                .OrderBy(
                    x =>
                        x.RankNo)
                .ToListAsync();


        // =====================================================
        // FINAL APPROVAL
        // =====================================================

        var approval =
            await _context.Approvals
                .AsNoTracking()
                .Include(
                    x =>
                        x.SelectedSupplier)
                .Include(
                    x =>
                        x.ApprovedByNavigation)
                .Where(
                    x =>
                        x.BatchId ==
                        batchId &&
                        x.IsFinal &&
                        x.Status ==
                            "Approved")
                .OrderByDescending(
                    x =>
                        x.ApprovalDate)
                .ThenByDescending(
                    x =>
                        x.ApprovalId)
                .FirstOrDefaultAsync();


        var reevalCount = await _context.BatchRoundSnapshots
            .AsNoTracking()
            .CountAsync(x => x.BatchId == batchId && x.SnapshotType == "Reevaluation");

        var reportData = new ReportData
        {
            Batch = batch,
            Scores = scores,
            AhpResult = ahpResult,
            AhpWeights = ahpWeights,
            AhpComparisons = ahpComparisons,
            Ideals = ideals,
            TopsisResults = topsis,
            Approval = approval,
            MethodVersion = BatchSnapshotPayload.CurrentMethodVersion,
            RoundNumber = reevalCount + 1,
            LogoImagePath = ResolveLogoImagePath()
        };

        var topsisWs = await _topsisService.GetWorkspaceAsync(batchId);
        if (topsisWs != null)
        {
            reportData.NormalizedMatrix = topsisWs.NormalizedMatrix;
            reportData.WeightedMatrix = topsisWs.WeightedMatrix;
            reportData.SensitivityAnalysis = topsisWs.SensitivityAnalysis;
        }

        reportData.ExecutiveBrief = AiCopilotService.BuildDeterministicDecisionBriefFromReportData(reportData);

        return reportData;
    }

    private Task<ReportData> BuildReportDataFromSnapshotAsync(
        EvaluationBatch liveBatch,
        BatchRoundSnapshot snapshotRow,
        BatchSnapshotPayload snap,
        Approval liveApproval)
    {
        var frozenSuppliers = snap.Suppliers
            .Select(s => new Supplier
            {
                SupplierId = s.SupplierId,
                SupplierCode = s.SupplierCode,
                SupplierName = s.SupplierName
            })
            .ToDictionary(s => s.SupplierId, s => s);

        var frozenCriteria = snap.Criteria
            .Select(c => new Criterion
            {
                CriteriaId = c.CriteriaId,
                CriteriaCode = c.CriteriaCode,
                CriteriaName = c.CriteriaName,
                CriteriaType = c.CriteriaType,
                Unit = c.Unit
            })
            .ToDictionary(c => c.CriteriaId, c => c);

        var frozenBatch = new EvaluationBatch
        {
            BatchId = liveBatch.BatchId,
            BatchCode = string.IsNullOrWhiteSpace(snap.BatchCode) ? liveBatch.BatchCode : snap.BatchCode,
            BatchName = string.IsNullOrWhiteSpace(snap.BatchName) ? liveBatch.BatchName : snap.BatchName,
            Status = liveBatch.Status,
            GroupId = liveBatch.GroupId,
            Group = (!string.IsNullOrWhiteSpace(snap.GroupCode) || !string.IsNullOrWhiteSpace(snap.GroupName))
                ? new ProductGroup
                {
                    GroupId = liveBatch.GroupId,
                    GroupCode = snap.GroupCode ?? liveBatch.Group?.GroupCode ?? string.Empty,
                    GroupName = snap.GroupName ?? liveBatch.Group?.GroupName ?? string.Empty
                }
                : liveBatch.Group,
            Suppliers = frozenSuppliers.Values.ToList(),
            Criteria = frozenCriteria.Values.ToList()
        };

        var scores = snap.EvaluationScores
            .Select(s =>
            {
                if (!frozenSuppliers.TryGetValue(s.SupplierId, out var sup))
                {
                    sup = new Supplier
                    {
                        SupplierId = s.SupplierId,
                        SupplierCode = s.SupplierCode ?? string.Empty,
                        SupplierName = s.SupplierName ?? string.Empty
                    };
                }

                if (!frozenCriteria.TryGetValue(s.CriteriaId, out var crit))
                {
                    crit = new Criterion
                    {
                        CriteriaId = s.CriteriaId,
                        CriteriaCode = s.CriteriaCode ?? string.Empty,
                        CriteriaName = s.CriteriaName ?? string.Empty
                    };
                }

                return new EvaluationScore
                {
                    BatchId = liveBatch.BatchId,
                    SupplierId = s.SupplierId,
                    Supplier = sup,
                    CriteriaId = s.CriteriaId,
                    Criteria = crit,
                    ScoreValue = s.ScoreValue
                };
            })
            .OrderBy(s => s.Supplier.SupplierCode)
            .ThenBy(s => s.Criteria.CriteriaCode)
            .ToList();

        var ahpResult = snap.AhpResult == null
            ? null
            : new Ahpresult
            {
                BatchId = liveBatch.BatchId,
                LambdaMax = snap.AhpResult.LambdaMax,
                Civalue = snap.AhpResult.Civalue,
                Rivalue = snap.AhpResult.Rivalue,
                Crvalue = snap.AhpResult.Crvalue,
                IsConsistent = snap.AhpResult.IsConsistent
            };

        var ahpWeights = snap.AhpWeights
            .Select(w =>
            {
                frozenCriteria.TryGetValue(w.CriteriaId, out var crit);
                return new ReportAHPWeight
                {
                    CriteriaCode = w.CriteriaCode ?? crit?.CriteriaCode ?? string.Empty,
                    CriteriaName = w.CriteriaName ?? crit?.CriteriaName ?? string.Empty,
                    WeightValue = w.WeightValue
                };
            })
            .OrderBy(w => w.CriteriaCode)
            .ToList();

        var ahpComparisons = snap.AhpComparisons
            .Select(c =>
            {
                frozenCriteria.TryGetValue(c.CriteriaRowId, out var rowCrit);
                frozenCriteria.TryGetValue(c.CriteriaColId, out var colCrit);
                return new AhppairwiseComparison
                {
                    BatchId = liveBatch.BatchId,
                    CriteriaRowId = c.CriteriaRowId,
                    CriteriaRow = rowCrit ?? new Criterion { CriteriaId = c.CriteriaRowId, CriteriaCode = c.CriteriaRowCode ?? string.Empty },
                    CriteriaColId = c.CriteriaColId,
                    CriteriaCol = colCrit ?? new Criterion { CriteriaId = c.CriteriaColId, CriteriaCode = c.CriteriaColCode ?? string.Empty },
                    ComparisonValue = c.ComparisonValue
                };
            })
            .OrderBy(c => c.CriteriaRow.CriteriaCode)
            .ThenBy(c => c.CriteriaCol.CriteriaCode)
            .ToList();

        var ideals = snap.TopsisIdeals
            .Select(i =>
            {
                if (!frozenCriteria.TryGetValue(i.CriteriaId, out var crit))
                {
                    crit = new Criterion
                    {
                        CriteriaId = i.CriteriaId,
                        CriteriaCode = i.CriteriaCode ?? string.Empty,
                        CriteriaName = i.CriteriaName ?? string.Empty,
                        CriteriaType = i.CriteriaType ?? string.Empty,
                        Unit = i.Unit
                    };
                }

                return new TopsisIdealSolution
                {
                    BatchId = liveBatch.BatchId,
                    CriteriaId = i.CriteriaId,
                    Criteria = crit,
                    Pisvalue = i.Pisvalue,
                    Nisvalue = i.Nisvalue
                };
            })
            .OrderBy(i => i.Criteria.CriteriaCode)
            .ToList();

        var topsisResults = snap.TopsisResults
            .Select(r =>
            {
                if (!frozenSuppliers.TryGetValue(r.SupplierId, out var sup))
                {
                    sup = new Supplier
                    {
                        SupplierId = r.SupplierId,
                        SupplierCode = r.SupplierCode ?? string.Empty,
                        SupplierName = r.SupplierName ?? string.Empty
                    };
                }

                return new TopsisResult
                {
                    BatchId = liveBatch.BatchId,
                    SupplierId = r.SupplierId,
                    Supplier = sup,
                    DistanceToPis = r.DistanceToPis,
                    DistanceToNis = r.DistanceToNis,
                    ClosenessCoefficient = r.ClosenessCoefficient,
                    RankNo = r.RankNo
                };
            })
            .OrderBy(r => r.RankNo)
            .ToList();

        Supplier? selectedSup = null;
        if (snap.SelectedSupplierId.HasValue)
        {
            if (!frozenSuppliers.TryGetValue(snap.SelectedSupplierId.Value, out selectedSup))
            {
                selectedSup = new Supplier
                {
                    SupplierId = snap.SelectedSupplierId.Value,
                    SupplierCode = snap.SelectedSupplierCode ?? string.Empty,
                    SupplierName = snap.SelectedSupplierName ?? string.Empty
                };
            }
        }

        var resolvedApproverId = snap.ApprovedBy ?? liveApproval.ApprovedBy;

        var approval = new Approval
        {
            ApprovalId = snap.ApprovalId ?? liveApproval.ApprovalId,
            BatchId = liveBatch.BatchId,
            SelectedSupplierId = snap.SelectedSupplierId ?? liveApproval.SelectedSupplierId,
            SelectedSupplier = selectedSup,
            ApprovedBy = resolvedApproverId,
            ApprovedByNavigation = new User
            {
                UserId = resolvedApproverId,
                Username = snap.ActorUsername ?? liveApproval.ApprovedByNavigation?.Username ?? string.Empty,
                FullName = snap.ActorName
                    ?? liveApproval.ApprovedByNavigation?.FullName
                    ?? snapshotRow.CreatedByNavigation?.FullName
                    ?? string.Empty
            },
            ApprovalDate = snap.DecidedAtUtc ?? snap.ApprovedAt ?? liveApproval.ApprovalDate,
            Notes = snap.Notes ?? liveApproval.Notes,
            Status = ApprovalStatus.Approved,
            IsFinal = true
        };

        var snapshotSha256 = Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes(snapshotRow.SnapshotData)));

        var frozenReport = new ReportData
        {
            Batch = frozenBatch,
            Scores = scores,
            AhpResult = ahpResult,
            AhpWeights = ahpWeights,
            AhpComparisons = ahpComparisons,
            Ideals = ideals,
            TopsisResults = topsisResults,
            Approval = approval,
            NormalizedMatrix = snap.NormalizedMatrix ?? new List<TOPSISMatrixRowViewModel>(),
            WeightedMatrix = snap.WeightedMatrix ?? new List<TOPSISMatrixRowViewModel>(),
            SensitivityAnalysis = snap.SensitivityAnalysis,
            MethodVersion = string.IsNullOrWhiteSpace(snap.MethodVersion)
                ? BatchSnapshotPayload.CurrentMethodVersion
                : snap.MethodVersion,
            SnapshotSha256 = snapshotSha256,
            RoundNumber = snap.RoundNumber > 0 ? snap.RoundNumber : 1,
            LogoImagePath = ResolveLogoImagePath()
        };
        frozenReport.ExecutiveBrief = AiCopilotService.BuildDeterministicDecisionBriefFromReportData(frozenReport);
        return Task.FromResult(frozenReport);
    }

    private string? ResolveLogoImagePath()
    {
        if (string.IsNullOrWhiteSpace(_environment.WebRootPath))
        {
            return null;
        }

        var candidate = Path.Combine(_environment.WebRootPath, "images", "app-logo.png");
        return File.Exists(candidate) ? candidate : null;
    }



    // =========================================================
    // VALIDATION
    // =========================================================

    private static void ValidateCanGenerate(
        EvaluationBatch batch)
    {
        if (
            !string.Equals(
                batch.Status,
                "Completed",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Chỉ có thể tạo báo cáo khi Batch đã ở trạng thái Completed.");
        }
    }


    // =========================================================
    // FILE PATH
    // =========================================================

    private string GetReportsDirectory()
    {
        var configuredPath = _configuration["Reports:Directory"];
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            configuredPath = _configuration["MultiInstance:SharedReportsDirectory"];
        }

        string dirPath;

        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            dirPath = Path.Combine(_environment.ContentRootPath, "App_Data", "reports");
        }
        else if (!Path.IsPathRooted(configuredPath))
        {
            dirPath = Path.Combine(_environment.ContentRootPath, configuredPath);
        }
        else
        {
            dirPath = configuredPath;
        }

        Directory.CreateDirectory(dirPath);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dirPath));
    }


    private static string BuildFileName(
        EvaluationBatch batch,
        string reportTypeTag,
        string extension)
    {
        var safeCode =
            string.Join(
                "_",
                batch.BatchCode
                    .Split(
                        Path.GetInvalidFileNameChars(),
                        StringSplitOptions.RemoveEmptyEntries));

        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        return $"{safeCode}_{reportTypeTag}_{DateTime.UtcNow:yyyyMMdd_HHmmssfff}_{uniqueSuffix}.{extension}";
    }


    private string BuildStoredFilePath(
        string reportsDirectory,
        string fileName)
    {
        var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(reportsDirectory));
        var defaultDir = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.Combine(_environment.ContentRootPath, "App_Data", "reports")));

        if (string.Equals(normalizedDir, defaultDir, StringComparison.OrdinalIgnoreCase))
        {
            return Path.Combine("App_Data", "reports", fileName).Replace('\\', '/');
        }

        return fileName;
    }

    private void CleanupOrphanReportFile(string filePath, bool existedBeforeWrite)
    {
        if (existedBeforeWrite)
        {
            return;
        }

        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clean up orphan report file {FilePath} after database error.", filePath);
        }
    }


}
