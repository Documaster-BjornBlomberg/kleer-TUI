using System.Globalization;
using SystematiqTimeReporter.Core;

namespace SystematiqTimeReporter.Cli;

/// <summary>Tolkade kommandoradsflaggor.</summary>
public class CliOptions
{
    public string? File { get; set; }
    public string? ConfigPath { get; set; }
    public string? DateSpec { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }
    public string? Month { get; set; }
    public List<string> Tickets { get; } = new();
    public bool Commit { get; set; }
    public bool ListOnly { get; set; }
    /// <summary>Hoppa över Kleer i denna körning (rapportera bara till Jira).</summary>
    public bool NoKleer { get; set; }
    public bool SetToken { get; set; }
    public string? TokenFile { get; set; }
    public bool TestConnection { get; set; }
    public bool TestKleer { get; set; }
    public bool TestJira { get; set; }
    public bool ShowFlex { get; set; }
    public bool ForceTui { get; set; }
    public bool ShowHelp { get; set; }
    public bool ShowVersion { get; set; }
    public List<string> Errors { get; } = new();

    /// <summary>Sant om inga rapporteringsstyrande flaggor angavs (=> starta TUI).</summary>
    public bool IsBare =>
        File is null && DateSpec is null && From is null && To is null && Month is null
        && !Commit && !ListOnly && !SetToken && !TestConnection && !TestKleer && !TestJira && !ShowFlex && !ShowHelp && !ShowVersion;

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            string? Val(string inline)
            {
                if (inline.Length > 0) return inline;               // --key=value
                if (i + 1 < args.Length && !args[i + 1].StartsWith('-')) return args[++i]; // --key value
                return null;
            }

            var (key, inlineVal) = Split(a);
            switch (key)
            {
                case "-h" or "--help": o.ShowHelp = true; break;
                case "--version": o.ShowVersion = true; break;
                case "--commit" or "--apply" or "--skarpt": o.Commit = true; break;
                case "--list" or "--lista": o.ListOnly = true; break;
                case "--no-kleer" or "--utan-kleer": o.NoKleer = true; break;
                case "--set-token": o.SetToken = true; break;
                case "--token-file": o.TokenFile = Val(inlineVal); o.SetToken = true; break;
                case "--test-connection" or "--test" or "--check": o.TestConnection = true; break;
                case "--kleer-test" or "--test-kleer": o.TestKleer = true; break;
                case "--jira-test" or "--test-jira": o.TestJira = true; break;
                case "--flex" or "--oversikt" or "--översikt" or "--overview": o.ShowFlex = true; break;
                case "--tui" or "-i": o.ForceTui = true; break;
                case "-f" or "--file": o.File = Val(inlineVal); break;
                case "--config": o.ConfigPath = Val(inlineVal); break;
                case "-d" or "--date" or "--dag": o.DateSpec = Val(inlineVal); break;
                case "--from" or "--fran": o.From = Val(inlineVal); break;
                case "--to" or "--till": o.To = Val(inlineVal); break;
                case "--month" or "--manad": o.Month = Val(inlineVal); break;
                case "--ticket" or "--arende":
                {
                    var v = Val(inlineVal);
                    if (!string.IsNullOrWhiteSpace(v))
                        o.Tickets.AddRange(v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                            .Select(t => t.ToUpperInvariant()));
                    break;
                }
                default:
                    // Stöd även: time-reporter file="ggg.csv"  och  time-reporter ggg.csv
                    if (key.StartsWith("file") && inlineVal.Length > 0) o.File = inlineVal;
                    else if (!a.StartsWith('-') && o.File is null) o.File = a;
                    else o.Errors.Add($"Okänd flagga: {a}");
                    break;
            }
        }
        return o;
    }

    private static (string key, string inlineVal) Split(string arg)
    {
        var eq = arg.IndexOf('=');
        if (eq < 0) return (arg, "");
        return (arg[..eq], arg[(eq + 1)..].Trim('"'));
    }

    /// <summary>Bygger datumintervall av flaggorna. today=idag används om inget anges men en fil finns.</summary>
    public DateRange? ResolveRange(DateOnly todayLocal, out string? error)
    {
        error = null;
        if (Month is not null)
        {
            if (DateTime.TryParseExact(Month, new[] { "yyyy-MM", "yyyy/MM" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var m))
            {
                var first = new DateOnly(m.Year, m.Month, 1);
                return new DateRange(first, first.AddMonths(1).AddDays(-1));
            }
            error = $"Ogiltig --month (förväntat YYYY-MM): {Month}";
            return null;
        }

        if (From is not null || To is not null)
        {
            if (!CsvImporter.TryParseDate(From, out var f)) { error = $"Ogiltigt --from-datum: {From}"; return null; }
            var t = f;
            if (To is not null && !CsvImporter.TryParseDate(To, out t)) { error = $"Ogiltigt --to-datum: {To}"; return null; }
            if (t < f) (f, t) = (t, f);
            return new DateRange(f, t);
        }

        var spec = DateSpec;
        if (spec is null) return DateRange.Single(todayLocal); // standard: idag
        spec = spec.Trim().ToLowerInvariant();
        switch (spec)
        {
            case "today" or "idag": return DateRange.Single(todayLocal);
            case "yesterday" or "igår" or "igar": return DateRange.Single(todayLocal.AddDays(-1));
            default:
                if (CsvImporter.TryParseDate(spec, out var d)) return DateRange.Single(d);
                error = $"Ogiltigt datum: {DateSpec}";
                return null;
        }
    }
}
