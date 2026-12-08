using System.Globalization;
using ClosedXML.Excel;
using FluentAssertions;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data.Entities;
using SupplierSelectionDSS.Infrastructure.Exports;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class ReportExportersPhase1Tests : IDisposable
{
    private readonly string _tempDir;

    public ReportExportersPhase1Tests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "DSS_ReportExporterTests_" + Guid.NewGuid());
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    private static ReportData BuildStandardReportData(bool eightCriteria = false)
    {
        var grp = new ProductGroup { GroupId = 1, GroupCode = "GRP-01", GroupName = "Industrial Supply" };
        var sup1 = new Supplier { SupplierId = 1, SupplierCode = "S01", SupplierName = "Alpha Corp" };
        var sup2 = new Supplier { SupplierId = 2, SupplierCode = "S02", SupplierName = "Beta Ltd" };
        var sup3 = new Supplier { SupplierId = 3, SupplierCode = "S03", SupplierName = "Gamma Inc" };

        var criteria = new List<Criterion>
        {
            new() { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Quality", CriteriaType = CriteriaType.Benefit, Unit = "Pts" },
            new() { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Price", CriteriaType = CriteriaType.Cost, Unit = "USD" },
            new() { CriteriaId = 3, CriteriaCode = "C03", CriteriaName = "Lead Time", CriteriaType = CriteriaType.Cost, Unit = "Days" },
            new() { CriteriaId = 4, CriteriaCode = "C04", CriteriaName = "Support", CriteriaType = CriteriaType.Benefit, Unit = "Pts" }
        };

        var weights = new double[] { 0.40, 0.30, 0.20, 0.10 };
        var rawMatrix = new double[,]
        {
            { 80.0, 50.0, 10.0, 90.0 },
            { 70.0, 40.0, 15.0, 80.0 },
            { 90.0, 60.0, 20.0, 70.0 }
        };

        if (eightCriteria)
        {
            for (var k = 5; k <= 8; k++)
            {
                criteria.Add(new Criterion
                {
                    CriteriaId = k,
                    CriteriaCode = $"C0{k}",
                    CriteriaName = $"Extra Criterion {k}",
                    CriteriaType = k % 2 == 0 ? CriteriaType.Cost : CriteriaType.Benefit,
                    Unit = "%"
                });
            }
            weights = new[] { 0.20, 0.20, 0.15, 0.15, 0.10, 0.08, 0.07, 0.05 };
            rawMatrix = new double[,]
            {
                { 80, 50, 10, 90, 85, 12, 92, 5 },
                { 70, 40, 15, 80, 75, 14, 84, 8 },
                { 90, 60, 20, 70, 88, 10, 95, 6 }
            };
        }

        var suppliers = new List<Supplier> { sup1, sup2, sup3 };
        var criteriaTypes = criteria.Select(c => c.CriteriaType).ToArray();
        var topsisCalc = new TOPSISCalculationService();
        var calcResult = topsisCalc.Calculate(rawMatrix, weights, criteriaTypes);

        var scores = new List<EvaluationScore>();
        for (var i = 0; i < suppliers.Count; i++)
        {
            for (var j = 0; j < criteria.Count; j++)
            {
                scores.Add(new EvaluationScore
                {
                    BatchId = 1,
                    SupplierId = suppliers[i].SupplierId,
                    Supplier = suppliers[i],
                    CriteriaId = criteria[j].CriteriaId,
                    Criteria = criteria[j],
                    ScoreValue = (decimal)rawMatrix[i, j]
                });
            }
        }

        var ideals = criteria.Select((c, j) => new TopsisIdealSolution
        {
            BatchId = 1,
            CriteriaId = c.CriteriaId,
            Criteria = c,
            Pisvalue = (decimal)Math.Round(calcResult.PISValues[j], 6),
            Nisvalue = (decimal)Math.Round(calcResult.NISValues[j], 6)
        }).ToList();

        var topsisResults = suppliers.Select((s, i) => new TopsisResult
        {
            BatchId = 1,
            SupplierId = s.SupplierId,
            Supplier = s,
            DistanceToPis = (decimal)Math.Round(calcResult.Distances[i].DistanceToPIS, 6),
            DistanceToNis = (decimal)Math.Round(calcResult.Distances[i].DistanceToNIS, 6),
            ClosenessCoefficient = (decimal)Math.Round(calcResult.Distances[i].ClosenessCoefficient, 6),
            RankNo = calcResult.RankByIndex[i]
        }).OrderBy(r => r.RankNo).ToList();

        var ahpWeights = criteria.Select((c, j) => new ReportAHPWeight
        {
            CriteriaCode = c.CriteriaCode,
            CriteriaName = c.CriteriaName,
            WeightValue = (decimal)weights[j]
        }).ToList();

        var topsisCriteriaVm = criteria.Select((c, j) => new TOPSISCriteriaViewModel
        {
            CriteriaId = c.CriteriaId,
            CriteriaCode = c.CriteriaCode,
            CriteriaName = c.CriteriaName,
            CriteriaType = c.CriteriaType,
            Weight = (decimal)weights[j]
        }).ToList();

        var topsisSupVm = suppliers.Select((s, i) => new TOPSISEvaluationRowViewModel
        {
            SupplierId = s.SupplierId,
            SupplierCode = s.SupplierCode,
            SupplierName = s.SupplierName
        }).ToList();

        var top = topsisResults.First();
        var sensitivity = new SensitivityAnalysisService(topsisCalc).Analyze(
            1,
            "EXP-01",
            rawMatrix,
            weights,
            criteriaTypes,
            topsisCriteriaVm,
            topsisSupVm,
            top.Supplier.SupplierCode,
            top.Supplier.SupplierName,
            top.ClosenessCoefficient);

        var batch = new EvaluationBatch
        {
            BatchId = 1,
            BatchCode = "EXP-01",
            BatchName = "Exporter Verification Batch",
            Status = BatchStatus.Completed,
            Group = grp,
            Suppliers = suppliers,
            Criteria = criteria
        };

        return new ReportData
        {
            Batch = batch,
            Scores = scores,
            AhpResult = new Ahpresult
            {
                BatchId = 1,
                LambdaMax = 4.08m,
                Civalue = 0.0267m,
                Rivalue = 0.90m,
                Crvalue = 0.0296m,
                IsConsistent = true,
                N = criteria.Count
            },
            AhpWeights = ahpWeights,
            Ideals = ideals,
            TopsisResults = topsisResults,
            SensitivityAnalysis = sensitivity,
            Approval = new Approval
            {
                BatchId = 1,
                SelectedSupplierId = sup2.SupplierId, // Intentional override for badge coverage
                SelectedSupplier = sup2,
                Status = ApprovalStatus.Approved,
                ApprovalDate = DateTime.UtcNow,
                Notes = "Selected Beta Ltd due to local warehouse availability.",
                ApprovedByNavigation = new User { FullName = "Executive Approver" }
            },
            MethodVersion = BatchSnapshotPayload.CurrentMethodVersion,
            SnapshotSha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            RoundNumber = 2,
            LogoImagePath = null
        };
    }

    [Fact]
    public void QuestPdfExporter_GeneratesValidPdf_WithSensitivitySha256AndEightCriteriaWithoutLogo()
    {
        var data = BuildStandardReportData(eightCriteria: true);
        var pdfPath = Path.Combine(_tempDir, "executive_report.pdf");

        QuestPdfReportExporter.ExportToFile(data, pdfPath);

        File.Exists(pdfPath).Should().BeTrue();
        var bytes = File.ReadAllBytes(pdfPath);
        bytes.Length.Should().BeGreaterThan(3000);
        System.Text.Encoding.ASCII.GetString(bytes, 0, 5).Should().Be("%PDF-");
    }

    [Fact]
    public void ClosedXmlExporter_Generates7Sheets_WithLiveFormulasMatchingTopsisCalculation()
    {
        var data = BuildStandardReportData(eightCriteria: false);
        var xlsxPath = Path.Combine(_tempDir, "live_report.xlsx");

        ClosedXmlExcelReportExporter.ExportToFile(data, xlsxPath);

        File.Exists(xlsxPath).Should().BeTrue();

        using var wb = new XLWorkbook(xlsxPath);
        wb.Worksheets.Select(ws => ws.Name).Should().BeEquivalentTo(new[]
        {
            "Summary",
            "Evaluation",
            "AHP",
            "TOPSIS",
            "Normalized Matrix",
            "Weighted Matrix",
            "Sensitivity Analysis"
        });

        var normSheet = wb.Worksheet("Normalized Matrix");
        normSheet.Cell(2, 2).HasFormula.Should().BeTrue();
        normSheet.Cell(2, 2).FormulaA1.Should().Contain("SUMSQ(Evaluation!");

        var weightedSheet = wb.Worksheet("Weighted Matrix");
        weightedSheet.Cell(2, 2).HasFormula.Should().BeTrue();
        weightedSheet.Cell(2, 2).FormulaA1.Should().Contain("AHP!$B$10");

        var topsisSheet = wb.Worksheet("TOPSIS");
        topsisSheet.Cell(2, 3).HasFormula.Should().BeTrue(); // PIS
        topsisSheet.Cell(2, 4).HasFormula.Should().BeTrue(); // NIS

        // Verify evaluated PIS/NIS match TOPSISCalculationService within 1e-4
        for (var j = 0; j < data.Ideals.Count; j++)
        {
            var idealRow = 2 + j;
            topsisSheet.Cell(idealRow, 3).GetDouble().Should().BeApproximately((double)data.Ideals[j].Pisvalue, 1e-4);
            topsisSheet.Cell(idealRow, 4).GetDouble().Should().BeApproximately((double)data.Ideals[j].Nisvalue, 1e-4);
        }

        // Verify evaluated Rank, D+, D-, CC match TOPSISResults
        var firstRankRow = data.Ideals.Count + 5;
        for (var i = 0; i < data.TopsisResults.Count; i++)
        {
            var r = firstRankRow + i;
            var expected = data.TopsisResults[i];
            topsisSheet.Cell(r, 1).HasFormula.Should().BeTrue();
            topsisSheet.Cell(r, 3).HasFormula.Should().BeTrue();
            topsisSheet.Cell(r, 4).HasFormula.Should().BeTrue();
            topsisSheet.Cell(r, 5).HasFormula.Should().BeTrue();

            ((int)Math.Round(topsisSheet.Cell(r, 1).GetDouble())).Should().Be(expected.RankNo);
            topsisSheet.Cell(r, 3).GetDouble().Should().BeApproximately((double)expected.DistanceToPis, 1e-4);
            topsisSheet.Cell(r, 4).GetDouble().Should().BeApproximately((double)expected.DistanceToNis, 1e-4);
            topsisSheet.Cell(r, 5).GetDouble().Should().BeApproximately((double)expected.ClosenessCoefficient, 1e-4);
        }

        var ahpSheet = wb.Worksheet("AHP");
        ahpSheet.Cell(14, 2).HasFormula.Should().BeTrue(); // Total weight row
        ahpSheet.Cell(14, 2).GetDouble().Should().BeApproximately(1.0, 1e-6);

        var summarySheet = wb.Worksheet("Summary");
        summarySheet.Cell(11, 2).GetString().Should().Be(BatchSnapshotPayload.CurrentMethodVersion);
    }

    [Fact]
    public void ClosedXmlExporter_ZeroVarianceColumnAndTies_ProducesValidFormulaResults()
    {
        var grp = new ProductGroup { GroupId = 1, GroupCode = "G", GroupName = "Grp" };
        var s1 = new Supplier { SupplierId = 1, SupplierCode = "S1", SupplierName = "Sup1" };
        var s2 = new Supplier { SupplierId = 2, SupplierCode = "S2", SupplierName = "Sup2" };
        var s3 = new Supplier { SupplierId = 3, SupplierCode = "S3", SupplierName = "Sup3" };
        var c1 = new Criterion { CriteriaId = 1, CriteriaCode = "C1", CriteriaName = "ZeroCol", CriteriaType = CriteriaType.Benefit };
        var c2 = new Criterion { CriteriaId = 2, CriteriaCode = "C2", CriteriaName = "ScoreCol", CriteriaType = CriteriaType.Benefit };

        var matrix = new double[,]
        {
            { 0.0, 100.0 },
            { 0.0, 80.0 },
            { 0.0, 80.0 }
        };
        var weights = new[] { 0.4, 0.6 };
        var types = new[] { CriteriaType.Benefit, CriteriaType.Benefit };
        var calc = new TOPSISCalculationService().Calculate(matrix, weights, types);

        var suppliers = new List<Supplier> { s1, s2, s3 };
        var criteria = new List<Criterion> { c1, c2 };
        var scores = new List<EvaluationScore>
        {
            new() { SupplierId = 1, Supplier = s1, CriteriaId = 1, Criteria = c1, ScoreValue = 0m },
            new() { SupplierId = 1, Supplier = s1, CriteriaId = 2, Criteria = c2, ScoreValue = 100m },
            new() { SupplierId = 2, Supplier = s2, CriteriaId = 1, Criteria = c1, ScoreValue = 0m },
            new() { SupplierId = 2, Supplier = s2, CriteriaId = 2, Criteria = c2, ScoreValue = 80m },
            new() { SupplierId = 3, Supplier = s3, CriteriaId = 1, Criteria = c1, ScoreValue = 0m },
            new() { SupplierId = 3, Supplier = s3, CriteriaId = 2, Criteria = c2, ScoreValue = 80m }
        };

        var data = new ReportData
        {
            Batch = new EvaluationBatch
            {
                BatchId = 99,
                BatchCode = "TIE-ZERO",
                BatchName = "Zero Variance & Ties",
                Status = BatchStatus.Completed,
                Group = grp,
                Suppliers = suppliers,
                Criteria = criteria
            },
            Scores = scores,
            AhpWeights = new List<ReportAHPWeight>
            {
                new() { CriteriaCode = "C1", CriteriaName = "ZeroCol", WeightValue = 0.4m },
                new() { CriteriaCode = "C2", CriteriaName = "ScoreCol", WeightValue = 0.6m }
            },
            Ideals = criteria.Select((c, j) => new TopsisIdealSolution
            {
                CriteriaId = c.CriteriaId,
                Criteria = c,
                Pisvalue = (decimal)calc.PISValues[j],
                Nisvalue = (decimal)calc.NISValues[j]
            }).ToList(),
            TopsisResults = suppliers.Select((s, i) => new TopsisResult
            {
                SupplierId = s.SupplierId,
                Supplier = s,
                DistanceToPis = (decimal)calc.Distances[i].DistanceToPIS,
                DistanceToNis = (decimal)calc.Distances[i].DistanceToNIS,
                ClosenessCoefficient = (decimal)calc.Distances[i].ClosenessCoefficient,
                RankNo = calc.RankByIndex[i]
            }).OrderBy(r => r.RankNo).ToList()
        };

        var xlsxPath = Path.Combine(_tempDir, "tie_zero_report.xlsx");
        ClosedXmlExcelReportExporter.ExportToFile(data, xlsxPath);

        using var wb = new XLWorkbook(xlsxPath);
        var normSheet = wb.Worksheet("Normalized Matrix");
        normSheet.Cell(2, 2).GetDouble().Should().Be(0.0); // Zero column must evaluate cleanly to 0

        var topsisSheet = wb.Worksheet("TOPSIS");
        var firstRankRow = 7; // 2 ideals + 1 header + 2 blank + ranking header + 1 = row 7
        ((int)Math.Round(topsisSheet.Cell(firstRankRow, 1).GetDouble())).Should().Be(1);
        ((int)Math.Round(topsisSheet.Cell(firstRankRow + 1, 1).GetDouble())).Should().Be(2);
        ((int)Math.Round(topsisSheet.Cell(firstRankRow + 2, 1).GetDouble())).Should().Be(2);
    }
}
