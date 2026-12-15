using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using SupplierSelectionDSS.Services;

namespace SupplierSelectionDSS.Infrastructure.Exports;

public static class QuestPdfReportExporter
{
    private const string NavyDark = "#0F172A";
    private const string NavyMid = "#1E3A5F";
    private const string GoldAccent = "#B45309";
    private const string SlateMuted = "#475569";
    private const string SurfaceSoft = "#F8FAFC";
    private const string BorderSlate = "#CBD5E1";
    private const string SageDark = "#15803D";
    private const string SageSoft = "#ECFDF5";
    private const string DangerDark = "#B91C1C";
    private const string DangerSoft = "#FEF2F2";

    public static void ExportToFile(ReportData data, string filePath)
    {
        QuestPDF.Settings.License ??= LicenseType.Community;
        var document = BuildPdfDocument(data);
        document.GeneratePdf(filePath);
    }

    private static Document BuildPdfDocument(ReportData data)
    {
        var orderedCriteria = data.Batch.Criteria.OrderBy(c => c.CriteriaCode).ToList();
        var orderedSuppliers = data.Batch.Suppliers.OrderBy(s => s.SupplierCode).ToList();
        var orderedTopsis = data.TopsisResults.OrderBy(r => r.RankNo).ToList();
        var topRankedSupplierId = orderedTopsis.FirstOrDefault()?.SupplierId;
        var isOverride = data.Approval?.SelectedSupplierId != null
            && topRankedSupplierId.HasValue
            && data.Approval.SelectedSupplierId.Value != topRankedSupplierId.Value;

        var hasLogo = !string.IsNullOrWhiteSpace(data.LogoImagePath) && File.Exists(data.LogoImagePath);

        return Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(style => style.FontSize(8.5f).FontColor("#1E293B"));

                page.Header().Column(headerCol =>
                {
                    headerCol.Item().Row(row =>
                    {
                        if (hasLogo)
                        {
                            row.ConstantItem(32).Height(32).PaddingRight(8)
                                .Image(data.LogoImagePath!)
                                .FitArea();
                        }

                        row.RelativeItem().Column(titleCol =>
                        {
                            titleCol.Item()
                                .Text("SUPPLIER SELECTION DSS")
                                .FontSize(12)
                                .Bold()
                                .FontColor(NavyDark);
                            titleCol.Item()
                                .Text("Executive Evaluation & Decision Dossier")
                                .FontSize(8.5f)
                                .FontColor(SlateMuted);
                        });

                        row.AutoItem().AlignRight().AlignMiddle()
                            .Background(NavyDark)
                            .PaddingVertical(4)
                            .PaddingHorizontal(10)
                            .Text($"{data.Batch.BatchCode} · Round #{data.RoundNumber}")
                            .FontSize(8.5f)
                            .SemiBold()
                            .FontColor("#FFFFFF");
                    });

                    headerCol.Item().PaddingTop(6).LineHorizontal(1.5f).LineColor(GoldAccent);
                    headerCol.Item().PaddingBottom(6);
                });

                page.Content().Column(column =>
                {
                    column.Spacing(12);

                    // =====================================================
                    // 1. BATCH OVERVIEW CARD
                    // =====================================================
                    column.Item().Background(SurfaceSoft).Border(1).BorderColor(BorderSlate).Padding(10).Column(meta =>
                    {
                        meta.Spacing(4);
                        meta.Item().Text("1. Evaluation Scope & Metadata").FontSize(11).Bold().FontColor(NavyDark);

                        meta.Item().Table(tbl =>
                        {
                            tbl.ColumnsDefinition(cols =>
                            {
                                cols.RelativeColumn(1.2f);
                                cols.RelativeColumn(2.8f);
                                cols.RelativeColumn(1.2f);
                                cols.RelativeColumn(2.2f);
                            });

                            AddMetaRow(tbl, "Batch Name", data.Batch.BatchName, "Status", data.Batch.Status);
                            AddMetaRow(
                                tbl,
                                "Product Group",
                                data.Batch.Group != null ? $"{data.Batch.Group.GroupCode} · {data.Batch.Group.GroupName}" : "—",
                                "Scope",
                                $"{orderedSuppliers.Count} Suppliers × {orderedCriteria.Count} Criteria");
                            AddMetaRow(
                                tbl,
                                "Methodology",
                                data.MethodVersion,
                                "Generated (UTC)",
                                DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                        });
                    });

                    // =====================================================
                    // 2. FINAL DECISION CARD
                    // =====================================================
                    column.Item()
                        .Background(data.Approval != null ? SageSoft : SurfaceSoft)
                        .Border(1)
                        .BorderColor(data.Approval != null ? "#86EFAC" : BorderSlate)
                        .Padding(10)
                        .Column(dec =>
                        {
                            dec.Spacing(4);
                            dec.Item().Row(r =>
                            {
                                r.RelativeItem().Text("2. Official Selection Decision")
                                    .FontSize(11).Bold().FontColor(NavyDark);

                                if (isOverride)
                                {
                                    r.AutoItem().Background(DangerSoft).Border(0.5f).BorderColor(DangerDark)
                                        .PaddingVertical(2).PaddingHorizontal(6)
                                        .Text("OVERRIDE OF TOPSIS #1")
                                        .FontSize(7.5f).Bold().FontColor(DangerDark);
                                }
                            });

                            if (data.Approval != null)
                            {
                                var selectedLabel = data.Approval.SelectedSupplier != null
                                    ? $"{data.Approval.SelectedSupplier.SupplierCode} · {data.Approval.SelectedSupplier.SupplierName}"
                                    : "—";

                                dec.Item().Text(t =>
                                {
                                    t.Span("Selected Supplier: ").SemiBold().FontColor(SlateMuted);
                                    t.Span(selectedLabel).Bold().FontSize(10).FontColor(NavyDark);
                                });

                                dec.Item().Text(
                                    $"Status: {data.Approval.Status}   |   " +
                                    $"Approved By: {data.Approval.ApprovedByNavigation?.FullName ?? "—"}   |   " +
                                    $"Date: {data.Approval.ApprovalDate.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)}");

                                if (!string.IsNullOrWhiteSpace(data.Approval.Notes))
                                {
                                    dec.Item().PaddingTop(2).Text($"Justification / Notes: {data.Approval.Notes}")
                                        .Italic().FontColor(SlateMuted);
                                }
                            }
                            else
                            {
                                dec.Item().Text("No final approval has been recorded for this batch.")
                                    .FontColor(SlateMuted);
                            }

                            if (data.ExecutiveBrief != null)
                            {
                                dec.Item().PaddingTop(6).BorderTop(0.5f).BorderColor(BorderSlate).PaddingTop(5).Column(briefCol =>
                                {
                                    briefCol.Spacing(2);
                                    briefCol.Item().Text($"Executive Analytical Synthesis: {data.ExecutiveBrief.ExecutiveHeadline}")
                                        .FontSize(8.5f).Bold().FontColor(NavyMid);
                                    briefCol.Item().Text(data.ExecutiveBrief.ExecutiveSummary)
                                        .FontSize(8f).FontColor("#1E293B");
                                    briefCol.Item().Text(data.ExecutiveBrief.RobustnessVerdict)
                                        .FontSize(7.5f).FontColor(SlateMuted);
                                });
                            }
                        });

                    // =====================================================
                    // 3. EVALUATION SCORE MATRIX
                    // =====================================================
                    if (orderedSuppliers.Any() && orderedCriteria.Any())
                    {
                        var matrixFontSize = orderedCriteria.Count > 6 ? 7.0f : 8.0f;
                        var scoreMap = data.Scores.ToDictionary(s => (s.SupplierId, s.CriteriaId), s => s.ScoreValue);

                        column.Item().Column(sec =>
                        {
                            sec.Spacing(4);
                            sec.Item().Text("3. Raw Evaluation Score Matrix").FontSize(11).Bold().FontColor(NavyDark);

                            sec.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.RelativeColumn(2.4f);
                                    foreach (var _ in orderedCriteria)
                                    {
                                        cols.RelativeColumn(1.0f);
                                    }
                                });

                                table.Header(header =>
                                {
                                    header.Cell().Background(NavyDark).Padding(5)
                                        .Text("Supplier").FontSize(matrixFontSize).Bold().FontColor("#FFFFFF");

                                    foreach (var c in orderedCriteria)
                                    {
                                        var unitSuffix = string.IsNullOrWhiteSpace(c.Unit) ? "" : $" ({c.Unit})";
                                        header.Cell().Background(NavyDark).Padding(5).AlignRight()
                                            .Text($"{c.CriteriaCode}{unitSuffix}")
                                            .FontSize(matrixFontSize).Bold().FontColor("#FFFFFF");
                                    }
                                });

                                for (var i = 0; i < orderedSuppliers.Count; i++)
                                {
                                    var sup = orderedSuppliers[i];
                                    var bg = i % 2 == 1 ? SurfaceSoft : "#FFFFFF";

                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4)
                                        .Text($"{sup.SupplierCode} · {sup.SupplierName}").FontSize(matrixFontSize);

                                    foreach (var crit in orderedCriteria)
                                    {
                                        var text = scoreMap.TryGetValue((sup.SupplierId, crit.CriteriaId), out var val)
                                            ? val.ToString("0.####", CultureInfo.InvariantCulture)
                                            : "—";
                                        table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignRight()
                                            .Text(text).FontSize(matrixFontSize);
                                    }
                                }
                            });
                        });
                    }

                    // =====================================================
                    // 4. AHP CONSISTENCY & CRITERIA WEIGHTS
                    // =====================================================
                    column.Item().Column(ahpCol =>
                    {
                        ahpCol.Spacing(6);
                        ahpCol.Item().Text("4. AHP Criteria Weights & Consistency (RGMM)").FontSize(11).Bold().FontColor(NavyDark);

                        if (data.AhpResult != null)
                        {
                            ahpCol.Item().Row(metrics =>
                            {
                                metrics.Spacing(6);
                                AddMetricBox(metrics, "λmax", data.AhpResult.LambdaMax.ToString("0.0000", CultureInfo.InvariantCulture));
                                AddMetricBox(metrics, "CI", data.AhpResult.Civalue.ToString("0.0000", CultureInfo.InvariantCulture));
                                AddMetricBox(metrics, "RI", data.AhpResult.Rivalue.ToString("0.0000", CultureInfo.InvariantCulture));
                                AddMetricBox(
                                    metrics,
                                    "CR (≤ 0.10)",
                                    $"{data.AhpResult.Crvalue.ToString("0.0000", CultureInfo.InvariantCulture)} · {(data.AhpResult.IsConsistent ? "Consistent" : "Inconsistent")}",
                                    data.AhpResult.IsConsistent ? SageSoft : DangerSoft,
                                    data.AhpResult.IsConsistent ? SageDark : DangerDark);
                            });
                        }

                        if (data.AhpWeights.Any())
                        {
                            ahpCol.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.RelativeColumn(3.2f);
                                    cols.RelativeColumn(1.1f);
                                    cols.RelativeColumn(0.9f);
                                    cols.ConstantColumn(86);
                                });

                                table.Header(header =>
                                {
                                    header.Cell().Background(NavyMid).Padding(5).Text("Criterion").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyMid).Padding(5).AlignRight().Text("Weight").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyMid).Padding(5).AlignRight().Text("Share").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyMid).Padding(5).Text("Distribution").Bold().FontColor("#FFFFFF");
                                });

                                var orderedWeights = data.AhpWeights.OrderByDescending(w => w.WeightValue).ToList();
                                for (var i = 0; i < orderedWeights.Count; i++)
                                {
                                    var w = orderedWeights[i];
                                    var bg = i % 2 == 1 ? SurfaceSoft : "#FFFFFF";
                                    var pct = (double)w.WeightValue * 100.0;
                                    var fillWidth = (float)Math.Clamp(pct, 0.0, 100.0) * 0.76f;

                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4)
                                        .Text($"{w.CriteriaCode} · {w.CriteriaName}");
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignRight()
                                        .Text(w.WeightValue.ToString("0.000000", CultureInfo.InvariantCulture));
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignRight()
                                        .Text($"{pct.ToString("0.00", CultureInfo.InvariantCulture)}%");
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(5).AlignMiddle()
                                        .Background("#E2E8F0").Height(7).Row(bar =>
                                        {
                                            if (fillWidth >= 0.5f)
                                            {
                                                bar.ConstantItem(fillWidth).Height(7).Background(NavyMid);
                                            }
                                            bar.RelativeItem();
                                        });
                                }
                            });
                        }
                    });

                    // =====================================================
                    // 5. TOPSIS SUPPLIER RANKING
                    // =====================================================
                    if (orderedTopsis.Any())
                    {
                        column.Item().Column(topsisCol =>
                        {
                            topsisCol.Spacing(4);
                            topsisCol.Item().Text("5. TOPSIS Supplier Ranking").FontSize(11).Bold().FontColor(NavyDark);

                            topsisCol.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.ConstantColumn(32);
                                    cols.RelativeColumn(2.6f);
                                    cols.RelativeColumn(1.1f);
                                    cols.RelativeColumn(1.1f);
                                    cols.RelativeColumn(1.1f);
                                    cols.ConstantColumn(76);
                                });

                                table.Header(header =>
                                {
                                    header.Cell().Background(NavyDark).Padding(5).Text("#").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyDark).Padding(5).Text("Supplier").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyDark).Padding(5).AlignRight().Text("D+").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyDark).Padding(5).AlignRight().Text("D-").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyDark).Padding(5).AlignRight().Text("CC").Bold().FontColor("#FFFFFF");
                                    header.Cell().Background(NavyDark).Padding(5).Text("Score Bar").Bold().FontColor("#FFFFFF");
                                });

                                for (var i = 0; i < orderedTopsis.Count; i++)
                                {
                                    var result = orderedTopsis[i];
                                    var isHighlighted = result.RankNo == 1 ||
                                        (data.Approval?.SelectedSupplierId.HasValue == true &&
                                         result.SupplierId == data.Approval.SelectedSupplierId.Value);
                                    var bg = isHighlighted ? SageSoft : (i % 2 == 1 ? SurfaceSoft : "#FFFFFF");
                                    var fillWidth = (float)Math.Clamp((double)result.ClosenessCoefficient, 0.0, 1.0) * 66f;

                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4)
                                        .Text($"#{result.RankNo}").Bold();
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4)
                                        .Text($"{result.Supplier.SupplierCode} · {result.Supplier.SupplierName}");
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignRight()
                                        .Text(result.DistanceToPis.ToString("0.000000", CultureInfo.InvariantCulture));
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignRight()
                                        .Text(result.DistanceToNis.ToString("0.000000", CultureInfo.InvariantCulture));
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignRight()
                                        .Text(result.ClosenessCoefficient.ToString("0.000000", CultureInfo.InvariantCulture)).Bold();
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(5).AlignMiddle()
                                        .Background("#E2E8F0").Height(7).Row(bar =>
                                        {
                                            if (fillWidth >= 0.5f)
                                            {
                                                bar.ConstantItem(fillWidth).Height(7).Background(isHighlighted ? SageDark : NavyMid);
                                            }
                                            bar.RelativeItem();
                                        });
                                }
                            });
                        });
                    }

                    // =====================================================
                    // 6. SENSITIVITY ANALYSIS
                    // =====================================================
                    if (data.SensitivityAnalysis != null)
                    {
                        column.Item().Column(sensCol =>
                        {
                            sensCol.Spacing(4);
                            sensCol.Item().Text("6. Sensitivity Analysis (±10%, ±20% Weight Perturbation)")
                                .FontSize(11).Bold().FontColor(NavyDark);

                            sensCol.Item().Text(
                                $"Robustness: {data.SensitivityAnalysis.RobustnessPercentage.ToString("0.0", CultureInfo.InvariantCulture)}% · " +
                                $"{(data.SensitivityAnalysis.IsOverallRobust ? "Robust Decision" : "Sensitive to Weight Changes")}");

                            sensCol.Item().Text(data.SensitivityAnalysis.SummaryMessage).FontColor(SlateMuted);

                            if (data.SensitivityAnalysis.Scenarios.Any())
                            {
                                sensCol.Item().PaddingTop(3).Table(table =>
                                {
                                    table.ColumnsDefinition(cols =>
                                    {
                                        cols.RelativeColumn(2.0f);
                                        cols.RelativeColumn(0.9f);
                                        cols.RelativeColumn(1.1f);
                                        cols.RelativeColumn(1.1f);
                                        cols.RelativeColumn(1.1f);
                                        cols.RelativeColumn(1.1f);
                                    });

                                    table.Header(header =>
                                    {
                                        header.Cell().Background(NavyMid).Padding(4).Text("Criterion").FontSize(7.5f).Bold().FontColor("#FFFFFF");
                                        header.Cell().Background(NavyMid).Padding(4).AlignRight().Text("Base").FontSize(7.5f).Bold().FontColor("#FFFFFF");
                                        header.Cell().Background(NavyMid).Padding(4).AlignCenter().Text("-20%").FontSize(7.5f).Bold().FontColor("#FFFFFF");
                                        header.Cell().Background(NavyMid).Padding(4).AlignCenter().Text("-10%").FontSize(7.5f).Bold().FontColor("#FFFFFF");
                                        header.Cell().Background(NavyMid).Padding(4).AlignCenter().Text("+10%").FontSize(7.5f).Bold().FontColor("#FFFFFF");
                                        header.Cell().Background(NavyMid).Padding(4).AlignCenter().Text("+20%").FontSize(7.5f).Bold().FontColor("#FFFFFF");
                                    });

                                    foreach (var sc in data.SensitivityAnalysis.Scenarios)
                                    {
                                        table.Cell().BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4)
                                            .Text($"{sc.CriteriaCode} · {sc.CriteriaName}").FontSize(7.5f);
                                        table.Cell().BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignRight()
                                            .Text($"{(sc.BaseWeight * 100m).ToString("0.0", CultureInfo.InvariantCulture)}%").FontSize(7.5f);

                                        foreach (var delta in new[] { -20, -10, 10, 20 })
                                        {
                                            var run = sc.Runs.FirstOrDefault(r => r.DeltaPercent == delta);
                                            if (run == null)
                                            {
                                                table.Cell().BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignCenter().Text("—").FontSize(7.5f);
                                            }
                                            else
                                            {
                                                var cellBg = run.IsStable ? SageSoft : DangerSoft;
                                                var cellColor = run.IsStable ? SageDark : DangerDark;
                                                table.Cell().Background(cellBg).BorderBottom(0.5f).BorderColor(BorderSlate).Padding(4).AlignCenter()
                                                    .Text($"{run.TopSupplierCode} ({(run.IsStable ? "✓" : "!")})")
                                                    .FontSize(7.5f).SemiBold().FontColor(cellColor);
                                            }
                                        }
                                    }
                                });
                            }
                        });
                    }

                    // =====================================================
                    // 7. SIGN-OFF & SNAPSHOT VERIFICATION
                    // =====================================================
                    column.Item().PaddingTop(6).Column(sign =>
                    {
                        sign.Spacing(6);
                        sign.Item().Text("7. Governance Sign-Off & Integrity Record")
                            .FontSize(11).Bold().FontColor(NavyDark);

                        sign.Item().Row(sigs =>
                        {
                            sigs.Spacing(12);
                            AddSignatureBlock(sigs, "Prepared By", "Purchasing / Evaluation Staff");
                            AddSignatureBlock(sigs, "Technical Review", "MCDM Expert");
                            AddSignatureBlock(sigs, "Final Approval", data.Approval?.ApprovedByNavigation?.FullName ?? "Decision Manager");
                        });

                        if (!string.IsNullOrWhiteSpace(data.SnapshotSha256))
                        {
                            sign.Item().Background(SurfaceSoft).Border(0.5f).BorderColor(BorderSlate).Padding(6)
                                .Text($"Snapshot SHA-256 Fingerprint: {data.SnapshotSha256}")
                                .FontSize(7.5f)
                                .FontColor(SlateMuted);
                        }
                    });
                });

                page.Footer().Column(footer =>
                {
                    footer.Item().LineHorizontal(0.5f).LineColor(BorderSlate);
                    footer.Item().PaddingTop(4).Row(r =>
                    {
                        r.RelativeItem()
                            .Text($"Confidential · Supplier Selection DSS · {data.MethodVersion}")
                            .FontSize(7.5f)
                            .FontColor(SlateMuted);

                        r.AutoItem().Text(text =>
                        {
                            text.Span("Page ").FontSize(7.5f).FontColor(SlateMuted);
                            text.CurrentPageNumber().FontSize(7.5f).SemiBold().FontColor(NavyDark);
                            text.Span(" of ").FontSize(7.5f).FontColor(SlateMuted);
                            text.TotalPages().FontSize(7.5f).SemiBold().FontColor(NavyDark);
                        });
                    });
                });
            });
        });
    }

    private static void AddMetaRow(TableDescriptor tbl, string label1, string val1, string label2, string val2)
    {
        tbl.Cell().PaddingVertical(2).Text(label1).SemiBold().FontColor(SlateMuted);
        tbl.Cell().PaddingVertical(2).Text(val1);
        tbl.Cell().PaddingVertical(2).Text(label2).SemiBold().FontColor(SlateMuted);
        tbl.Cell().PaddingVertical(2).Text(val2);
    }

    private static void AddMetricBox(
        RowDescriptor row,
        string label,
        string value,
        string background = SurfaceSoft,
        string valueColor = NavyDark)
    {
        row.RelativeItem().Background(background).Border(0.5f).BorderColor(BorderSlate).Padding(6).Column(c =>
        {
            c.Item().Text(label).FontSize(7.5f).SemiBold().FontColor(SlateMuted);
            c.Item().PaddingTop(2).Text(value).FontSize(9.5f).Bold().FontColor(valueColor);
        });
    }

    private static void AddSignatureBlock(RowDescriptor row, string roleTitle, string subtitle)
    {
        row.RelativeItem().Border(0.5f).BorderColor(BorderSlate).Padding(8).Column(c =>
        {
            c.Item().Text(roleTitle).FontSize(8.5f).Bold().FontColor(NavyDark);
            c.Item().Text(subtitle).FontSize(7.5f).FontColor(SlateMuted);
            c.Item().PaddingTop(22).LineHorizontal(0.5f).LineColor(SlateMuted);
            c.Item().PaddingTop(3).Text("Signature & Date").FontSize(7f).FontColor(SlateMuted);
        });
    }
}
