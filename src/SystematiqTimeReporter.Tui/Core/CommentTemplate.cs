using System.Globalization;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Renderar en användardefinierad kommentarmall med platshållare. En TOM mall betyder
/// "använd systemets standardformat" (Jira: CSV-kommentaren, annars titeln; Kleer: den
/// flerradiga <see cref="KleerReportRunner.BuildComment"/>), så beteendet är oförändrat
/// om ingen mall satts.
///
/// Platshållare (gemener):
///   {titel} {kommentar} {jira}/{ärende} {företag}/{kund} {projekt} {aktivitet} {datum} {timmar}
/// Den bokstavliga sekvensen \n i mallen tolkas som radbrytning (så mallar går att skriva
/// på en rad i inställningsdialogen).
/// </summary>
public static class CommentTemplate
{
    /// <summary>Sant om en egen mall angetts (annars ska standardformatet användas).</summary>
    public static bool IsSet(string? template) => !string.IsNullOrWhiteSpace(template);

    public static string Render(string template, TimeEntry e, string? ticket)
    {
        var jira = !string.IsNullOrWhiteSpace(ticket) ? ticket! : (e.AssociatedTicket ?? "");
        return template
            .Replace("\\n", "\n")
            .Replace("{titel}", (e.Description ?? "").Trim())
            .Replace("{kommentar}", (e.JiraComment ?? "").Trim())
            .Replace("{jira}", jira)
            .Replace("{ärende}", jira)
            .Replace("{företag}", (e.CompanyText ?? "").Trim())
            .Replace("{kund}", (e.CompanyText ?? "").Trim())
            .Replace("{projekt}", (e.ProjectText ?? "").Trim())
            .Replace("{aktivitet}", (e.ActivityText ?? "").Trim())
            .Replace("{datum}", e.Date.ToString("yyyy-MM-dd"))
            .Replace("{timmar}", e.Hours.ToString("0.##", CultureInfo.InvariantCulture));
    }
}
