namespace SystematiqTimeReporter.Core;

/// <summary>
/// Orkestrerar tidsrapportering till Kleer. ALLA tider (timmar > 0) ska rapporteras till Kleer –
/// Jira-ärende är frivilligt. Varje rads Kleer-projekt + aktivitet kommer från dess resolverade
/// tilldelning (<see cref="TimeEntry.Kleer"/>, satt av <see cref="KleerAssignments.Apply"/>).
/// Kommentaren inkluderar CSV:ns Företag/Projekt/Aktivitet (+ ev. Jira-ärende) formaterat.
///
/// Validering: en rad kan bara rapporteras om den har BÅDE projekt och aktivitet satt –
/// se <see cref="UnmappedEntries"/>.
/// </summary>
public class KleerReportRunner
{
    private readonly KleerService _kleer;
    private readonly KleerSettings _cfg;
    private readonly FileLogger _log;
    private readonly ReceiptWriter _receipts;

    public KleerReportRunner(KleerService kleer, KleerSettings cfg, FileLogger log, ReceiptWriter receipts)
    {
        _kleer = kleer;
        _cfg = cfg;
        _log = log;
        _receipts = receipts;
    }

    /// <summary>Rapporterbar till Kleer = timmar > 0 (Jira-ärende krävs inte längre).</summary>
    public static bool Reportable(TimeEntry e) => e.Hours > 0;

    public static List<TimeEntry> Filter(IEnumerable<TimeEntry> all, ISet<DateOnly> days)
        => all.Where(e => days.Contains(e.Date) && Reportable(e))
              .OrderBy(e => e.Date).ThenBy(e => e.SourceLine)
              .ToList();

    public static List<TimeEntry> Filter(IEnumerable<TimeEntry> all, DateRange range)
        => all.Where(e => range.Contains(e.Date) && Reportable(e))
              .OrderBy(e => e.Date).ThenBy(e => e.SourceLine)
              .ToList();

    /// <summary>Jira-ärenden (versaler) ur en post – från Jira-kolumnen, annars beskrivningen.</summary>
    public static List<string> TicketsOf(TimeEntry e)
    {
        var t = JiraService.ExtractTickets(e.JiraTicket);
        if (t.Count == 0) t = JiraService.ExtractTickets(e.Description);
        return t;
    }

    /// <summary>Rapporterbara rader i ett urval som saknar komplett Kleer-tilldelning.</summary>
    public static List<TimeEntry> UnmappedEntries(IEnumerable<TimeEntry> scope)
        => scope.Where(Reportable).Where(e => e.Kleer is null || !e.Kleer.IsComplete).ToList();

    /// <summary>Kort läsbar etikett för en rad (datum + beskrivning), för fel-/varningstexter.</summary>
    public static string Label(TimeEntry e)
    {
        var text = !string.IsNullOrWhiteSpace(e.Description) ? e.Description
                 : !string.IsNullOrWhiteSpace(e.JiraComment) ? e.JiraComment
                 : e.CategoryKey;
        if (text.Length > 40) text = text[..37] + "...";
        return $"{e.Date:yyyy-MM-dd} {text}";
    }

    /// <summary>
    /// Bygger den formaterade Kleer-kommentaren:
    ///   &lt;titel&gt; - &lt;kommentar&gt;
    ///   JIRA: &lt;ärende&gt;
    ///   Företag: ...
    ///   Prodjekt: ...
    ///   Aktivitet: ...
    /// </summary>
    public static string BuildComment(TimeEntry e, KleerSettings cfg)
    {
        // Egen mall vinner om satt; annars standardformatet nedan (oförändrat beteende).
        if (CommentTemplate.IsSet(cfg.CommentTemplate))
            return CommentTemplate.Render(cfg.CommentTemplate, e, e.AssociatedTicket);

        var title = (e.Description ?? "").Trim();
        var comment = (e.JiraComment ?? "").Trim();

        // Rad 1: titel/namn följt av kommentaren (hoppa snyggt över tom del).
        var firstLine = title.Length > 0 && comment.Length > 0 ? $"{title} - {comment}"
                      : title.Length > 0 ? title
                      : comment;

        var lines = new List<string>();
        if (firstLine.Length > 0) lines.Add(firstLine);

        if (cfg.IncludeJiraTicketInComment && !string.IsNullOrWhiteSpace(e.AssociatedTicket))
            lines.Add($"JIRA: {e.AssociatedTicket}");

        if (cfg.AddCsvDetailsToComment)
        {
            if (!string.IsNullOrWhiteSpace(e.CompanyText)) lines.Add($"Företag: {e.CompanyText}");
            if (!string.IsNullOrWhiteSpace(e.ProjectText)) lines.Add($"Prodjekt: {e.ProjectText}");
            if (!string.IsNullOrWhiteSpace(e.ActivityText)) lines.Add($"Aktivitet: {e.ActivityText}");
        }

        return string.Join("\n", lines);
    }

    public async Task<ReportRunner.RunOutcome> RunAsync(
        IReadOnlyList<TimeEntry> toReport, string rangeLabel, bool commit, Action<ReportResult>? onResult = null)
    {
        var outcome = new ReportRunner.RunOutcome { DryRun = !commit };
        _log.Info($"=== Kleer-rapportering startad ({(commit ? "SKARPT/COMMIT" : "DRY-RUN")}) {rangeLabel}: {toReport.Count} poster ===");

        foreach (var e in toReport)
        {
            var result = new ReportResult
            {
                Date = e.Date,
                Ticket = e.AssociatedTicket ?? "",
                Hours = e.Hours,
                Comment = BuildComment(e, _cfg),
                Target = "Kleer",
                DryRun = !commit,
            };

            if (!KleerService.TryFormatHours(e.Hours, out var hhmm, out var dec))
            {
                result.Success = false;
                result.Message = $"{e.Hours:0.##}h ger 0 minuter – kan ej rapporteras till Kleer";
                AddResult(outcome, onResult, result);
                continue;
            }

            var map = e.Kleer;
            if (map is null || !map.IsComplete)
            {
                result.Success = false;
                result.Message = "Saknar Kleer-projekt/aktivitet – sätt det per rad eller i Kleer ▸ Projektmappning";
                _log.Warn($"Kleer: {Label(e)} saknar mappning – hoppades över.");
                AddResult(outcome, onResult, result);
                continue;
            }

            result.Project = $"{map.ProjectNumber} {map.ProjectName}".Trim();
            result.Activity = map.ActivityName;

            try
            {
                if (!commit)
                {
                    result.Success = true;
                    result.Message = $"SKULLE rapportera {e.Hours:0.##}h ({hhmm}) → {result.Project} / {map.ActivityName}";
                }
                else
                {
                    var req = new KleerEventRequest
                    {
                        ProjectId = map.ProjectId,
                        ProjectName = map.ProjectName,
                        ProjectNumber = map.ProjectNumber,
                        ClientName = map.ClientName,
                        ActivityId = map.ActivityId,
                        ActivityName = map.ActivityName,
                        Billable = map.Billable,
                        ExternalComment = result.Comment,
                        InternalComment = map.RequiresInternalComment ? result.Comment : null,
                        Date = e.Date,
                        Hhmm = hhmm,
                        Decimal = dec,
                    };
                    var (ok, msg) = await _kleer.CreateEventAsync(req);
                    result.Success = ok;
                    result.Message = ok
                        ? $"Rapporterad {e.Hours:0.##}h ({hhmm}) → {result.Project} / {map.ActivityName}"
                        : msg;
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = ex.Message;
                _log.Error($"Fel vid Kleer {Label(e)}: {ex.Message}");
            }

            _log.Info($"{(result.DryRun ? "[DRY]" : "[LIVE]")} Kleer {Label(e)} {e.Hours:0.##}h -> {result.Message}");
            AddResult(outcome, onResult, result);
        }

        if (outcome.Results.Count > 0)
        {
            outcome.ReceiptFiles.AddRange(_receipts.Write(outcome.Results, DateTime.Now, "kleer"));
            foreach (var f in outcome.ReceiptFiles) _log.Info($"Kleer-kvitto skrivet: {f}");
        }

        _log.Info($"=== Kleer klart: {outcome.SuccessCount} ok, {outcome.FailCount} fel, {outcome.TotalHours:0.##}h ===");
        return outcome;
    }

    private static void AddResult(ReportRunner.RunOutcome outcome, Action<ReportResult>? onResult, ReportResult r)
    {
        outcome.Results.Add(r);
        onResult?.Invoke(r);
    }
}
