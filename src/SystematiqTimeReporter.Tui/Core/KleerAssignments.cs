namespace SystematiqTimeReporter.Core;

/// <summary>
/// Resolverar varje tidsposts effektiva Jira-ärende och Kleer-tilldelning ur inställningarna:
///   • Rad med eget CSV-ärende → ärendet self + <see cref="KleerSettings.TicketMappings"/>[ärende].
///   • Rad utan ärende        → kategori-mappning (<see cref="KleerSettings.CategoryMappings"/>[CategoryKey]),
///                              som även kan bära ett associerat ärende att återanvända.
/// Körs efter inläsning och efter varje redigering (skapa/sök/sätt-mappning).
/// </summary>
public static class KleerAssignments
{
    public static void Apply(IEnumerable<TimeEntry> entries, KleerSettings cfg)
    {
        foreach (var e in entries)
        {
            var csvTickets = JiraService.ExtractTickets(e.JiraTicket);
            if (csvTickets.Count == 0) csvTickets = JiraService.ExtractTickets(e.Description);

            if (csvTickets.Count > 0)
            {
                var ticket = csvTickets[0].ToUpperInvariant();
                e.AssociatedTicket = ticket;
                e.Kleer = cfg.TicketMappings.TryGetValue(ticket, out var m) && m.IsComplete ? m : null;
            }
            else
            {
                cfg.CategoryMappings.TryGetValue(e.CategoryKey, out var cat);
                e.AssociatedTicket = string.IsNullOrWhiteSpace(cat?.AssociatedTicket)
                    ? null
                    : cat!.AssociatedTicket.ToUpperInvariant();
                e.Kleer = (cat is not null && cat.IsComplete) ? cat : null;
            }
        }
    }

    /// <summary>Hämtar (eller skapar) kategori-mappningen för en rad utan eget CSV-ärende.</summary>
    public static KleerTicketMapping CategoryMappingFor(TimeEntry e, KleerSettings cfg)
    {
        if (!cfg.CategoryMappings.TryGetValue(e.CategoryKey, out var m))
        {
            m = new KleerTicketMapping();
            cfg.CategoryMappings[e.CategoryKey] = m;
        }
        return m;
    }
}
