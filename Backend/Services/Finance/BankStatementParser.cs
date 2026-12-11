using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Canvas.Parser;
using iText.Kernel.Pdf.Canvas.Parser.Listener;

namespace ProjectTracker.API.Services.Finance;

/// <summary>What the parser could read off a bank statement. Every field is optional — the user confirms/edits.</summary>
public sealed class ParsedStatement
{
    public string? BankName { get; set; }
    public string? AccountNumber { get; set; }
    public DateTime? StatementDate { get; set; }
    public decimal? ClosingBalance { get; set; }
    public string Format { get; set; } = "";
    public List<string> Notes { get; } = new();
    /// <summary>First ~600 characters of text for the confirmation panel.</summary>
    public string? Snippet { get; set; }
    public bool Succeeded => AccountNumber != null && ClosingBalance != null;
}

/// <summary>
/// Reads account number, statement end date and closing balance from CSV, OFX, XLS/XLSX and PDF statements.
/// CSV/OFX/XLS are structured and parse directly. PDFs go through text extraction and a set of patterns that
/// cover the big SA banks (FNB, Standard Bank, ABSA, Nedbank, Capitec, Investec); when nothing matches the
/// result comes back empty and the user fills it in by hand.
/// </summary>
public static class BankStatementParser
{
    private static readonly CultureInfo Za = CultureInfo.GetCultureInfo("en-ZA");

    public static ParsedStatement Parse(byte[] data, string fileName, string? contentType)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var ct = (contentType ?? "").ToLowerInvariant();
        try
        {
            if (ext == ".ofx" || ext == ".qfx" || ct.Contains("ofx")) return ParseOfx(Encoding.UTF8.GetString(data));
            if (ext == ".csv" || ext == ".txt" || ct.Contains("csv")) return ParseRows(ReadCsv(Encoding.UTF8.GetString(data)), "csv");
            if (ext is ".xls" or ".xlsx" || ct.Contains("excel") || ct.Contains("spreadsheet")) return ParseRows(ReadExcel(data), ext.TrimStart('.'));
            if (ext == ".pdf" || ct.Contains("pdf")) return ParsePdf(data);
            var p = new ParsedStatement { Format = ext.TrimStart('.') }; p.Notes.Add("Unsupported file type — fill the values in by hand."); return p;
        }
        catch (Exception ex)
        {
            var p = new ParsedStatement { Format = ext.TrimStart('.') };
            p.Notes.Add("Could not read the file: " + ex.Message);
            return p;
        }
    }

    /// <summary>
    /// A non-PDF, non-image statement as plain text for Claude: spreadsheets become tab-separated rows (every sheet),
    /// CSV/OFX/TXT are passed through. Capped so a year of transactions still fits comfortably.
    /// </summary>
    public static string ToText(byte[] data, string fileName)
    {
        const int MaxChars = 400_000;
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        string text;
        if (ext is ".xls" or ".xlsx")
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            using var ms = new MemoryStream(data);
            using var reader = ExcelReaderFactory.CreateReader(ms);
            var sb = new StringBuilder();
            do
            {
                sb.Append("## Sheet: ").AppendLine(reader.Name);
                while (reader.Read() && sb.Length < MaxChars)
                {
                    var cells = new string[reader.FieldCount];
                    for (var i = 0; i < reader.FieldCount; i++)
                        cells[i] = reader.GetValue(i) switch { null => "", DateTime dt => dt.ToString("yyyy-MM-dd"), double dbl => dbl.ToString(CultureInfo.InvariantCulture), var v => v.ToString()!.Trim() };
                    if (cells.Any(c => c.Length > 0)) sb.AppendLine(string.Join('\t', cells).TrimEnd('\t'));
                }
            } while (reader.NextResult() && sb.Length < MaxChars);
            text = sb.ToString();
        }
        else text = Encoding.UTF8.GetString(data);
        // Keep the end when cutting: the closing balance is usually at the bottom.
        return text.Length > MaxChars ? text[..(MaxChars / 4)] + "\n…\n" + text[^(MaxChars * 3 / 4)..] : text;
    }

    // ───────── OFX ─────────
    private static ParsedStatement ParseOfx(string text)
    {
        var p = new ParsedStatement { Format = "ofx" };
        string? Tag(string name) { var m = Regex.Match(text, $"<{name}>\\s*([^<\\r\\n]+)", RegexOptions.IgnoreCase); return m.Success ? m.Groups[1].Value.Trim() : null; }
        p.AccountNumber = Digits(Tag("ACCTID"));
        p.BankName = Tag("ORG") ?? Tag("BANKID");
        // LEDGERBAL block: <BALAMT> + <DTASOF>
        var led = Regex.Match(text, "<LEDGERBAL>(.*?)(</LEDGERBAL>|<AVAILBAL>|$)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var block = led.Success ? led.Groups[1].Value : text;
        var bal = Regex.Match(block, "<BALAMT>\\s*([-\\d.,]+)", RegexOptions.IgnoreCase);
        if (bal.Success && TryMoney(bal.Groups[1].Value, out var b)) p.ClosingBalance = b;
        var dt = Regex.Match(block, "<DTASOF>\\s*(\\d{8})", RegexOptions.IgnoreCase);
        if (!dt.Success) dt = Regex.Match(text, "<DTEND>\\s*(\\d{8})", RegexOptions.IgnoreCase);
        if (dt.Success && DateTime.TryParseExact(dt.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) p.StatementDate = d;
        p.Snippet = Snip(text);
        return p;
    }

    // ───────── CSV / Excel (rows) ─────────
    private static List<string[]> ReadCsv(string text)
    {
        var rows = new List<string[]>();
        foreach (var line in text.Split('\n'))
        {
            var l = line.TrimEnd('\r'); if (l.Trim().Length == 0) continue;
            var sep = l.Count(c => c == ';') > l.Count(c => c == ',') ? ';' : l.Contains('\t') && !l.Contains(',') ? '\t' : ',';
            var cells = new List<string>(); var sb = new StringBuilder(); var q = false;
            foreach (var ch in l)
            {
                if (ch == '"') { q = !q; continue; }
                if (ch == sep && !q) { cells.Add(sb.ToString().Trim()); sb.Clear(); } else sb.Append(ch);
            }
            cells.Add(sb.ToString().Trim());
            rows.Add(cells.ToArray());
        }
        return rows;
    }

    private static List<string[]> ReadExcel(byte[] data)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var ms = new MemoryStream(data);
        using var reader = ExcelReaderFactory.CreateReader(ms);
        var rows = new List<string[]>();
        do
        {
            while (reader.Read())
            {
                var cells = new string[reader.FieldCount];
                var any = false;
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var v = reader.GetValue(i);
                    cells[i] = v switch { null => "", DateTime dt => dt.ToString("yyyy-MM-dd"), double dbl => dbl.ToString(CultureInfo.InvariantCulture), _ => v.ToString()!.Trim() };
                    any |= cells[i].Length > 0;
                }
                if (any) rows.Add(cells);
            }
        } while (reader.NextResult() && rows.Count < 5);
        return rows;
    }

    private static ParsedStatement ParseRows(List<string[]> rows, string format)
    {
        var p = new ParsedStatement { Format = format };
        var flat = string.Join("\n", rows.Select(r => string.Join(" ", r)));
        p.Snippet = Snip(flat);
        p.AccountNumber = FindAccount(flat);
        p.BankName = FindBank(flat);

        // Header row = first row with a "balance" cell.
        var hdrIdx = rows.FindIndex(r => r.Any(c => c.Contains("balance", StringComparison.OrdinalIgnoreCase)));
        if (hdrIdx >= 0)
        {
            var hdr = rows[hdrIdx];
            var balCol = Array.FindIndex(hdr, c => c.Contains("balance", StringComparison.OrdinalIgnoreCase));
            var dateCol = Array.FindIndex(hdr, c => c.Contains("date", StringComparison.OrdinalIgnoreCase));
            // Last data row with a parseable balance.
            for (var i = rows.Count - 1; i > hdrIdx; i--)
            {
                var r = rows[i];
                if (balCol < r.Length && TryMoney(r[balCol], out var b))
                {
                    p.ClosingBalance = b;
                    if (dateCol >= 0 && dateCol < r.Length && TryDate(r[dateCol], out var d)) p.StatementDate = d;
                    break;
                }
            }
            if (p.StatementDate == null)
            {
                // Dates may be in a column without "date" in the header: take the latest date in the balance rows.
                DateTime? best = null;
                foreach (var r in rows.Skip(hdrIdx + 1)) foreach (var c in r) if (TryDate(c, out var d) && (best == null || d > best)) best = d;
                p.StatementDate = best;
            }
        }
        else
        {
            var kv = FindClosing(flat); if (kv != null) p.ClosingBalance = kv;
            p.StatementDate = FindEndDate(flat);
        }
        if (p.ClosingBalance == null) p.Notes.Add("No balance column found.");
        return p;
    }

    // ───────── PDF ─────────
    private static ParsedStatement ParsePdf(byte[] data)
    {
        var p = new ParsedStatement { Format = "pdf" };
        var sb = new StringBuilder();
        using (var ms = new MemoryStream(data))
        using (var doc = new PdfDocument(new PdfReader(ms)))
        {
            var pages = Math.Min(doc.GetNumberOfPages(), 12);
            for (var i = 1; i <= pages; i++)
                sb.AppendLine(PdfTextExtractor.GetTextFromPage(doc.GetPage(i), new LocationTextExtractionStrategy()));
        }
        var text = sb.ToString();
        if (text.Trim().Length < 40) { p.Notes.Add("The PDF has no readable text (scanned image) — fill the values in by hand."); return p; }
        p.Snippet = Snip(text);
        p.BankName = FindBank(text);
        p.AccountNumber = FindAccount(text);
        p.ClosingBalance = FindClosing(text);
        p.StatementDate = FindEndDate(text);
        if (p.AccountNumber == null) p.Notes.Add("Account number not found in the PDF.");
        if (p.ClosingBalance == null) p.Notes.Add("Closing balance not found in the PDF.");
        return p;
    }

    // ───────── shared pattern helpers ─────────
    private static string? FindBank(string t)
    {
        foreach (var (pat, name) in new[] { ("first national bank|\\bfnb\\b", "FNB"), ("standard bank", "Standard Bank"), ("\\babsa\\b", "ABSA"), ("nedbank", "Nedbank"), ("capitec", "Capitec"), ("investec", "Investec"), ("african bank", "African Bank"), ("tymebank", "TymeBank"), ("discovery bank", "Discovery Bank"), ("bidvest", "Bidvest Bank") })
            if (Regex.IsMatch(t, pat, RegexOptions.IgnoreCase)) return name;
        return null;
    }

    private static string? FindAccount(string t)
    {
        var pats = new[]
        {
            @"account\s*(?:number|no\.?|nr\.?|#)?\s*[:\-]?\s*(\d[\d \-]{6,}\d)",
            @"acc(?:ount)?\s*no\.?\s*[:\-]?\s*(\d[\d \-]{6,}\d)",
            @"rekening\s*(?:nommer)?\s*[:\-]?\s*(\d[\d \-]{6,}\d)",
            @"\b(\d{9,13})\b\s*(?:cheque|current|savings|business|transmission)",
        };
        foreach (var pat in pats)
        {
            var m = Regex.Match(t, pat, RegexOptions.IgnoreCase);
            if (m.Success) { var d = Digits(m.Groups[1].Value); if (d is { Length: >= 7 and <= 16 }) return d; }
        }
        return null;
    }

    private static decimal? FindClosing(string t)
    {
        var pats = new[]
        {
            @"closing\s+balance\s*[:\-]?\s*(?:R|ZAR)?\s*(-?\(?[\d\s,]+\.\d{2}\)?\s*(?:cr|dr|-)?)",
            @"balance\s+carried\s+forward\s*[:\-]?\s*(?:R|ZAR)?\s*(-?\(?[\d\s,]+\.\d{2}\)?\s*(?:cr|dr|-)?)",
            @"end(?:ing)?\s+balance\s*[:\-]?\s*(?:R|ZAR)?\s*(-?\(?[\d\s,]+\.\d{2}\)?\s*(?:cr|dr|-)?)",
            @"available\s+balance\s*[:\-]?\s*(?:R|ZAR)?\s*(-?\(?[\d\s,]+\.\d{2}\)?\s*(?:cr|dr|-)?)",
            @"balance\s*(?:as\s+at|at)\s+[\d/\-\. a-z]+?\s*[:\-]?\s*(?:R|ZAR)?\s*(-?\(?[\d\s,]+\.\d{2}\)?\s*(?:cr|dr|-)?)",
        };
        foreach (var pat in pats)
        {
            var ms = Regex.Matches(t, pat, RegexOptions.IgnoreCase);
            if (ms.Count > 0 && TryMoney(ms[^1].Groups[1].Value, out var v)) return v;   // last occurrence = end of statement
        }
        return null;
    }

    private static DateTime? FindEndDate(string t)
    {
        var pats = new[]
        {
            @"statement\s+(?:period|date[s]?)\s*[:\-]?\s*.*?(?:to|-|–)\s*(\d{1,2}[ /\-\.](?:\d{1,2}|[a-z]{3,9})[ /\-\.]\d{2,4})",
            @"(?:to|until|ending|end\s+date)\s*[:\-]?\s*(\d{1,2}[ /\-\.](?:\d{1,2}|[a-z]{3,9})[ /\-\.]\d{2,4})",
            @"statement\s+date\s*[:\-]?\s*(\d{1,2}[ /\-\.](?:\d{1,2}|[a-z]{3,9})[ /\-\.]\d{2,4})",
            @"(?:as\s+at|balance\s+at)\s*[:\-]?\s*(\d{1,2}[ /\-\.](?:\d{1,2}|[a-z]{3,9})[ /\-\.]\d{2,4})",
        };
        foreach (var pat in pats)
        {
            var m = Regex.Match(t, pat, RegexOptions.IgnoreCase);
            if (m.Success && TryDate(m.Groups[1].Value, out var d)) return d;
        }
        // Fallback: latest date in the document that is not in the future.
        DateTime? best = null;
        foreach (Match m in Regex.Matches(t, @"\b\d{1,2}[ /\-\.](?:\d{1,2}|[a-z]{3,9})[ /\-\.]\d{2,4}\b", RegexOptions.IgnoreCase))
            if (TryDate(m.Value, out var d) && d <= DateTime.UtcNow.AddDays(1) && (best == null || d > best)) best = d;
        return best;
    }

    private static string? Digits(string? s) => s == null ? null : new string(s.Where(char.IsDigit).ToArray()) is { Length: > 0 } d ? d : null;

    public static bool TryMoney(string? raw, out decimal value)
    {
        value = 0; if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim();
        var neg = s.StartsWith("-") || s.StartsWith("(") || s.EndsWith("-") || Regex.IsMatch(s, @"\bdr\b", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"[^\d.,]", "");
        if (s.Length == 0) return false;
        // 1 234 567.89 / 1,234,567.89 / 1234567,89
        if (s.Count(c => c == ',') == 1 && !s.Contains('.') && s.Split(',')[1].Length == 2) s = s.Replace(',', '.');
        s = s.Replace(",", "");
        if (!decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value)) return false;
        if (neg) value = -Math.Abs(value);
        return true;
    }

    public static bool TryDate(string? raw, out DateTime d)
    {
        d = default; if (string.IsNullOrWhiteSpace(raw)) return false;
        var s = raw.Trim().Replace("  ", " ");
        string[] fmts = { "yyyy-MM-dd", "dd/MM/yyyy", "dd-MM-yyyy", "dd.MM.yyyy", "dd/MM/yy", "dd-MM-yy", "d MMM yyyy", "dd MMM yyyy", "d MMMM yyyy", "dd MMMM yyyy", "d-MMM-yyyy", "dd-MMM-yyyy", "d/MMM/yyyy", "yyyy/MM/dd", "yyyyMMdd", "d MMM yy", "dd MMM yy", "MMM d, yyyy", "yyyy-MM-ddTHH:mm:ss" };
        if (DateTime.TryParseExact(s, fmts, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return true;
        if (DateTime.TryParse(s, Za, DateTimeStyles.None, out d)) return true;
        return false;
    }

    private static string Snip(string t) { var s = Regex.Replace(t, @"[ \t]+", " ").Trim(); return s.Length > 600 ? s[..600] + "…" : s; }
}
