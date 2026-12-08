using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Constants;

namespace SupplierSelectionDSS.Services;

public class EvaluationService
{
    private readonly ApplicationDbContext _context;
    private readonly ILogger<EvaluationService> _logger;

    public EvaluationService(
        ApplicationDbContext context,
        ILogger<EvaluationService>? logger = null)
    {
        _context = context;
        _logger = logger ?? NullLogger<EvaluationService>.Instance;
    }


    // =========================================================
    // GET EVALUATION MATRIX
    // =========================================================

    public async Task<EvaluationViewModel?> GetEvaluationAsync(
        int batchId)
    {
        var batch = await _context.EvaluationBatches
            .AsNoTracking()
            .AsSplitQuery()
            .Include(x => x.Group)
            .Include(x => x.Suppliers)
            .Include(x => x.Criteria)
            .FirstOrDefaultAsync(
                x => x.BatchId == batchId);

        if (batch == null)
        {
            return null;
        }


        var scores = await _context.EvaluationScores
            .AsNoTracking()
            .Where(x => x.BatchId == batchId)
            .ToListAsync();

        var scoreLookup = scores.ToDictionary(
            x => (x.SupplierId, x.CriteriaId));


        var model = new EvaluationViewModel
        {
            BatchId = batch.BatchId,

            BatchCode = batch.BatchCode,

            BatchName = batch.BatchName,

            GroupCode = batch.Group.GroupCode,

            GroupName = batch.Group.GroupName,

            Status = batch.Status,

            RowVersion = BatchConcurrencyHelper.ToBase64(batch.RowVersion)
        };


        // =====================================================
        // CRITERIA COLUMNS
        // =====================================================

        model.Criteria = batch.Criteria
            .OrderBy(x => x.CriteriaCode)
            .Select(x =>
                new EvaluationCriteriaColumnViewModel
                {
                    CriteriaId = x.CriteriaId,

                    CriteriaCode = x.CriteriaCode,

                    CriteriaName = x.CriteriaName,

                    CriteriaType = x.CriteriaType,

                    Unit = x.Unit
                })
            .ToList();


        // =====================================================
        // SUPPLIER ROWS
        // =====================================================

        foreach (var supplier in batch.Suppliers
                     .OrderBy(x => x.SupplierCode))
        {
            var row =
                new EvaluationSupplierRowViewModel
                {
                    SupplierId =
                        supplier.SupplierId,

                    SupplierCode =
                        supplier.SupplierCode,

                    SupplierName =
                        supplier.SupplierName
                };


            foreach (var criterion in model.Criteria)
            {
                scoreLookup.TryGetValue(
                    (supplier.SupplierId, criterion.CriteriaId),
                    out var score);


                row.Scores[criterion.CriteriaId] =
                    new EvaluationCellViewModel
                    {
                        Score =
                            score?.ScoreValue,

                        EvaluationScoreId =
                            score?.ScoreId
                    };
            }


            model.Suppliers.Add(row);
        }

        // Compute soft outlier warnings per quantitative criterion column
        foreach (var crit in model.Criteria)
        {
            if (crit.IsRating)
            {
                continue;
            }

            var colValues = new List<(int SupplierId, string SupplierCode, decimal Score)>();
            foreach (var row in model.Suppliers)
            {
                if (row.Scores.TryGetValue(crit.CriteriaId, out var cell) && cell.Score.HasValue)
                {
                    colValues.Add((row.SupplierId, row.SupplierCode, cell.Score.Value));
                }
            }

            var colOutliers = DetectColumnOutliers(colValues, isRating: false);
            foreach (var o in colOutliers)
            {
                o.CriteriaId = crit.CriteriaId;
                o.CriteriaCode = crit.CriteriaCode;
                o.CriteriaName = crit.CriteriaName;
                model.OutlierWarnings.Add(o);
            }
        }

        return model;
    }


    // =========================================================
    // SAVE EVALUATION
    // =========================================================

    public async Task SaveAsync(
        EvaluationScoreInputViewModel model,
        int evaluatedBy)
    {
        var batch =
            await _context.EvaluationBatches
                .AsSplitQuery()
                .Include(x => x.Suppliers)
                .Include(x => x.Criteria)
                .FirstOrDefaultAsync(
                    x => x.BatchId == model.BatchId);


        if (batch == null)
        {
            throw new BusinessRuleException(
                "Evaluation batch không tồn tại.");
        }


        // Chỉ cho phép nhập điểm khi Batch đang ở trạng thái Evaluating.
        if (!string.Equals(
                batch.Status,
                BatchStatus.Evaluating.ToString(),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException(
                "Evaluation batch chưa ở trạng thái đánh giá hoặc đã khóa, không thể nhập dữ liệu.");
        }


        var supplierIds =
            batch.Suppliers
                .Select(x => x.SupplierId)
                .ToHashSet();


        var criteria =
            batch.Criteria
                .OrderBy(x => x.CriteriaCode)
                .ToList();


        var criteriaIds =
            criteria
                .Select(x => x.CriteriaId)
                .ToHashSet();

        if (model.Rows == null || model.Rows.Count == 0)
        {
            throw new BusinessRuleException(
                "Không có dữ liệu đánh giá để lưu.");
        }

        var duplicateSupplierIds = model.Rows
            .GroupBy(x => x.SupplierId)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicateSupplierIds.Count > 0)
        {
            throw new BusinessRuleException(
                "Dữ liệu đánh giá chứa Supplier bị trùng.");
        }

        // Tải toàn bộ score hiện tại một lần thay vì truy vấn DB cho từng ô.
        var existingScores = await _context.EvaluationScores
            .Where(x => x.BatchId == model.BatchId)
            .ToListAsync();

        var existingLookup = existingScores
            .ToDictionary(x => (x.SupplierId, x.CriteriaId));

        BatchConcurrencyHelper.VerifyExpectedRowVersion(batch, model.RowVersion);

        var anyScoreChanged = false;

        // =====================================================
        // VALIDATE + SAVE
        // =====================================================

        foreach (var row in model.Rows)
        {
            // -------------------------------------------------
            // Supplier phải thuộc Batch
            // -------------------------------------------------

            if (!supplierIds.Contains(row.SupplierId))
            {
                throw new BusinessRuleException(
                    "Supplier không thuộc Evaluation Batch.");
            }

            if (row.Scores != null)
            {
                foreach (var submittedCriteriaId in row.Scores.Keys)
                {
                    if (!criteriaIds.Contains(submittedCriteriaId))
                    {
                        throw new BusinessRuleException(
                            $"Tiêu chí ID {submittedCriteriaId} không thuộc Evaluation Batch.");
                    }
                }
            }

            if (row.ClearedCriteriaIds != null)
            {
                foreach (var clearedCriteriaId in row.ClearedCriteriaIds)
                {
                    if (!criteriaIds.Contains(clearedCriteriaId))
                    {
                        throw new BusinessRuleException(
                            $"Tiêu chí ID {clearedCriteriaId} không thuộc Evaluation Batch.");
                    }
                }
            }

            foreach (var criterion in criteria)
            {
                var criterionId =
                    criterion.CriteriaId;

                decimal? score = null;
                var hasScoreEntry =
                    row.Scores != null &&
                    row.Scores.TryGetValue(
                        criterionId,
                        out score);

                var isExplicitlyCleared =
                    (row.ClearedCriteriaIds != null && row.ClearedCriteriaIds.Contains(criterionId))
                    || (hasScoreEntry && !score.HasValue)
                    || (model.ReplaceAllSubmittedCells && (!hasScoreEntry || !score.HasValue));

                existingLookup.TryGetValue(
                    (row.SupplierId, criterionId),
                    out var existing);

                if (!hasScoreEntry || !score.HasValue)
                {
                    if (isExplicitlyCleared && existing != null)
                    {
                        _context.EvaluationScores
                            .Remove(existing);

                        existingLookup.Remove(
                            (row.SupplierId, criterionId));
                        anyScoreChanged = true;
                    }

                    continue;
                }

                // -------------------------------------------------
                // Validation theo loại Criteria
                // -------------------------------------------------

                ValidateScore(
                    criterion,
                    score.Value);

                // -------------------------------------------------
                // INSERT
                // -------------------------------------------------

                if (existing == null)
                {
                    var entity =
                        new EvaluationScore
                        {
                            BatchId =
                                model.BatchId,

                            SupplierId =
                                row.SupplierId,

                            CriteriaId =
                                criterionId,

                            ScoreValue =
                                score.Value,

                            EvaluatedBy =
                                evaluatedBy,

                            EvaluatedAt =
                                DateTime.UtcNow
                        };


                    _context.EvaluationScores
                        .Add(entity);

                    existingLookup[(row.SupplierId, criterionId)] = entity;
                    anyScoreChanged = true;
                }

                // -------------------------------------------------
                // UPDATE
                // -------------------------------------------------

                else if (existing.ScoreValue != score.Value)
                {
                    existing.ScoreValue =
                        score.Value;

                    existing.EvaluatedBy =
                        evaluatedBy;

                    existing.EvaluatedAt =
                        DateTime.UtcNow;

                    anyScoreChanged = true;
                }
            }
        }

        if (!anyScoreChanged)
        {
            return;
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                await BatchConcurrencyHelper.BumpAndVerifyBatchVersionAsync(
                    _context,
                    batch,
                    model.RowVersion);

                // -------------------------------------------------
                // Invalidate stale TOPSIS results & ideals (scores changed)
                // -------------------------------------------------
                var staleTopsisResults = await _context.TopsisResults
                    .Where(x => x.BatchId == model.BatchId)
                    .ToListAsync();
                if (staleTopsisResults.Count > 0)
                {
                    _context.TopsisResults.RemoveRange(staleTopsisResults);
                }

                var staleTopsisIdeals = await _context.TopsisIdealSolutions
                    .Where(x => x.BatchId == model.BatchId)
                    .ToListAsync();
                if (staleTopsisIdeals.Count > 0)
                {
                    _context.TopsisIdealSolutions.RemoveRange(staleTopsisIdeals);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                await transaction.RollbackAsync();
                _logger.LogWarning(ex, "Xung đột đồng thời khi lưu điểm đợt đánh giá {BatchId}.", model.BatchId);
                throw new BusinessRuleException(BatchConcurrencyHelper.ConcurrencyConflictMessage);
            }
            catch
            {
                await transaction.RollbackAsync();
                throw;
            }
        });

        _logger.LogInformation(
            "Lưu bảng điểm đánh giá cho đợt ID {BatchId} bởi User {UserId} thành công ({RowCount} nhà cung cấp).",
            model.BatchId,
            evaluatedBy,
            model.Rows?.Count ?? 0);
    }


    // =========================================================
    // SCORE VALIDATION
    // =========================================================

    private static void ValidateScore(
        Criterion criterion,
        decimal score)
    {
        var unit =
            criterion.Unit?.Trim();


        // -----------------------------------------------------
        // Rating Criteria
        // -----------------------------------------------------

        if (CriteriaUnits.IsRatingScale(unit))
        {
            if (score < 0m ||
                score > 10m)
            {
                throw new BusinessRuleException(
                    $"Tiêu chí '{criterion.CriteriaName}' " +
                    "sử dụng thang điểm 0–10.");
            }

            return;
        }


        // -----------------------------------------------------
        // Numeric Criteria
        // -----------------------------------------------------

        /*
         * Các tiêu chí như:
         * - VND
         * - Ngày
         * - %
         * - kg
         * - km
         *
         * đều lưu giá trị thực tế.
         *
         * Chưa đặt upper bound vì database hiện tại
         * chưa có MaxValue.
         */

        if (score < 0m)
        {
            throw new BusinessRuleException(
                $"Giá trị của tiêu chí '{criterion.CriteriaName}' " +
                "không được âm.");
        }
    }


    // =========================================================
    // CHECK COMPLETENESS
    // =========================================================

    public async Task<bool> HasCompleteScoresAsync(
        int batchId)
    {
        var batch =
            await _context.EvaluationBatches
                .AsNoTracking()
                .AsSplitQuery()
                .Include(x => x.Suppliers)
                .Include(x => x.Criteria)
                .FirstOrDefaultAsync(
                    x => x.BatchId == batchId);


        if (batch == null)
        {
            return false;
        }


        var supplierIds = batch.Suppliers
            .Select(x => x.SupplierId)
            .ToHashSet();

        var criteriaIds = batch.Criteria
            .Select(x => x.CriteriaId)
            .ToHashSet();

        if (supplierIds.Count == 0 || criteriaIds.Count == 0)
        {
            return false;
        }

        var scores = await _context.EvaluationScores
            .AsNoTracking()
            .Where(x => x.BatchId == batchId)
            .Select(x => new { x.SupplierId, x.CriteriaId })
            .ToListAsync();

        var validScores = scores
            .Where(x => supplierIds.Contains(x.SupplierId)
                     && criteriaIds.Contains(x.CriteriaId))
            .Select(x => (x.SupplierId, x.CriteriaId))
            .ToHashSet();

        return validScores.Count == supplierIds.Count * criteriaIds.Count;
    }

    // =========================================================
    // OUTLIER DETECTION & EXCEL / CSV TEMPLATE + IMPORT
    // =========================================================

    public static List<EvaluationOutlierWarning> DetectColumnOutliers(
        IReadOnlyList<(int SupplierId, string SupplierCode, decimal Score)> values,
        bool isRating)
    {
        var warnings = new List<EvaluationOutlierWarning>();
        if (isRating || values == null || values.Count < 3)
        {
            return warnings;
        }

        var positiveScores = values
            .Where(v => v.Score > 0m)
            .Select(v => v.Score)
            .OrderBy(s => s)
            .ToList();

        if (positiveScores.Count < 3)
        {
            return warnings;
        }

        var median = ComputeMedian(positiveScores);
        if (median <= 0m)
        {
            return warnings;
        }

        var absDevs = positiveScores
            .Select(s => Math.Abs(s - median))
            .OrderBy(d => d)
            .ToList();
        var mad = ComputeMedian(absDevs);

        foreach (var item in values)
        {
            if (item.Score == 0m)
            {
                warnings.Add(new EvaluationOutlierWarning
                {
                    SupplierId = item.SupplierId,
                    SupplierCode = item.SupplierCode,
                    Value = item.Score,
                    ColumnMedian = median,
                    Message = $"Zero entered while column median is {median:0.##} — verify if 0 is intentional."
                });
                continue;
            }

            var ratio = item.Score >= median
                ? item.Score / median
                : median / item.Score;

            if (ratio >= 5.0m)
            {
                var dir = item.Score >= median ? "higher" : "lower";
                warnings.Add(new EvaluationOutlierWarning
                {
                    SupplierId = item.SupplierId,
                    SupplierCode = item.SupplierCode,
                    Value = item.Score,
                    ColumnMedian = median,
                    Message = $"Value {item.Score:0.####} is {ratio:0.0}× {dir} than column median ({median:0.##}) — verify units or trailing zeros."
                });
                continue;
            }

            if (mad > 0m)
            {
                var modifiedZ = Math.Abs(0.6745 * (double)(item.Score - median) / (double)mad);
                if (modifiedZ > 3.5)
                {
                    warnings.Add(new EvaluationOutlierWarning
                    {
                        SupplierId = item.SupplierId,
                        SupplierCode = item.SupplierCode,
                        Value = item.Score,
                        ColumnMedian = median,
                        Message = $"Statistical outlier (Modified Z = {modifiedZ:0.1} vs median {median:0.##})."
                    });
                }
            }
        }

        return warnings;
    }

    public async Task<(byte[] Content, string FileName)> BuildExcelTemplateBytesAsync(int batchId)
    {
        var model = await GetEvaluationAsync(batchId)
            ?? throw new BusinessRuleException("Evaluation Batch does not exist.");

        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Evaluation Scores");

        ws.Cell(1, 1).Value = "Supplier Code";
        ws.Cell(1, 2).Value = "Supplier Name";
        for (var j = 0; j < model.Criteria.Count; j++)
        {
            ws.Cell(1, j + 3).Value = model.Criteria[j].CriteriaCode;
        }

        var headerRange = ws.Range(1, 1, 1, model.Criteria.Count + 2);
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F172A");
        headerRange.Style.Font.FontColor = XLColor.White;
        headerRange.Style.Font.Bold = true;

        for (var i = 0; i < model.Suppliers.Count; i++)
        {
            var sup = model.Suppliers[i];
            var r = i + 2;
            ws.Cell(r, 1).Value = sup.SupplierCode;
            ws.Cell(r, 2).Value = sup.SupplierName;

            for (var j = 0; j < model.Criteria.Count; j++)
            {
                var crit = model.Criteria[j];
                if (sup.Scores.TryGetValue(crit.CriteriaId, out var cell) && cell.Score.HasValue)
                {
                    ws.Cell(r, j + 3).Value = (double)cell.Score.Value;
                    ws.Cell(r, j + 3).Style.NumberFormat.Format = "0.####";
                }
            }
        }

        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents();

        var guide = wb.Worksheets.Add("Criteria Guide");
        guide.Cell(1, 1).Value = "Batch Code";
        guide.Cell(1, 2).Value = model.BatchCode;
        guide.Cell(2, 1).Value = "Batch Name";
        guide.Cell(2, 2).Value = model.BatchName;
        guide.Range(1, 1, 2, 1).Style.Font.Bold = true;

        guide.Cell(4, 1).Value = "Criteria Code";
        guide.Cell(4, 2).Value = "Criteria Name";
        guide.Cell(4, 3).Value = "Type";
        guide.Cell(4, 4).Value = "Unit";
        guide.Cell(4, 5).Value = "Valid Range / Rule";
        guide.Range(4, 1, 4, 5).Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        guide.Range(4, 1, 4, 5).Style.Font.FontColor = XLColor.White;
        guide.Range(4, 1, 4, 5).Style.Font.Bold = true;

        for (var j = 0; j < model.Criteria.Count; j++)
        {
            var crit = model.Criteria[j];
            var gr = j + 5;
            guide.Cell(gr, 1).Value = crit.CriteriaCode;
            guide.Cell(gr, 2).Value = crit.CriteriaName;
            guide.Cell(gr, 3).Value = crit.CriteriaType;
            guide.Cell(gr, 4).Value = crit.Unit ?? "—";
            guide.Cell(gr, 5).Value = crit.IsRating ? "Rating scale 0 to 10" : "Non-negative numeric value (>= 0)";
        }
        guide.Columns().AdjustToContents();

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return (ms.ToArray(), $"Evaluation_Template_{model.BatchCode}.xlsx");
    }

    public async Task<EvaluationImportPreviewResult> PreviewImportAsync(
        int batchId,
        Stream fileStream,
        string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileStream);

        var evalModel = await GetEvaluationAsync(batchId)
            ?? throw new BusinessRuleException("Evaluation Batch does not exist.");

        if (!string.Equals(evalModel.Status, BatchStatus.Evaluating.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessRuleException("Scores can only be imported when the batch is in Evaluating status.");
        }

        var ext = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
        if (ext != ".xlsx" && ext != ".csv" && ext != ".tsv")
        {
            throw new BusinessRuleException("Unsupported file format. Please upload an .xlsx, .csv, or .tsv file.");
        }

        var grid = ext == ".xlsx"
            ? ReadXlsxRows(fileStream)
            : ReadDelimitedRows(fileStream, ext == ".tsv" ? '\t' : null);

        var preview = new EvaluationImportPreviewResult
        {
            BatchId = batchId,
            BatchCode = evalModel.BatchCode,
            FileName = Path.GetFileName(fileName ?? string.Empty)
        };

        if (grid.Count < 2)
        {
            preview.GlobalErrors.Add("File must contain a header row and at least one supplier row.");
            preview.ErrorCount = 1;
            return preview;
        }

        var headers = grid[0];
        var criteriaByCode = evalModel.Criteria.ToDictionary(c => c.CriteriaCode.Trim(), c => c, StringComparer.OrdinalIgnoreCase);
        var suppliersByCode = evalModel.Suppliers.ToDictionary(s => s.SupplierCode.Trim(), s => s, StringComparer.OrdinalIgnoreCase);

        var supplierCodeCol = -1;
        var mappedCriteriaCols = new Dictionary<int, EvaluationCriteriaColumnViewModel>();

        for (var col = 0; col < headers.Count; col++)
        {
            var rawHeader = (headers[col] ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(rawHeader))
            {
                continue;
            }

            if (supplierCodeCol < 0 &&
                (rawHeader.Equals("Supplier Code", StringComparison.OrdinalIgnoreCase) ||
                 rawHeader.Equals("SupplierCode", StringComparison.OrdinalIgnoreCase) ||
                 rawHeader.Equals("Supplier", StringComparison.OrdinalIgnoreCase) ||
                 rawHeader.Equals("Code", StringComparison.OrdinalIgnoreCase)))
            {
                supplierCodeCol = col;
                continue;
            }

            var candidateCode = ExtractLeadingCode(rawHeader);
            if (criteriaByCode.TryGetValue(rawHeader, out var critExact))
            {
                mappedCriteriaCols[col] = critExact;
            }
            else if (!string.IsNullOrEmpty(candidateCode) && criteriaByCode.TryGetValue(candidateCode, out var critLead))
            {
                mappedCriteriaCols[col] = critLead;
            }
        }

        if (supplierCodeCol < 0)
        {
            supplierCodeCol = 0;
        }

        if (mappedCriteriaCols.Count == 0)
        {
            preview.GlobalErrors.Add("No header columns matched any criterion code in this batch (expected codes such as " +
                string.Join(", ", evalModel.Criteria.Select(c => c.CriteriaCode)) + ").");
            preview.ErrorCount = 1;
            return preview;
        }

        preview.MatchedCriteriaCount = mappedCriteriaCols.Values.Select(c => c.CriteriaId).Distinct().Count();
        var matchedSupplierIds = new HashSet<int>();
        var columnValues = new Dictionary<int, List<(int SupplierId, string SupplierCode, decimal Score)>>();

        for (var r = 1; r < grid.Count; r++)
        {
            var rowCells = grid[r];
            var supRaw = supplierCodeCol < rowCells.Count ? (rowCells[supplierCodeCol] ?? string.Empty).Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(supRaw))
            {
                continue;
            }

            var supKey = ExtractLeadingCode(supRaw);
            if (!suppliersByCode.TryGetValue(supRaw, out var supplierRow) &&
                !suppliersByCode.TryGetValue(supKey, out supplierRow))
            {
                preview.GlobalErrors.Add($"Row {r + 1}: Supplier '{supRaw}' does not belong to Batch {evalModel.BatchCode}.");
                preview.ErrorCount++;
                continue;
            }

            matchedSupplierIds.Add(supplierRow.SupplierId);

            foreach (var colMap in mappedCriteriaCols)
            {
                var colIdx = colMap.Key;
                var crit = colMap.Value;
                var rawText = colIdx < rowCells.Count ? (rowCells[colIdx] ?? string.Empty).Trim() : string.Empty;
                if (string.IsNullOrWhiteSpace(rawText))
                {
                    continue;
                }

                supplierRow.Scores.TryGetValue(crit.CriteriaId, out var existingCell);
                var existingVal = existingCell?.Score;

                var item = new EvaluationImportCellItem
                {
                    SupplierId = supplierRow.SupplierId,
                    SupplierCode = supplierRow.SupplierCode,
                    SupplierName = supplierRow.SupplierName,
                    CriteriaId = crit.CriteriaId,
                    CriteriaCode = crit.CriteriaCode,
                    CriteriaName = crit.CriteriaName,
                    RawText = rawText,
                    ExistingValue = existingVal
                };

                if (!TryParseScoreDecimal(rawText, out var parsedScore))
                {
                    item.IsValid = false;
                    item.ErrorMessage = $"'{rawText}' is not a valid number.";
                    preview.ErrorCount++;
                    preview.Cells.Add(item);
                    continue;
                }

                var ruleErr = ValidateScoreForImport(crit, parsedScore);
                if (ruleErr != null)
                {
                    item.IsValid = false;
                    item.ParsedValue = parsedScore;
                    item.ErrorMessage = ruleErr;
                    preview.ErrorCount++;
                    preview.Cells.Add(item);
                    continue;
                }

                item.IsValid = true;
                item.ParsedValue = parsedScore;
                item.IsChanged = !existingVal.HasValue || existingVal.Value != parsedScore;
                preview.ValidCellCount++;
                if (item.IsChanged)
                {
                    preview.ChangedCellCount++;
                }

                if (!columnValues.TryGetValue(crit.CriteriaId, out var list))
                {
                    list = new List<(int, string, decimal)>();
                    columnValues[crit.CriteriaId] = list;
                }
                list.Add((supplierRow.SupplierId, supplierRow.SupplierCode, parsedScore));
                preview.Cells.Add(item);
            }
        }

        preview.MatchedSupplierCount = matchedSupplierIds.Count;
        if (preview.MatchedSupplierCount == 0 && preview.GlobalErrors.Count == 0)
        {
            preview.GlobalErrors.Add("No matching supplier rows found in file.");
            preview.ErrorCount++;
        }

        // Outlier detection per criterion column across imported values
        foreach (var crit in evalModel.Criteria)
        {
            if (crit.IsRating || !columnValues.TryGetValue(crit.CriteriaId, out var colList))
            {
                continue;
            }

            var colOutliers = DetectColumnOutliers(colList, isRating: false);
            foreach (var o in colOutliers)
            {
                o.CriteriaId = crit.CriteriaId;
                o.CriteriaCode = crit.CriteriaCode;
                o.CriteriaName = crit.CriteriaName;
                preview.Warnings.Add(o);
            }
        }
        preview.WarningCount = preview.Warnings.Count;

        return preview;
    }

    public async Task<EvaluationImportPreviewResult> ImportAndSaveAsync(
        int batchId,
        Stream fileStream,
        string fileName,
        string? expectedRowVersion,
        int evaluatedBy)
    {
        var preview = await PreviewImportAsync(batchId, fileStream, fileName);

        if (preview.ErrorCount > 0 || preview.GlobalErrors.Count > 0)
        {
            var sampleError = preview.GlobalErrors.FirstOrDefault()
                ?? preview.Cells.FirstOrDefault(c => !c.IsValid)?.ErrorMessage
                ?? "Imported file contains invalid values.";
            throw new BusinessRuleException($"Import aborted ({preview.ErrorCount} error(s)): {sampleError}");
        }

        if (preview.ValidCellCount == 0)
        {
            throw new BusinessRuleException("Import file contains no numeric score values to apply.");
        }

        var rows = preview.Cells
            .Where(c => c.IsValid && c.ParsedValue.HasValue)
            .GroupBy(c => c.SupplierId)
            .Select(g => new EvaluationScoreInputRowViewModel
            {
                SupplierId = g.Key,
                Scores = g.ToDictionary(c => c.CriteriaId, c => (decimal?)c.ParsedValue!.Value)
            })
            .ToList();

        await SaveAsync(new EvaluationScoreInputViewModel
        {
            BatchId = batchId,
            RowVersion = expectedRowVersion,
            ReplaceAllSubmittedCells = false,
            Rows = rows
        }, evaluatedBy);

        return preview;
    }

    private static decimal ComputeMedian(IReadOnlyList<decimal> sortedValues)
    {
        var count = sortedValues.Count;
        if (count == 0) return 0m;
        if (count % 2 == 1) return sortedValues[count / 2];
        return (sortedValues[(count / 2) - 1] + sortedValues[count / 2]) / 2m;
    }

    private static string ExtractLeadingCode(string header)
    {
        var trimmed = header.Trim();
        var separators = new[] { " - ", " · ", " (", "\t" };
        var earliest = trimmed.Length;
        foreach (var sep in separators)
        {
            var idx = trimmed.IndexOf(sep, StringComparison.Ordinal);
            if (idx > 0 && idx < earliest)
            {
                earliest = idx;
            }
        }
        return trimmed[..earliest].Trim();
    }

    private static string? ValidateScoreForImport(EvaluationCriteriaColumnViewModel criterion, decimal score)
    {
        if (criterion.IsRating)
        {
            if (score < 0m || score > 10m)
            {
                return $"'{criterion.CriteriaCode}' uses 0–10 rating scale (received {score:0.####}).";
            }
            return null;
        }

        if (score < 0m)
        {
            return $"'{criterion.CriteriaCode}' value cannot be negative (received {score:0.####}).";
        }
        return null;
    }

    private static bool TryParseScoreDecimal(string rawText, out decimal value)
    {
        value = 0m;
        var clean = rawText.Trim();
        if (string.IsNullOrEmpty(clean)) return false;

        if (decimal.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            value = Math.Round(parsed, 4, MidpointRounding.AwayFromZero);
            return true;
        }

        return false;
    }

    private static List<List<string>> ReadXlsxRows(Stream stream)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        using var wb = new XLWorkbook(stream);
        var ws = wb.Worksheets.FirstOrDefault(w =>
            string.Equals(w.Name, "Evaluation Scores", StringComparison.OrdinalIgnoreCase))
            ?? wb.Worksheets.FirstOrDefault();

        if (ws == null)
        {
            return new List<List<string>>();
        }

        var usedRange = ws.RangeUsed();
        if (usedRange == null)
        {
            return new List<List<string>>();
        }

        var firstRow = usedRange.FirstRow().RowNumber();
        var lastRow = usedRange.LastRow().RowNumber();
        var colStart = usedRange.FirstColumn().ColumnNumber();
        var colEnd = usedRange.LastColumn().ColumnNumber();

        var rows = new List<List<string>>(lastRow - firstRow + 1);
        for (var r = firstRow; r <= lastRow; r++)
        {
            var row = new List<string>(colEnd - colStart + 1);
            for (var c = colStart; c <= colEnd; c++)
            {
                var cell = ws.Cell(r, c);
                if (cell.Value.IsNumber)
                {
                    row.Add(cell.GetDouble().ToString("0.########", CultureInfo.InvariantCulture));
                }
                else
                {
                    row.Add(cell.GetFormattedString(CultureInfo.InvariantCulture).Trim());
                }
            }
            rows.Add(row);
        }

        return rows;
    }

    private static List<List<string>> ReadDelimitedRows(Stream stream, char? forcedDelimiter)
    {
        if (stream.CanSeek)
        {
            stream.Position = 0;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var content = reader.ReadToEnd();
        var lines = content
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

        if (lines.Length == 0)
        {
            return new List<List<string>>();
        }

        var delimiter = forcedDelimiter ?? DetectCsvDelimiter(lines[0]);
        var rows = new List<List<string>>(lines.Length);
        foreach (var line in lines)
        {
            rows.Add(ParseCsvLine(line, delimiter));
        }
        return rows;
    }

    private static char DetectCsvDelimiter(string headerLine)
    {
        if (headerLine.Contains('\t')) return '\t';
        var commaCount = headerLine.Count(c => c == ',');
        var semiCount = headerLine.Count(c => c == ';');
        return semiCount > commaCount ? ';' : ',';
    }

    private static List<string> ParseCsvLine(string line, char delimiter)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"')
                    {
                        sb.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == delimiter)
            {
                fields.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else
            {
                sb.Append(ch);
            }
        }

        fields.Add(sb.ToString().Trim());
        return fields;
    }
}
