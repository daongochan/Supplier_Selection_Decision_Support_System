using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Http;
using SupplierSelectionDSS.Exceptions;
using SupplierSelectionDSS.Models;

namespace SupplierSelectionDSS.Services;

public partial class RfqDocumentParser
{
    public const long MaxFileSizeBytes = 10 * 1024 * 1024;
    public const int MaxFilesPerRequest = 10;

    private static readonly Dictionary<string, string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".csv"] = "text/csv",
        [".tsv"] = "text/plain",
        [".txt"] = "text/plain",
        [".md"] = "text/plain"
    };

    public async Task<AiDocumentAttachment> ParseFormFileAsync(
        IFormFile file,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);

        var fileName = Path.GetFileName(file.FileName ?? string.Empty);
        if (file.Length <= 0)
        {
            throw new BusinessRuleException($"Uploaded file '{fileName}' is empty.");
        }

        if (file.Length > MaxFileSizeBytes)
        {
            throw new BusinessRuleException($"File '{fileName}' exceeds the 10 MB size limit.");
        }

        await using var ms = new MemoryStream((int)Math.Min(file.Length, MaxFileSizeBytes));
        await file.CopyToAsync(ms, cancellationToken);
        return ParseBytes(ms.ToArray(), fileName);
    }

    public AiDocumentAttachment ParseBytes(byte[] bytes, string fileName)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var safeName = Path.GetFileName(fileName ?? string.Empty);
        var ext = Path.GetExtension(safeName).ToLowerInvariant();
        if (!AllowedMimeTypes.TryGetValue(ext, out var mimeType))
        {
            throw new BusinessRuleException(
                $"Unsupported RFQ file format '{ext}'. Allowed formats: .pdf, .xlsx, .docx, .csv, .tsv, .txt, .md.");
        }

        if (bytes.Length == 0)
        {
            throw new BusinessRuleException($"File '{safeName}' contains no data.");
        }

        if (bytes.Length > MaxFileSizeBytes)
        {
            throw new BusinessRuleException($"File '{safeName}' exceeds the 10 MB limit.");
        }

        var extractedText = ext switch
        {
            ".pdf" => ExtractPdfText(bytes),
            ".xlsx" => ExtractXlsxText(bytes),
            ".docx" => ExtractDocxText(bytes),
            _ => Encoding.UTF8.GetString(bytes)
        };

        return new AiDocumentAttachment
        {
            FileName = safeName,
            MimeType = mimeType,
            RawBytes = bytes,
            ExtractedText = extractedText.Trim()
        };
    }

    private static string ExtractXlsxText(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        using var wb = new XLWorkbook(ms);
        var sb = new StringBuilder();

        foreach (var ws in wb.Worksheets)
        {
            var range = ws.RangeUsed();
            if (range == null)
            {
                continue;
            }

            var firstRow = range.FirstRow().RowNumber();
            var lastRow = range.LastRow().RowNumber();
            var firstCol = range.FirstColumn().ColumnNumber();
            var lastCol = range.LastColumn().ColumnNumber();

            for (var r = firstRow; r <= lastRow; r++)
            {
                var rowVals = new List<string>(lastCol - firstCol + 1);
                var hasNonEmpty = false;
                for (var c = firstCol; c <= lastCol; c++)
                {
                    var cell = ws.Cell(r, c);
                    var val = cell.Value.IsNumber
                        ? cell.GetDouble().ToString("0.########", System.Globalization.CultureInfo.InvariantCulture)
                        : cell.GetFormattedString(System.Globalization.CultureInfo.InvariantCulture).Trim();
                    if (!string.IsNullOrEmpty(val))
                    {
                        hasNonEmpty = true;
                    }
                    rowVals.Add(val);
                }

                if (hasNonEmpty)
                {
                    sb.AppendLine(string.Join("\t", rowVals));
                }
            }
        }

        return sb.ToString();
    }

    private static string ExtractDocxText(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);
        var docEntry = zip.GetEntry("word/document.xml")
            ?? throw new BusinessRuleException("DOCX archive does not contain word/document.xml.");

        using var entryStream = docEntry.Open();
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null
        };
        using var reader = XmlReader.Create(entryStream, settings);

        var sb = new StringBuilder();
        var paragraphText = new StringBuilder();
        var inTableRow = false;
        var cellItems = new List<string>();
        var currentCell = new StringBuilder();

        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (reader.LocalName == "tr")
                {
                    inTableRow = true;
                    cellItems.Clear();
                }
                else if (reader.LocalName == "tc" && inTableRow)
                {
                    currentCell.Clear();
                }
                else if (reader.LocalName == "t")
                {
                    var text = reader.ReadElementContentAsString();
                    if (inTableRow)
                    {
                        currentCell.Append(text);
                    }
                    else
                    {
                        paragraphText.Append(text);
                    }
                }
                else if (reader.LocalName == "tab")
                {
                    if (inTableRow) currentCell.Append(' ');
                    else paragraphText.Append('\t');
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "tc" && inTableRow)
                {
                    cellItems.Add(currentCell.ToString().Trim());
                }
                else if (reader.LocalName == "tr" && inTableRow)
                {
                    if (cellItems.Any(c => !string.IsNullOrEmpty(c)))
                    {
                        sb.AppendLine(string.Join("\t", cellItems));
                    }
                    inTableRow = false;
                }
                else if (reader.LocalName == "p" && !inTableRow)
                {
                    var line = paragraphText.ToString().Trim();
                    if (!string.IsNullOrEmpty(line))
                    {
                        sb.AppendLine(line);
                    }
                    paragraphText.Clear();
                }
            }
        }

        return sb.ToString();
    }

    public static string ExtractPdfText(byte[] pdfBytes)
    {
        var latin1 = Encoding.Latin1.GetString(pdfBytes);
        var sb = new StringBuilder();

        // Check top-level PDF text fragments and FlateDecode / uncompressed stream blocks
        var idx = 0;
        while (idx < latin1.Length)
        {
            var streamStart = latin1.IndexOf("stream", idx, StringComparison.Ordinal);
            if (streamStart < 0)
            {
                break;
            }

            // Look back up to 280 chars for stream dictionary to check /FlateDecode
            var dictStart = Math.Max(0, streamStart - 280);
            var dictSlice = latin1[dictStart..streamStart];
            var isFlate = dictSlice.Contains("/FlateDecode", StringComparison.OrdinalIgnoreCase);

            var dataStart = streamStart + "stream".Length;
            if (dataStart < latin1.Length && latin1[dataStart] == '\r') dataStart++;
            if (dataStart < latin1.Length && latin1[dataStart] == '\n') dataStart++;

            var endStream = latin1.IndexOf("endstream", dataStart, StringComparison.Ordinal);
            if (endStream < 0)
            {
                break;
            }

            var rawLength = endStream - dataStart;
            if (rawLength > 0 && rawLength < MaxFileSizeBytes)
            {
                var rawChunk = new byte[rawLength];
                Array.Copy(pdfBytes, dataStart, rawChunk, 0, rawLength);

                string? contentText = null;
                if (isFlate)
                {
                    contentText = TryDecompressFlate(rawChunk);
                }
                else
                {
                    contentText = Encoding.Latin1.GetString(rawChunk);
                }

                if (!string.IsNullOrEmpty(contentText))
                {
                    ExtractPdfTextOperators(contentText, sb);
                }
            }

            idx = endStream + "endstream".Length;
        }

        // Fallback if inline BT...ET appeared outside stream boundaries
        if (sb.Length == 0)
        {
            ExtractPdfTextOperators(latin1, sb);
        }

        return sb.ToString();
    }

    private static string? TryDecompressFlate(byte[] raw)
    {
        // Trim trailing CR/LF before endstream if present
        var len = raw.Length;
        while (len > 0 && (raw[len - 1] == '\r' || raw[len - 1] == '\n'))
        {
            len--;
        }

        if (len < 2)
        {
            return null;
        }

        try
        {
            using var ms = new MemoryStream(raw, 0, len, writable: false);
            using var z = new ZLibStream(ms, CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            z.CopyTo(outMs);
            return Encoding.Latin1.GetString(outMs.ToArray());
        }
        catch
        {
            try
            {
                // Raw deflate fallback (skipping 2-byte zlib header if needed)
                var offset = len > 2 ? 2 : 0;
                using var ms = new MemoryStream(raw, offset, len - offset, writable: false);
                using var df = new DeflateStream(ms, CompressionMode.Decompress);
                using var outMs = new MemoryStream();
                df.CopyTo(outMs);
                return Encoding.Latin1.GetString(outMs.ToArray());
            }
            catch
            {
                return null;
            }
        }
    }

    private static void ExtractPdfTextOperators(string streamText, StringBuilder output)
    {
        if (!streamText.Contains("Tj", StringComparison.Ordinal) &&
            !streamText.Contains("TJ", StringComparison.Ordinal))
        {
            return;
        }

        var tokenMatches = PdfTextTokenRegex().Matches(streamText);
        if (tokenMatches.Count == 0)
        {
            return;
        }

        var lineBuf = new StringBuilder();
        foreach (Match match in tokenMatches)
        {
            var token = match.Value;
            if (token == "T*" || token == "Td" || token == "TD" || token == "ET")
            {
                var flush = lineBuf.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(flush))
                {
                    output.AppendLine(flush);
                }
                lineBuf.Clear();
                continue;
            }

            if (token.StartsWith('(') && token.EndsWith(')'))
            {
                lineBuf.Append(UnescapePdfLiteral(token[1..^1]));
            }
            else if (token.StartsWith('<') && token.EndsWith('>'))
            {
                lineBuf.Append(DecodePdfHex(token[1..^1]));
            }
        }

        var tail = lineBuf.ToString().Trim();
        if (!string.IsNullOrWhiteSpace(tail))
        {
            output.AppendLine(tail);
        }
    }

    private static string UnescapePdfLiteral(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length)
            {
                i++;
                switch (raw[i])
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '\\': sb.Append('\\'); break;
                    case '(': sb.Append('('); break;
                    case ')': sb.Append(')'); break;
                    default: sb.Append(raw[i]); break;
                }
            }
            else
            {
                sb.Append(raw[i]);
            }
        }
        return sb.ToString();
    }

    private static string DecodePdfHex(string hex)
    {
        var cleaned = new string(hex.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length < 2)
        {
            return string.Empty;
        }

        if (cleaned.Length % 2 == 1)
        {
            cleaned += "0";
        }

        try
        {
            var bytes = Convert.FromHexString(cleaned);
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
            }

            var sb = new StringBuilder(bytes.Length);
            foreach (var b in bytes)
            {
                if (b >= 32 && b < 127)
                {
                    sb.Append((char)b);
                }
            }
            return sb.ToString();
        }
        catch
        {
            return string.Empty;
        }
    }

    [GeneratedRegex(@"\((?:\\.|[^\\)])*\)|<[0-9A-Fa-f\s]+>|\bT\*|\bTD\b|\bTd\b|\bET\b", RegexOptions.CultureInvariant)]
    private static partial Regex PdfTextTokenRegex();
}
