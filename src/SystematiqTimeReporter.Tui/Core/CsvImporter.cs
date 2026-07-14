using System.Globalization;
using System.Text;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Läser tidsrapporterings-CSV:n. Filen är en bred Excel-export (semikolon-separerad)
/// där bara rader med ett giltigt datum i datumkolumnen är riktiga tidsposter –
/// övriga kolumner är uppslagstabeller och vecko-/dagssummeringar som ignoreras.
/// </summary>
public class CsvImporter
{
    private readonly CsvSettings _csv;

    public CsvImporter(CsvSettings csv) => _csv = csv;

    static CsvImporter()
    {
        // Krävs för att kunna läsa Windows-1252 (Excel-CSV) på .NET Core.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public class ImportReport
    {
        public List<TimeEntry> Entries { get; } = new();
        public List<string> Warnings { get; } = new();
        public int TotalLines { get; set; }
        public int SkippedLines { get; set; }
        public string FilePath { get; set; } = "";
    }

    public ImportReport Import(string path)
    {
        var report = new ImportReport { FilePath = path };
        if (!File.Exists(path))
            throw new FileNotFoundException($"CSV-filen hittades inte: {path}");

        var sep = string.IsNullOrEmpty(_csv.Separator) ? ';' : _csv.Separator[0];
        var lines = ReadAllLinesSmart(path);
        report.TotalLines = lines.Count;
        if (lines.Count == 0) return report;

        // Bygg index från logiskt namn -> första kolumnindex som matchar headern.
        var header = SplitLine(lines[0], sep);
        var idx = new Dictionary<string, int>();
        foreach (var (logical, headerName) in _csv.ColumnMapping)
        {
            var pos = Array.FindIndex(header, h => h.Trim().Equals(headerName.Trim(), StringComparison.OrdinalIgnoreCase));
            idx[logical] = pos;
            if (pos < 0)
                report.Warnings.Add($"Kolumn '{headerName}' (för '{logical}') hittades inte i headern.");
        }

        if (!idx.TryGetValue("date", out var dateIdx) || dateIdx < 0)
            throw new InvalidOperationException("Hittade ingen datumkolumn enligt columnMapping['date']. Kontrollera settings.json.");

        // Läsbar namn-kolumn kan dela headernamn med id-kolumnen (t.ex. "Prodjekt" finns både som
        // id och som namn). Om namn-kolumnen hamnade på SAMMA index som id-kolumnen, ta nästa träff.
        void ResolveNameAfterId(string nameKey, string idKey)
        {
            if (!idx.TryGetValue(nameKey, out var nameIdx) || !idx.TryGetValue(idKey, out var idColIdx)) return;
            if (nameIdx < 0 || nameIdx != idColIdx) return;
            var headerName = _csv.ColumnMapping[nameKey].Trim();
            for (int j = idColIdx + 1; j < header.Length; j++)
                if (header[j].Trim().Equals(headerName, StringComparison.OrdinalIgnoreCase)) { idx[nameKey] = j; return; }
        }
        ResolveNameAfterId("companyName", "customerId");
        ResolveNameAfterId("projectName", "projectId");
        ResolveNameAfterId("activityName", "activityId");

        for (int i = 1; i < lines.Count; i++)
        {
            var raw = lines[i];
            if (string.IsNullOrWhiteSpace(raw)) { report.SkippedLines++; continue; }

            var f = SplitLine(raw, sep);

            var dateStr = Get(f, dateIdx);
            if (!TryParseDate(dateStr, out var date))
            {
                // Inte en tidspost (tom rad, dagrubrik som "Måndag", summeringsrad osv.)
                report.SkippedLines++;
                continue;
            }

            var entry = new TimeEntry
            {
                Date = date,
                CustomerId = ParseInt(Get(f, idx.GetValueOrDefault("customerId", -1))),
                ProjectId = ParseInt(Get(f, idx.GetValueOrDefault("projectId", -1))),
                ActivityId = ParseInt(Get(f, idx.GetValueOrDefault("activityId", -1))),
                Hours = ParseHours(Get(f, idx.GetValueOrDefault("hours", -1))),
                JiraTicket = Get(f, idx.GetValueOrDefault("jiraTicket", -1)).Trim(),
                Description = Get(f, idx.GetValueOrDefault("description", -1)).Trim(),
                JiraComment = Get(f, idx.GetValueOrDefault("jiraComment", -1)).Trim(),
                // Läsbara Företag/Projekt/Aktivitet-namn – används formaterat i Kleer-kommentaren.
                CompanyText = Get(f, idx.GetValueOrDefault("companyName", -1)).Trim(),
                ProjectText = Get(f, idx.GetValueOrDefault("projectName", -1)).Trim(),
                ActivityText = Get(f, idx.GetValueOrDefault("activityName", -1)).Trim(),
                SourceLine = i + 1,
            };
            report.Entries.Add(entry);
        }

        return report;
    }

    // --- hjälpmetoder -------------------------------------------------------

    private static string Get(string[] fields, int index)
        => (index >= 0 && index < fields.Length) ? fields[index] : "";

    private static string[] SplitLine(string line, char sep)
        => line.Split(sep);

    public static bool TryParseDate(string? s, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        string[] formats = { "yyyy-MM-dd", "yyyy/MM/dd", "d/M/yyyy", "M/d/yyyy", "dd.MM.yyyy" };
        if (DateOnly.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            return true;
        // Sista utväg: kulturtolerant parse (kräver att hela strängen är ett datum)
        if (DateTime.TryParse(s, CultureInfo.GetCultureInfo("sv-SE"), DateTimeStyles.None, out var dt)
            && (s.Contains('-') || s.Contains('/') || s.Contains('.')))
        {
            date = DateOnly.FromDateTime(dt);
            return true;
        }
        return false;
    }

    private static int ParseInt(string s)
        => int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 0;

    public static double ParseHours(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        s = s.Trim().Replace(',', '.');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    /// <summary>Läser filen som UTF-8; faller tillbaka till Windows-1252 om det blir trasiga tecken.</summary>
    private static List<string> ReadAllLinesSmart(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // BOM => UTF-8
        bool hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        try
        {
            var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            var text = strict.GetString(hasBom ? bytes[3..] : bytes);
            return SplitToLines(text);
        }
        catch (DecoderFallbackException)
        {
            var text = Encoding.GetEncoding(1252).GetString(bytes);
            return SplitToLines(text);
        }
    }

    private static List<string> SplitToLines(string text)
        => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
}
