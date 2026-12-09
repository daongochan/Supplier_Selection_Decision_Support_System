using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SupplierSelectionDSS.Constants;
using SupplierSelectionDSS.Data;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;
using SupplierSelectionDSS.Services;
using Xunit;

namespace SupplierSelectionDSS.Tests.Services;

public class RfqDocumentExtractionTests
{
    private static byte[] BuildMinimalFlateCompressedPdf(string streamCommands)
    {
        byte[] compressed;
        using (var compMs = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compMs, CompressionLevel.Optimal, leaveOpen: true))
            {
                var raw = Encoding.ASCII.GetBytes(streamCommands);
                zlib.Write(raw, 0, raw.Length);
            }
            compressed = compMs.ToArray();
        }

        var header = Encoding.ASCII.GetBytes(
            $"%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n2 0 obj << /Filter /FlateDecode /Length {compressed.Length} >>\nstream\n");
        var footer = Encoding.ASCII.GetBytes("\nendstream\nendobj\n%%EOF");

        var output = new byte[header.Length + compressed.Length + footer.Length];
        Buffer.BlockCopy(header, 0, output, 0, header.Length);
        Buffer.BlockCopy(compressed, 0, output, header.Length, compressed.Length);
        Buffer.BlockCopy(footer, 0, output, header.Length + compressed.Length, footer.Length);
        return output;
    }

    private static byte[] BuildXlsxBytes()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("RFQ Quotes");
        ws.Cell(1, 1).Value = "Supplier";
        ws.Cell(1, 2).Value = "C01";
        ws.Cell(1, 3).Value = "C02";
        ws.Cell(2, 1).Value = "SUP01";
        ws.Cell(2, 2).Value = 192.25;
        ws.Cell(2, 3).Value = 9.1;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    private static byte[] BuildDocxBytes(string paragraphText)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("word/document.xml");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(
                $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>{paragraphText}</w:t></w:r></w:p></w:body></w:document>""");
        }
        return ms.ToArray();
    }

    [Fact]
    public void RfqDocumentParser_ExtractsTextFromFlatePdf_Xlsx_Docx_AndCsv()
    {
        var parser = new RfqDocumentParser();

        var pdfBytes = BuildMinimalFlateCompressedPdf("BT /F1 12 Tf 72 720 Td (SUP01 C01: 195.50 C02: 8.8) Tj ET");
        var pdfAtt = parser.ParseBytes(pdfBytes, "vendor_quote.pdf");
        pdfAtt.MimeType.Should().Be("application/pdf");
        pdfAtt.ExtractedText.Should().Contain("SUP01").And.Contain("195.50");

        var xlsxAtt = parser.ParseBytes(BuildXlsxBytes(), "matrix.xlsx");
        xlsxAtt.ExtractedText.Should().Contain("SUP01").And.Contain("192.25").And.Contain("9.1");

        var docxAtt = parser.ParseBytes(BuildDocxBytes("SUP02 C01: 205.00 C02: 8.4"), "proposal.docx");
        docxAtt.ExtractedText.Should().Contain("SUP02").And.Contain("205.00");

        var csvBytes = Encoding.UTF8.GetBytes("SupplierCode,C01,C02\nSUP01,188.0,9.4");
        var csvAtt = parser.ParseBytes(csvBytes, "scores.csv");
        csvAtt.MimeType.Should().Be("text/csv");
        csvAtt.ExtractedText.Should().Contain("188.0");
    }

    [Fact]
    public async Task ExtractRfqScoresAsync_ReturnsVerifiedCandidates_AndNeverWritesToDatabase()
    {
        var dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase("RfqExtractNonPersistence_" + Guid.NewGuid())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        await using var db = new ApplicationDbContext(dbOptions);

        var evalModel = new EvaluationViewModel
        {
            BatchId = 7,
            BatchCode = "BATCH-RFQ-07",
            BatchName = "Aluminum RFQ",
            Status = BatchStatus.Evaluating,
            Criteria = new List<EvaluationCriteriaColumnViewModel>
            {
                new() { CriteriaId = 1, CriteriaCode = "C01", CriteriaName = "Unit Price", CriteriaType = CriteriaType.Cost, Unit = "USD" },
                new() { CriteriaId = 2, CriteriaCode = "C02", CriteriaName = "Quality Score", CriteriaType = CriteriaType.Benefit, Unit = CriteriaUnits.Rating }
            },
            Suppliers = new List<EvaluationSupplierRowViewModel>
            {
                new() { SupplierId = 10, SupplierCode = "SUP01", SupplierName = "Apex Foundry" },
                new() { SupplierId = 20, SupplierCode = "SUP02", SupplierName = "Prime Cast" }
            }
        };

        var parser = new RfqDocumentParser();
        var doc = parser.ParseBytes(BuildXlsxBytes(), "apex_quote.xlsx");
        var copilot = AiCopilotService.CreateOfflineDefault();

        var result = await copilot.ExtractRfqScoresAsync(
            evalModel,
            new[] { doc },
            rawQuoteText: "SUP02 C01: 210.00 | C02: 8.5");

        result.ProcessedDocumentCount.Should().Be(2);
        result.Candidates.Should().Contain(c => c.SupplierCode == "SUP01" && c.CriteriaCode == "C01" && c.ProposedScore == 192.25m);
        result.Candidates.Should().Contain(c => c.SupplierCode == "SUP01" && c.CriteriaCode == "C02" && c.ProposedScore == 9.1m);
        result.Candidates.Should().Contain(c => c.SupplierCode == "SUP02" && c.CriteriaCode == "C01" && c.ProposedScore == 210.00m);

        // Strict human-in-the-loop non-persistence guarantee
        db.EvaluationScores.Count().Should().Be(0);
    }

    [Fact]
    public void RfqDocumentParser_RejectsUnsupportedExtensionAndOversizePayload()
    {
        var parser = new RfqDocumentParser();

        var badExt = () => parser.ParseBytes(Encoding.UTF8.GetBytes("test"), "malware.exe");
        badExt.Should().Throw<BusinessRuleException>().WithMessage("*Unsupported RFQ file format*");

        var oversize = new byte[RfqDocumentParser.MaxFileSizeBytes + 1];
        var tooBig = () => parser.ParseBytes(oversize, "huge.csv");
        tooBig.Should().Throw<BusinessRuleException>().WithMessage("*exceeds the 10 MB*");
    }
}
