using System.Globalization;
using ClosedXML.Excel;
using SupplierSelectionDSS.Services;

namespace SupplierSelectionDSS.Infrastructure.Exports;

public static class ClosedXmlExcelReportExporter
{
    private static readonly XLColor NavyHeaderBg = XLColor.FromHtml("#0F172A");
    private static readonly XLColor NavySubHeaderBg = XLColor.FromHtml("#1E3A5F");
    private static readonly XLColor ZebraBg = XLColor.FromHtml("#F8FAFC");
    private static readonly XLColor BorderColor = XLColor.FromHtml("#CBD5E1");
    private static readonly XLColor SageFill = XLColor.FromHtml("#DCFCE7");
    private static readonly XLColor SageText = XLColor.FromHtml("#15803D");
    private static readonly XLColor DangerFill = XLColor.FromHtml("#FEE2E2");
    private static readonly XLColor DangerText = XLColor.FromHtml("#B91C1C");

    public static void ExportToFile(ReportData data, string filePath)
    {
        using var workbook = new XLWorkbook();
        BuildExcelWorkbook(workbook, data);
        workbook.RecalculateAllFormulas();
        workbook.SaveAs(filePath, new SaveOptions { EvaluateFormulasBeforeSaving = true });
    }

    private static void BuildExcelWorkbook(
        XLWorkbook workbook,
        ReportData data)
    {
        var orderedCriteria = data.Batch.Criteria
            .OrderBy(x => x.CriteriaCode)
            .ToList();
        var orderedSuppliers = data.Batch.Suppliers
            .OrderBy(x => x.SupplierCode)
            .ToList();

        var scoreMap = data.Scores
            .ToDictionary(x => (x.SupplierId, x.CriteriaId), x => x.ScoreValue);

        var weightByCode = data.AhpWeights
            .ToDictionary(w => w.CriteriaCode, w => w, StringComparer.OrdinalIgnoreCase);

        var hasAllScores = orderedSuppliers.Count >= 2
            && orderedCriteria.Count >= 2
            && orderedSuppliers.All(s => orderedCriteria.All(c => scoreMap.ContainsKey((s.SupplierId, c.CriteriaId))));

        var hasAllWeights = orderedCriteria.Count >= 2
            && orderedCriteria.All(c => weightByCode.ContainsKey(c.CriteriaCode));

        var canUseLiveFormulas = hasAllScores && hasAllWeights;

        BuildExcelSummarySheet(workbook, data);
        BuildExcelEvaluationSheet(workbook, orderedSuppliers, orderedCriteria, scoreMap);
        BuildExcelAHPResultsSheet(workbook, data, orderedCriteria, weightByCode, canUseLiveFormulas);
        BuildExcelTOPSISSheet(workbook, data, orderedSuppliers, orderedCriteria, canUseLiveFormulas);
        BuildExcelNormalizedSheet(workbook, data, orderedSuppliers, orderedCriteria, canUseLiveFormulas);
        BuildExcelWeightedSheet(workbook, data, orderedSuppliers, orderedCriteria, canUseLiveFormulas);
        BuildExcelSensitivitySheet(workbook, data);
    }

    private static void BuildExcelSummarySheet(
        XLWorkbook workbook,
        ReportData data)
    {
        var ws = workbook.Worksheets.Add("Summary");

        ws.Cell(1, 1).Value = "SUPPLIER SELECTION DSS";
        ws.Cell(2, 1).Value = "Final Evaluation Report";
        ws.Range(1, 1, 1, 2).Style.Font.Bold = true;
        ws.Range(1, 1, 1, 2).Style.Font.FontSize = 14;
        ws.Range(1, 1, 1, 2).Style.Font.FontColor = NavyHeaderBg;
        ws.Cell(2, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Style.Font.FontColor = NavySubHeaderBg;

        var rows = new (string Label, XLCellValue Value)[]
        {
            ("Batch Code", data.Batch.BatchCode),
            ("Batch Name", data.Batch.BatchName),
            ("Product Group", data.Batch.Group != null ? $"{data.Batch.Group.GroupCode} - {data.Batch.Group.GroupName}" : "—"),
            ("Status", data.Batch.Status),
            ("Round Number", data.RoundNumber),
            ("Suppliers", data.Batch.Suppliers.Count),
            ("Criteria", data.Batch.Criteria.Count),
            ("Method Version", data.MethodVersion),
            ("Snapshot SHA-256", string.IsNullOrWhiteSpace(data.SnapshotSha256) ? "—" : data.SnapshotSha256),
            ("Final Supplier", data.Approval?.SelectedSupplier != null ? data.Approval.SelectedSupplier.SupplierCode : "—"),
            ("Final Supplier Name", data.Approval?.SelectedSupplier != null ? data.Approval.SelectedSupplier.SupplierName : "—"),
            ("Approval Status", data.Approval?.Status ?? "—"),
            ("Approved By", data.Approval?.ApprovedByNavigation?.FullName ?? "—"),
            ("Approval Date", data.Approval != null ? data.Approval.ApprovalDate.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "—"),
            ("Approval Notes", string.IsNullOrWhiteSpace(data.Approval?.Notes) ? "—" : data.Approval!.Notes!)
        };

        for (var i = 0; i < rows.Length; i++)
        {
            var r = i + 4;
            ws.Cell(r, 1).Value = rows[i].Label;
            ws.Cell(r, 2).Value = rows[i].Value;
            ws.Cell(r, 1).Style.Font.Bold = true;
            ws.Cell(r, 1).Style.Fill.BackgroundColor = ZebraBg;
            ApplyCellBorders(ws.Range(r, 1, r, 2));
        }

        AdjustAndClampColumns(ws, 18, 68);
    }

    private static void BuildExcelEvaluationSheet(
        XLWorkbook workbook,
        IReadOnlyList<Data.Entities.Supplier> suppliers,
        IReadOnlyList<Data.Entities.Criterion> criteria,
        Dictionary<(int SupplierId, int CriteriaId), decimal> scoreMap)
    {
        var ws = workbook.Worksheets.Add("Evaluation");
        ws.Cell(1, 1).Value = "Supplier";

        for (var j = 0; j < criteria.Count; j++)
        {
            ws.Cell(1, j + 2).Value = criteria[j].CriteriaCode;
        }

        for (var i = 0; i < suppliers.Count; i++)
        {
            var row = i + 2;
            ws.Cell(row, 1).Value = $"{suppliers[i].SupplierCode} - {suppliers[i].SupplierName}";

            for (var j = 0; j < criteria.Count; j++)
            {
                if (scoreMap.TryGetValue((suppliers[i].SupplierId, criteria[j].CriteriaId), out var score))
                {
                    ws.Cell(row, j + 2).Value = (double)score;
                    ws.Cell(row, j + 2).Style.NumberFormat.Format = "0.####";
                }
            }

            if (i % 2 == 1)
            {
                ws.Range(row, 1, row, criteria.Count + 1).Style.Fill.BackgroundColor = ZebraBg;
            }
            ApplyCellBorders(ws.Range(row, 1, row, criteria.Count + 1));
        }

        StyleHeaderRow(ws, 1, 1, criteria.Count + 1, NavyHeaderBg);
        ws.SheetView.FreezeRows(1);
        AdjustAndClampColumns(ws);
    }

    private static void BuildExcelAHPResultsSheet(
        XLWorkbook workbook,
        ReportData data,
        IReadOnlyList<Data.Entities.Criterion> orderedCriteria,
        Dictionary<string, ReportAHPWeight> weightByCode,
        bool canUseLiveFormulas)
    {
        var ws = workbook.Worksheets.Add("AHP");

        ws.Cell(1, 1).Value = "AHP CONSISTENCY";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontColor = NavyHeaderBg;

        ws.Cell(3, 1).Value = "Lambda Max";
        ws.Cell(3, 2).Value = data.AhpResult?.LambdaMax;
        ws.Cell(3, 2).Style.NumberFormat.Format = "0.000000";

        ws.Cell(4, 1).Value = "CI";
        ws.Cell(4, 2).Value = data.AhpResult?.Civalue;
        ws.Cell(4, 2).Style.NumberFormat.Format = "0.000000";

        ws.Cell(5, 1).Value = "RI";
        ws.Cell(5, 2).Value = data.AhpResult?.Rivalue;
        ws.Cell(5, 2).Style.NumberFormat.Format = "0.000000";

        ws.Cell(6, 1).Value = "CR";
        ws.Cell(6, 2).Value = data.AhpResult?.Crvalue;
        ws.Cell(6, 2).Style.NumberFormat.Format = "0.000000";

        ws.Cell(7, 1).Value = "Consistent";
        ws.Cell(7, 2).Value = data.AhpResult?.IsConsistent == true ? "Yes" : "No";
        ws.Range(3, 1, 7, 1).Style.Font.Bold = true;
        ApplyCellBorders(ws.Range(3, 1, 7, 2));

        ws.Cell(9, 1).Value = "Criteria";
        ws.Cell(9, 2).Value = "Weight";
        ws.Cell(9, 3).Value = "Share (%)";
        StyleHeaderRow(ws, 9, 1, 3, NavyHeaderBg);

        var weightsToWrite = canUseLiveFormulas
            ? orderedCriteria.Select(c => weightByCode[c.CriteriaCode]).ToList()
            : data.AhpWeights.OrderBy(w => w.CriteriaCode).ToList();

        var row = 10;
        for (var idx = 0; idx < weightsToWrite.Count; idx++)
        {
            var weight = weightsToWrite[idx];
            ws.Cell(row, 1).Value = $"{weight.CriteriaCode} - {weight.CriteriaName}";
            ws.Cell(row, 2).Value = (double)weight.WeightValue;
            ws.Cell(row, 2).Style.NumberFormat.Format = "0.000000";
            ws.Cell(row, 3).FormulaA1 = $"=B{row}";
            ws.Cell(row, 3).Style.NumberFormat.Format = "0.00%";
            if (idx % 2 == 1)
            {
                ws.Range(row, 1, row, 3).Style.Fill.BackgroundColor = ZebraBg;
            }
            ApplyCellBorders(ws.Range(row, 1, row, 3));
            row++;
        }

        if (weightsToWrite.Count > 0)
        {
            var lastWeightRow = row - 1;
            ws.Cell(row, 1).Value = "Total";
            ws.Cell(row, 2).FormulaA1 = $"=SUM(B10:B{lastWeightRow})";
            ws.Cell(row, 2).Style.NumberFormat.Format = "0.000000";
            ws.Cell(row, 3).FormulaA1 = $"=SUM(C10:C{lastWeightRow})";
            ws.Cell(row, 3).Style.NumberFormat.Format = "0.00%";
            ws.Range(row, 1, row, 3).Style.Font.Bold = true;
            ws.Range(row, 1, row, 3).Style.Fill.BackgroundColor = ZebraBg;
            ApplyCellBorders(ws.Range(row, 1, row, 3));
        }

        AdjustAndClampColumns(ws);
    }

    private static void BuildExcelTOPSISSheet(
        XLWorkbook workbook,
        ReportData data,
        IReadOnlyList<Data.Entities.Supplier> orderedSuppliers,
        IReadOnlyList<Data.Entities.Criterion> orderedCriteria,
        bool canUseLiveFormulas)
    {
        var ws = workbook.Worksheets.Add("TOPSIS");

        ws.Cell(1, 1).Value = "Criteria";
        ws.Cell(1, 2).Value = "Type";
        ws.Cell(1, 3).Value = "PIS";
        ws.Cell(1, 4).Value = "NIS";
        StyleHeaderRow(ws, 1, 1, 4, NavyHeaderBg);

        var lastSupRow = orderedSuppliers.Count + 1;
        var row = 2;

        if (canUseLiveFormulas)
        {
            for (var j = 0; j < orderedCriteria.Count; j++)
            {
                var crit = orderedCriteria[j];
                var colLetter = XLHelper.GetColumnLetterFromNumber(j + 2);
                var isCost = string.Equals(crit.CriteriaType, "Cost", StringComparison.OrdinalIgnoreCase);

                ws.Cell(row, 1).Value = crit.CriteriaCode;
                ws.Cell(row, 2).Value = crit.CriteriaType;
                ws.Cell(row, 3).FormulaA1 = isCost
                    ? $"=MIN('Weighted Matrix'!{colLetter}$2:{colLetter}${lastSupRow})"
                    : $"=MAX('Weighted Matrix'!{colLetter}$2:{colLetter}${lastSupRow})";
                ws.Cell(row, 4).FormulaA1 = isCost
                    ? $"=MAX('Weighted Matrix'!{colLetter}$2:{colLetter}${lastSupRow})"
                    : $"=MIN('Weighted Matrix'!{colLetter}$2:{colLetter}${lastSupRow})";

                ws.Cell(row, 3).Style.NumberFormat.Format = "0.000000";
                ws.Cell(row, 4).Style.NumberFormat.Format = "0.000000";
                if (j % 2 == 1)
                {
                    ws.Range(row, 1, row, 4).Style.Fill.BackgroundColor = ZebraBg;
                }
                ApplyCellBorders(ws.Range(row, 1, row, 4));
                row++;
            }
        }
        else
        {
            var idx = 0;
            foreach (var ideal in data.Ideals)
            {
                ws.Cell(row, 1).Value = ideal.Criteria.CriteriaCode;
                ws.Cell(row, 2).Value = ideal.Criteria.CriteriaType;
                ws.Cell(row, 3).Value = (double)ideal.Pisvalue;
                ws.Cell(row, 4).Value = (double)ideal.Nisvalue;
                ws.Cell(row, 3).Style.NumberFormat.Format = "0.000000";
                ws.Cell(row, 4).Style.NumberFormat.Format = "0.000000";
                if (idx % 2 == 1)
                {
                    ws.Range(row, 1, row, 4).Style.Fill.BackgroundColor = ZebraBg;
                }
                ApplyCellBorders(ws.Range(row, 1, row, 4));
                row++;
                idx++;
            }
        }

        row += 2;
        ws.Cell(row, 1).Value = "Rank";
        ws.Cell(row, 2).Value = "Supplier";
        ws.Cell(row, 3).Value = "Distance PIS";
        ws.Cell(row, 4).Value = "Distance NIS";
        ws.Cell(row, 5).Value = "Closeness";
        StyleHeaderRow(ws, row, 1, 5, NavySubHeaderBg);

        row++;
        var orderedTopsis = data.TopsisResults.OrderBy(r => r.RankNo).ToList();
        var firstRankRow = row;
        var lastRankRow = row + orderedTopsis.Count - 1;

        var supplierRowById = orderedSuppliers
            .Select((s, index) => (s.SupplierId, Row: index + 2))
            .ToDictionary(x => x.SupplierId, x => x.Row);

        for (var rIdx = 0; rIdx < orderedTopsis.Count; rIdx++)
        {
            var result = orderedTopsis[rIdx];
            ws.Cell(row, 2).Value = $"{result.Supplier.SupplierCode} - {result.Supplier.SupplierName}";

            if (canUseLiveFormulas && supplierRowById.TryGetValue(result.SupplierId, out var wRow))
            {
                var pisTerms = new List<string>(orderedCriteria.Count);
                var nisTerms = new List<string>(orderedCriteria.Count);
                for (var j = 0; j < orderedCriteria.Count; j++)
                {
                    var colLetter = XLHelper.GetColumnLetterFromNumber(j + 2);
                    var idealRow = 2 + j;
                    pisTerms.Add($"('Weighted Matrix'!{colLetter}{wRow}-$C${idealRow})^2");
                    nisTerms.Add($"('Weighted Matrix'!{colLetter}{wRow}-$D${idealRow})^2");
                }

                ws.Cell(row, 3).FormulaA1 = $"=SQRT({string.Join("+", pisTerms)})";
                ws.Cell(row, 4).FormulaA1 = $"=SQRT({string.Join("+", nisTerms)})";
                ws.Cell(row, 5).FormulaA1 = $"=IF((C{row}+D{row})=0,0,D{row}/(C{row}+D{row}))";
                ws.Cell(row, 1).FormulaA1 = $"=1+SUMPRODUCT(--($E${firstRankRow}:$E${lastRankRow}>E{row}))";
            }
            else
            {
                ws.Cell(row, 1).Value = result.RankNo;
                ws.Cell(row, 3).Value = (double)result.DistanceToPis;
                ws.Cell(row, 4).Value = (double)result.DistanceToNis;
                ws.Cell(row, 5).Value = (double)result.ClosenessCoefficient;
            }

            ws.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            ws.Cell(row, 3).Style.NumberFormat.Format = "0.000000";
            ws.Cell(row, 4).Style.NumberFormat.Format = "0.000000";
            ws.Cell(row, 5).Style.NumberFormat.Format = "0.000000";

            if (result.RankNo == 1)
            {
                ws.Range(row, 1, row, 5).Style.Fill.BackgroundColor = SageFill;
                ws.Range(row, 1, row, 5).Style.Font.Bold = true;
            }
            else if (rIdx % 2 == 1)
            {
                ws.Range(row, 1, row, 5).Style.Fill.BackgroundColor = ZebraBg;
            }

            ApplyCellBorders(ws.Range(row, 1, row, 5));
            row++;
        }

        AdjustAndClampColumns(ws);
    }

    private static void BuildExcelNormalizedSheet(
        XLWorkbook workbook,
        ReportData data,
        IReadOnlyList<Data.Entities.Supplier> orderedSuppliers,
        IReadOnlyList<Data.Entities.Criterion> orderedCriteria,
        bool canUseLiveFormulas)
    {
        if (!canUseLiveFormulas && !data.NormalizedMatrix.Any()) return;

        var ws = workbook.Worksheets.Add("Normalized Matrix");
        ws.Cell(1, 1).Value = "Supplier";

        for (var j = 0; j < orderedCriteria.Count; j++)
        {
            ws.Cell(1, j + 2).Value = $"{orderedCriteria[j].CriteriaCode} ({orderedCriteria[j].CriteriaType})";
        }

        if (canUseLiveFormulas)
        {
            var lastSupRow = orderedSuppliers.Count + 1;
            for (var i = 0; i < orderedSuppliers.Count; i++)
            {
                var row = i + 2;
                ws.Cell(row, 1).Value = $"{orderedSuppliers[i].SupplierCode} - {orderedSuppliers[i].SupplierName}";

                for (var j = 0; j < orderedCriteria.Count; j++)
                {
                    var colLetter = XLHelper.GetColumnLetterFromNumber(j + 2);
                    ws.Cell(row, j + 2).FormulaA1 =
                        $"=IF(SUMSQ(Evaluation!{colLetter}$2:{colLetter}${lastSupRow})=0,0,Evaluation!{colLetter}{row}/SQRT(SUMSQ(Evaluation!{colLetter}$2:{colLetter}${lastSupRow})))";
                    ws.Cell(row, j + 2).Style.NumberFormat.Format = "0.000000";
                }

                if (i % 2 == 1)
                {
                    ws.Range(row, 1, row, orderedCriteria.Count + 1).Style.Fill.BackgroundColor = ZebraBg;
                }
                ApplyCellBorders(ws.Range(row, 1, row, orderedCriteria.Count + 1));
            }
        }
        else
        {
            var row = 2;
            for (var i = 0; i < data.NormalizedMatrix.Count; i++)
            {
                var supplier = data.NormalizedMatrix[i];
                ws.Cell(row, 1).Value = $"{supplier.SupplierCode} - {supplier.SupplierName}";
                for (var j = 0; j < orderedCriteria.Count; j++)
                {
                    if (supplier.Values.TryGetValue(orderedCriteria[j].CriteriaId, out var val))
                    {
                        ws.Cell(row, j + 2).Value = (double)val;
                        ws.Cell(row, j + 2).Style.NumberFormat.Format = "0.000000";
                    }
                }
                if (i % 2 == 1)
                {
                    ws.Range(row, 1, row, orderedCriteria.Count + 1).Style.Fill.BackgroundColor = ZebraBg;
                }
                ApplyCellBorders(ws.Range(row, 1, row, orderedCriteria.Count + 1));
                row++;
            }
        }

        StyleHeaderRow(ws, 1, 1, orderedCriteria.Count + 1, NavyHeaderBg);
        ws.SheetView.FreezeRows(1);
        AdjustAndClampColumns(ws);
    }

    private static void BuildExcelWeightedSheet(
        XLWorkbook workbook,
        ReportData data,
        IReadOnlyList<Data.Entities.Supplier> orderedSuppliers,
        IReadOnlyList<Data.Entities.Criterion> orderedCriteria,
        bool canUseLiveFormulas)
    {
        if (!canUseLiveFormulas && !data.WeightedMatrix.Any()) return;

        var ws = workbook.Worksheets.Add("Weighted Matrix");
        ws.Cell(1, 1).Value = "Supplier";

        for (var j = 0; j < orderedCriteria.Count; j++)
        {
            ws.Cell(1, j + 2).Value = orderedCriteria[j].CriteriaCode;
        }

        if (canUseLiveFormulas)
        {
            for (var i = 0; i < orderedSuppliers.Count; i++)
            {
                var row = i + 2;
                ws.Cell(row, 1).Value = $"{orderedSuppliers[i].SupplierCode} - {orderedSuppliers[i].SupplierName}";

                for (var j = 0; j < orderedCriteria.Count; j++)
                {
                    var colLetter = XLHelper.GetColumnLetterFromNumber(j + 2);
                    var weightRow = 10 + j;
                    ws.Cell(row, j + 2).FormulaA1 =
                        $"='Normalized Matrix'!{colLetter}{row}*AHP!$B${weightRow}";
                    ws.Cell(row, j + 2).Style.NumberFormat.Format = "0.000000";
                }

                if (i % 2 == 1)
                {
                    ws.Range(row, 1, row, orderedCriteria.Count + 1).Style.Fill.BackgroundColor = ZebraBg;
                }
                ApplyCellBorders(ws.Range(row, 1, row, orderedCriteria.Count + 1));
            }
        }
        else
        {
            var row = 2;
            for (var i = 0; i < data.WeightedMatrix.Count; i++)
            {
                var supplier = data.WeightedMatrix[i];
                ws.Cell(row, 1).Value = $"{supplier.SupplierCode} - {supplier.SupplierName}";
                for (var j = 0; j < orderedCriteria.Count; j++)
                {
                    if (supplier.Values.TryGetValue(orderedCriteria[j].CriteriaId, out var val))
                    {
                        ws.Cell(row, j + 2).Value = (double)val;
                        ws.Cell(row, j + 2).Style.NumberFormat.Format = "0.000000";
                    }
                }
                if (i % 2 == 1)
                {
                    ws.Range(row, 1, row, orderedCriteria.Count + 1).Style.Fill.BackgroundColor = ZebraBg;
                }
                ApplyCellBorders(ws.Range(row, 1, row, orderedCriteria.Count + 1));
                row++;
            }
        }

        StyleHeaderRow(ws, 1, 1, orderedCriteria.Count + 1, NavyHeaderBg);
        ws.SheetView.FreezeRows(1);
        AdjustAndClampColumns(ws);
    }

    private static void BuildExcelSensitivitySheet(
        XLWorkbook workbook,
        ReportData data)
    {
        if (data.SensitivityAnalysis == null) return;

        var ws = workbook.Worksheets.Add("Sensitivity Analysis");
        ws.Cell(1, 1).Value = "SENSITIVITY ANALYSIS";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontColor = NavyHeaderBg;

        ws.Cell(3, 1).Value = "Base Top Supplier";
        ws.Cell(3, 2).Value = $"{data.SensitivityAnalysis.BaseTopSupplierCode} - {data.SensitivityAnalysis.BaseTopSupplierName}";

        ws.Cell(4, 1).Value = "Base Closeness";
        ws.Cell(4, 2).Value = (double)data.SensitivityAnalysis.BaseTopSupplierCloseness;
        ws.Cell(4, 2).Style.NumberFormat.Format = "0.000000";

        ws.Cell(5, 1).Value = "Robustness (%)";
        ws.Cell(5, 2).Value = data.SensitivityAnalysis.RobustnessPercentage;
        ws.Cell(5, 2).Style.NumberFormat.Format = "0.0";

        ws.Cell(6, 1).Value = "Overall Robust";
        ws.Cell(6, 2).Value = data.SensitivityAnalysis.IsOverallRobust ? "Yes" : "No";

        ws.Cell(7, 1).Value = "Summary";
        ws.Cell(7, 2).Value = data.SensitivityAnalysis.SummaryMessage;
        ws.Range(3, 1, 7, 1).Style.Font.Bold = true;
        ApplyCellBorders(ws.Range(3, 1, 7, 2));

        var row = 9;
        ws.Cell(row, 1).Value = "Criteria";
        ws.Cell(row, 2).Value = "Base Weight";
        ws.Cell(row, 3).Value = "Delta (%)";
        ws.Cell(row, 4).Value = "New Weight";
        ws.Cell(row, 5).Value = "Top Supplier";
        ws.Cell(row, 6).Value = "Closeness";
        ws.Cell(row, 7).Value = "Stable?";
        StyleHeaderRow(ws, row, 1, 7, NavyHeaderBg);

        row++;
        var idx = 0;
        foreach (var scenario in data.SensitivityAnalysis.Scenarios)
        {
            foreach (var run in scenario.Runs)
            {
                ws.Cell(row, 1).Value = $"{scenario.CriteriaCode} - {scenario.CriteriaName}";
                ws.Cell(row, 2).Value = (double)scenario.BaseWeight;
                ws.Cell(row, 2).Style.NumberFormat.Format = "0.000000";
                ws.Cell(row, 3).Value = $"{run.DeltaPercent:+0;-0;0}%";
                ws.Cell(row, 4).Value = (double)run.NewWeight;
                ws.Cell(row, 4).Style.NumberFormat.Format = "0.000000";
                ws.Cell(row, 5).Value = $"{run.TopSupplierCode} - {run.TopSupplierName}";
                ws.Cell(row, 6).Value = (double)run.TopSupplierCloseness;
                ws.Cell(row, 6).Style.NumberFormat.Format = "0.000000";
                ws.Cell(row, 7).Value = run.IsStable ? "Stable" : "Shifted";

                if (idx % 2 == 1)
                {
                    ws.Range(row, 1, row, 6).Style.Fill.BackgroundColor = ZebraBg;
                }

                var statusCell = ws.Cell(row, 7);
                statusCell.Style.Fill.BackgroundColor = run.IsStable ? SageFill : DangerFill;
                statusCell.Style.Font.FontColor = run.IsStable ? SageText : DangerText;
                statusCell.Style.Font.Bold = true;
                statusCell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

                ApplyCellBorders(ws.Range(row, 1, row, 7));
                row++;
                idx++;
            }
        }

        ws.SheetView.FreezeRows(9);
        AdjustAndClampColumns(ws);
    }

    private static void StyleHeaderRow(IXLWorksheet ws, int row, int startCol, int endCol, XLColor bg)
    {
        var range = ws.Range(row, startCol, row, endCol);
        range.Style.Fill.BackgroundColor = bg;
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Font.Bold = true;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        ApplyCellBorders(range);
    }

    private static void ApplyCellBorders(IXLRange range)
    {
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = BorderColor;
        range.Style.Border.InsideBorderColor = BorderColor;
    }

    private static void AdjustAndClampColumns(IXLWorksheet ws, double minWidth = 10, double maxWidth = 48)
    {
        ws.Columns().AdjustToContents();
        foreach (var col in ws.ColumnsUsed())
        {
            if (col.Width < minWidth) col.Width = minWidth;
            if (col.Width > maxWidth) col.Width = maxWidth;
        }
    }
}
