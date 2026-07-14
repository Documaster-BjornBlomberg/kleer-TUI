namespace SystematiqTimeReporter.Core;

/// <summary>Inkluderande datumintervall för vilka poster som ska rapporteras.</summary>
public readonly record struct DateRange(DateOnly From, DateOnly To)
{
    public static DateRange Single(DateOnly d) => new(d, d);
    public bool Contains(DateOnly d) => d >= From && d <= To;
    public override string ToString() => From == To ? From.ToString("yyyy-MM-dd") : $"{From:yyyy-MM-dd} – {To:yyyy-MM-dd}";
}

/// <summary>
/// Orkestrerar inrapporteringen: filtrerar poster på datum, anropar Jira enligt
/// updateMode/addMode, skriver kvitton och loggar. Standardläge är dry-run.
/// </summary>
public class ReportRunner
{
    private readonly JiraService _jira;
    private readonly JiraSettings _cfg;
    private readonly FileLogger _log;
    private readonly ReceiptWriter _receipts;

    public ReportRunner(JiraService jira, JiraSettings cfg, FileLogger log, ReceiptWriter receipts)
    {
        _jira = jira;
        _cfg = cfg;
        _log = log;
        _receipts = receipts;
    }

    /// <summary>Effektivt ärende: resolverat (AssociatedTicket) om satt, annars ur CSV-fälten.</summary>
    private static List<string> EffectiveTickets(TimeEntry e)
    {
        if (!string.IsNullOrWhiteSpace(e.AssociatedTicket)) return new() { e.AssociatedTicket! };
        var t = JiraService.ExtractTickets(e.JiraTicket);
        if (t.Count == 0) t = JiraService.ExtractTickets(e.Description);
        return t;
    }

    private static bool Reportable(TimeEntry e)
        => EffectiveTickets(e).Count > 0 && (e.Hours > 0 || !string.IsNullOrWhiteSpace(e.JiraComment));

    public static List<TimeEntry> Filter(IEnumerable<TimeEntry> all, DateRange range)
        => all.Where(e => range.Contains(e.Date) && Reportable(e))
              .OrderBy(e => e.Date).ThenBy(e => e.SourceLine)
              .ToList();

    /// <summary>Filtrera på en uppsättning (godtyckliga) dagar – används av TUI vid markering.</summary>
    public static List<TimeEntry> Filter(IEnumerable<TimeEntry> all, ISet<DateOnly> days)
        => all.Where(e => days.Contains(e.Date) && Reportable(e))
              .OrderBy(e => e.Date).ThenBy(e => e.SourceLine)
              .ToList();

    public class RunOutcome
    {
        public List<ReportResult> Results { get; } = new();
        public List<string> ReceiptFiles { get; } = new();
        public bool DryRun { get; set; }
        public int SuccessCount => Results.Count(r => r.Success);
        public int FailCount => Results.Count(r => !r.Success);
        public double TotalHours => Results.Where(r => r.Success).Sum(r => r.Hours);
    }

    public async Task<RunOutcome> RunAsync(IReadOnlyList<TimeEntry> toReport, string rangeLabel, bool commit, Action<ReportResult>? onResult = null)
    {
        var outcome = new RunOutcome { DryRun = !commit };

        _log.Info($"=== Rapportering startad ({(commit ? "SKARPT/COMMIT" : "DRY-RUN")}) {rangeLabel}: {toReport.Count} poster ===");

        foreach (var e in toReport)
        {
            var tickets = EffectiveTickets(e);
            if (tickets.Count == 0)
            {
                // Posten har ett Jira-värde men inget giltigt ärende kunde tolkas – gör det synligt.
                var bad = new ReportResult
                {
                    Date = e.Date, Ticket = e.JiraTicket, Hours = e.Hours, Comment = "", DryRun = !commit,
                    Success = false,
                    Message = $"Kunde inte tolka ett Jira-ärende ur '{e.JiraTicket}' (rad {e.SourceLine}) – hoppades över",
                };
                _log.Warn($"{e.Date:yyyy-MM-dd} rad {e.SourceLine}: inget giltigt Jira-ärende i '{e.JiraTicket}'");
                outcome.Results.Add(bad);
                onResult?.Invoke(bad);
                continue;
            }

            var seconds = (int)Math.Round(e.Hours * 3600);

            foreach (var ticket in tickets)
            {
                var comment = CommentTemplate.IsSet(_cfg.CommentTemplate)
                    ? CommentTemplate.Render(_cfg.CommentTemplate, e, ticket)
                    : (!string.IsNullOrWhiteSpace(e.JiraComment) ? e.JiraComment : e.Description);

                var result = new ReportResult
                {
                    Date = e.Date,
                    Ticket = ticket,
                    Hours = e.Hours,
                    Comment = comment,
                    DryRun = !commit,
                };

                try
                {
                    if (!commit)
                    {
                        // Dry-run: läs (säker GET) nuvarande värde för en korrekt förhandsvisning.
                        var current = _cfg.AddMode ? await _jira.GetCurrentSecondsAsync(ticket) : 0;
                        var projected = _cfg.AddMode ? current + seconds : seconds;
                        result.Success = true;
                        result.Message = _cfg.UpdateMode.Equals("customField", StringComparison.OrdinalIgnoreCase)
                            ? $"SKULLE sätta {_cfg.CustomFieldId} = {projected / 3600.0:0.##}h ({(_cfg.AddMode ? $"{current / 3600.0:0.##}h + {e.Hours:0.##}h" : $"{e.Hours:0.##}h")})"
                              + (_cfg.AddCommentFromCsv && !string.IsNullOrWhiteSpace(comment) ? " + kommentar" : "")
                            : $"SKULLE logga {e.Hours:0.##}h" + (string.IsNullOrWhiteSpace(comment) ? "" : " + kommentar");
                    }
                    else
                    {
                        result.Success = await CommitAsync(ticket, seconds, comment, e.Date);
                        result.Message = result.Success ? "Rapporterad" : "Misslyckades (se logg)";
                    }
                }
                catch (Exception ex)
                {
                    result.Success = false;
                    result.Message = ex.Message;
                    _log.Error($"Fel vid {ticket} ({e.Date:yyyy-MM-dd}): {ex.Message}");
                }

                _log.Info($"{(result.DryRun ? "[DRY]" : "[LIVE]")} {e.Date:yyyy-MM-dd} {ticket} {e.Hours:0.##}h -> {result.Message}");
                outcome.Results.Add(result);
                onResult?.Invoke(result);
            }
        }

        if (outcome.Results.Count > 0)
        {
            outcome.ReceiptFiles.AddRange(_receipts.Write(outcome.Results, DateTime.Now));
            foreach (var f in outcome.ReceiptFiles) _log.Info($"Kvitto skrivet: {f}");
        }

        _log.Info($"=== Klart: {outcome.SuccessCount} ok, {outcome.FailCount} fel, {outcome.TotalHours:0.##}h ===");
        return outcome;
    }

    private async Task<bool> CommitAsync(string ticket, int seconds, string comment, DateOnly date)
    {
        bool ok = true;
        switch (_cfg.UpdateMode.ToLowerInvariant())
        {
            case "customfield":
                var current = _cfg.AddMode ? await _jira.GetCurrentSecondsAsync(ticket) : 0;
                ok &= await _jira.UpdateCustomFieldAsync(ticket, current + seconds);
                if (_cfg.AddCommentFromCsv && ok) ok &= await _jira.AddCommentAsync(ticket, comment);
                break;

            case "timespent":
                if (_cfg.UpdateTimeField)
                {
                    var cur = _cfg.AddMode ? await _jira.GetCurrentSecondsAsync(ticket) : 0;
                    ok &= await _jira.UpdateTimeSpentAsync(ticket, cur + seconds);
                }
                ok &= await _jira.LogWorkAsync(ticket, seconds, comment, date);
                break;

            default:
                _log.Warn($"Okänt updateMode '{_cfg.UpdateMode}', faller tillbaka till customField.");
                var c2 = _cfg.AddMode ? await _jira.GetCurrentSecondsAsync(ticket) : 0;
                ok &= await _jira.UpdateCustomFieldAsync(ticket, c2 + seconds);
                if (_cfg.AddCommentFromCsv && ok) ok &= await _jira.AddCommentAsync(ticket, comment);
                break;
        }
        return ok;
    }
}
