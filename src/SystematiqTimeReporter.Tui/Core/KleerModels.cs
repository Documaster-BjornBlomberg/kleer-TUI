using System.Text.Json.Serialization;

namespace SystematiqTimeReporter.Core;

// ---------------------------------------------------------------------------
//  Datamodell för Kleers tidsportal (web2). Hämtas ur _secure-loadern:
//    projectAbsencePickerItems  -> projekt (type=="project")
//    activityPickerItems        -> aktiviteter
//  Picker-objektet cachas till disk (JSON) så mappningsdialogen funkar offline.
// ---------------------------------------------------------------------------

/// <summary>Ett Kleer-projekt ur picker-listan.</summary>
public class KleerProject
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("number")] public string Number { get; set; } = "";
    [JsonPropertyName("clientName")] public string ClientName { get; set; } = "";

    /// <summary>Sant = alla aktiviteter tillåtna; annars begränsat till <see cref="ActivityIds"/>.</summary>
    [JsonPropertyName("allActivities")] public bool AllActivities { get; set; }

    /// <summary>Tillåtna aktivitets-id för projektet (tom + !AllActivities tolkas som "alla").</summary>
    [JsonPropertyName("activityIds")] public List<string> ActivityIds { get; set; } = new();

    [JsonIgnore]
    public string Display => string.IsNullOrEmpty(ClientName)
        ? $"{Number,3}  {Name}  (internt)"
        : $"{Number,3}  {Name}  — {ClientName}";
}

/// <summary>En Kleer-aktivitet ur picker-listan.</summary>
public class KleerActivity
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("billable")] public bool Billable { get; set; } = true;
    [JsonPropertyName("requiredFields")] public List<string> RequiredFields { get; set; } = new();

    [JsonIgnore]
    public bool RequiresInternalComment =>
        RequiredFields.Any(f => f.Equals("InternalComment", StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public string Display => Billable ? Name : $"{Name}  [ej fakt.]";
}

/// <summary>Hela picker-datan (projekt + aktiviteter) från Kleer.</summary>
public class KleerPicker
{
    [JsonPropertyName("projects")] public List<KleerProject> Projects { get; set; } = new();
    [JsonPropertyName("activities")] public List<KleerActivity> Activities { get; set; } = new();

    public KleerActivity? FindActivity(string id)
        => Activities.FirstOrDefault(a => a.Id == id);

    public KleerProject? FindProject(long id)
        => Projects.FirstOrDefault(p => p.Id == id);

    /// <summary>Aktiviteter som är tillåtna för ett projekt (alla om AllActivities eller tom lista).</summary>
    public List<KleerActivity> ActivitiesFor(KleerProject p)
        => (p.AllActivities || p.ActivityIds.Count == 0)
            ? Activities
            : Activities.Where(a => p.ActivityIds.Contains(a.Id)).ToList();
}

/// <summary>En tidpost som ska skapas i Kleer (motsvarar createEvents-bodyn).</summary>
public class KleerEventRequest
{
    public long ProjectId { get; set; }
    public string ProjectName { get; set; } = "";
    public string ProjectNumber { get; set; } = "";
    public string ClientName { get; set; } = "";
    public string ActivityId { get; set; } = "";
    public string ActivityName { get; set; } = "";
    public bool Billable { get; set; } = true;
    public string ExternalComment { get; set; } = "";
    public string? InternalComment { get; set; }
    public DateOnly Date { get; set; }
    public string Hhmm { get; set; } = "";
    public string Decimal { get; set; } = "";
}

/// <summary>Kastas när varken giltig cookie eller e-post/lösenord ger en Kleer-session.</summary>
public class KleerAuthException : Exception
{
    public KleerAuthException(string message) : base(message) { }
}

// ---------------------------------------------------------------------------
//  Flex-/tidsöversikt (hämtas ur vecko-loadern i Kleers web2-backend).
// ---------------------------------------------------------------------------

/// <summary>En dag med schemalagd (förväntad) och inrapporterad tid.</summary>
public class KleerDay
{
    public DateOnly Date { get; set; }
    public double Scheduled { get; set; }   // scheduledHours (förväntat)
    public double Reported { get; set; }     // Σ totalHours (inrapporterat, inkl. frånvaro)
}

/// <summary>Rådata för en vecka ur vecko-loadern.</summary>
public class KleerWeekData
{
    public int IsoYear { get; set; }
    public int IsoWeek { get; set; }
    public List<KleerDay> Days { get; set; } = new();
    public string CompTime { get; set; } = "";   // "Comp time"-widgeten (löpande flex-/kompsaldo)
}

/// <summary>Sammanställd översikt som visas vid appstart.</summary>
public class KleerOverview
{
    public DateOnly Today { get; set; }

    /// <summary>Löpande flex-/kompsaldo enligt Kleer ("Comp time"), formaterat.</summary>
    public string TotalFlex { get; set; } = "";

    // Året hittills: färdiga månader (fullt) + denna månad hittills (exkl. idag om tomt).
    public double YearReported { get; set; }
    public double YearExpected { get; set; }
    public double YearFlex => YearReported - YearExpected;

    // "Hittills" = dagar t.o.m. idag, men dagens dag räknas bara med om något rapporterats idag.
    // Flex = inrapporterat hittills − förväntat hittills (så framtida bokad frånvaro inte snedvrider).
    public double WeekReportedElapsed { get; set; }
    public double WeekExpectedElapsed { get; set; }
    public double WeekFlex => WeekReportedElapsed - WeekExpectedElapsed;

    public double MonthReportedElapsed { get; set; }
    public double MonthExpectedElapsed { get; set; }
    public double MonthFlex => MonthReportedElapsed - MonthExpectedElapsed;

    // Totalt för hela månaden (för "inrapporterat X av förväntat Y").
    public double MonthReportedFull { get; set; }
    public double MonthExpectedFull { get; set; }

    public bool TodayReported { get; set; }
}
