using System.Globalization;
using System.Text;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Skriver kvitton till raport/&lt;år&gt;/&lt;månad&gt;/&lt;dag&gt;/report-HH-mm-ss.csv.
/// Resultaten grupperas per rapporterad dag, så varje dags mapp får en renskriven CSV
/// över exakt vad som rapporterades in den dagen.
/// </summary>
public class ReceiptWriter
{
    private readonly string _reportRoot;

    public ReceiptWriter(AppSettings settings) => _reportRoot = AppPaths.ReportDir(settings);

    /// <summary>Returnerar listan av skapade kvittofiler.</summary>
    /// <param name="label">Valfri etikett i filnamnet (t.ex. "kleer") så Jira- och Kleer-kvitton inte krockar.</param>
    public List<string> Write(IEnumerable<ReportResult> results, DateTime runTime, string label = "")
    {
        var created = new List<string>();
        var stamp = runTime.ToString("HH-mm-ss");
        var labelPart = string.IsNullOrWhiteSpace(label) ? "" : "-" + label;

        foreach (var group in results.GroupBy(r => r.Date))
        {
            var day = group.Key;
            var dir = Path.Combine(_reportRoot, day.Year.ToString("D4"), day.Month.ToString("D2"), day.Day.ToString("D2"));
            Directory.CreateDirectory(dir);

            var mode = group.Any(r => r.DryRun) ? "dryrun" : "commit";
            var file = Path.Combine(dir, $"report-{stamp}{labelPart}-{mode}.csv");

            var sb = new StringBuilder();
            sb.AppendLine("Date;Target;Ticket;Project;Activity;Hours;DryRun;Success;Comment;Message");
            foreach (var r in group)
            {
                sb.AppendLine(string.Join(';', new[]
                {
                    r.Date.ToString("yyyy-MM-dd"),
                    Csv(r.Target),
                    Csv(r.Ticket),
                    Csv(r.Project),
                    Csv(r.Activity),
                    r.Hours.ToString("0.##", CultureInfo.InvariantCulture),
                    r.DryRun ? "yes" : "no",
                    r.Success ? "ok" : "FAIL",
                    Csv(r.Comment),
                    Csv(r.Message),
                }));
            }

            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
            created.Add(file);
        }

        return created;
    }

    private static string Csv(string s)
    {
        s ??= "";
        // Ersätt fältseparator och radbrytningar så kvittot förblir en giltig en-rad-per-post-CSV.
        return s.Replace(';', ',').Replace('\r', ' ').Replace('\n', ' ').Trim();
    }
}
