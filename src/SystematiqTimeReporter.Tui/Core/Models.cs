using System.Text.Json.Serialization;

namespace SystematiqTimeReporter.Core;

/// <summary>En inläst tidspost från CSV-filen (endast rader med giltigt datum).</summary>
public class TimeEntry
{
    public DateOnly Date { get; set; }
    public int CustomerId { get; set; }
    public int ProjectId { get; set; }
    public int ActivityId { get; set; }
    public double Hours { get; set; }
    public string JiraTicket { get; set; } = "";
    public string Description { get; set; } = "";
    public string JiraComment { get; set; } = "";

    /// <summary>Råtext ur CSV:ns Företag-/Projekt-/Aktivitet-kolumner (för Kleer-kommentaren).</summary>
    public string CompanyText { get; set; } = "";
    public string ProjectText { get; set; } = "";
    public string ActivityText { get; set; } = "";

    /// <summary>Radnummer i källfilen (1-baserat), för loggning/spårbarhet.</summary>
    public int SourceLine { get; set; }

    public bool HasJiraTicket => !string.IsNullOrWhiteSpace(JiraTicket);

    // --- In-memory (sätts av KleerAssignments.Apply, sparas inte i CSV) ------

    /// <summary>Effektivt Jira-ärende: CSV-ärendet om det finns, annars kategorins associerade ärende.</summary>
    public string? AssociatedTicket { get; set; }

    /// <summary>Resolverad Kleer-tilldelning (ur ticket- eller kategori-mappning).</summary>
    public KleerTicketMapping? Kleer { get; set; }

    /// <summary>
    /// Kategori-nyckel för rader utan eget CSV-ärende: läsbara Företag|Projekt|Aktivitet (gemener).
    /// Faller tillbaka på beskrivningen om alla tre är tomma.
    /// </summary>
    public string CategoryKey
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CompanyText)
                && string.IsNullOrWhiteSpace(ProjectText)
                && string.IsNullOrWhiteSpace(ActivityText))
                return ("desc:" + Description).Trim().ToLowerInvariant();
            return $"{CompanyText}|{ProjectText}|{ActivityText}".Trim().ToLowerInvariant();
        }
    }
}

/// <summary>Resultat av ett rapporteringsförsök (Jira eller Kleer).</summary>
public class ReportResult
{
    public DateOnly Date { get; set; }
    public string Ticket { get; set; } = "";
    public double Hours { get; set; }
    public string Comment { get; set; } = "";
    public bool Success { get; set; }
    public bool DryRun { get; set; }
    public string Message { get; set; } = "";

    /// <summary>"Jira" eller "Kleer" – vilket system posten rapporterades till.</summary>
    public string Target { get; set; } = "Jira";

    /// <summary>För Kleer: projekt resp. aktivitet posten bokfördes på (annars tomt).</summary>
    public string Project { get; set; } = "";
    public string Activity { get; set; } = "";
}

// ---------------------------------------------------------------------------
//  Inställningsmodell (sparas i settings.json — innehåller INGA hemligheter).
// ---------------------------------------------------------------------------

public class AppSettings
{
    [JsonPropertyName("jira")]
    public JiraSettings Jira { get; set; } = new();

    [JsonPropertyName("kleer")]
    public KleerSettings Kleer { get; set; } = new();

    [JsonPropertyName("csv")]
    public CsvSettings Csv { get; set; } = new();

    [JsonPropertyName("paths")]
    public PathSettings Paths { get; set; } = new();

    /// <summary>Mål (target) i Windows Credential Manager där API-token lagras.</summary>
    [JsonPropertyName("credentialTarget")]
    public string CredentialTarget { get; set; } = "SystematiqTimeReporter:Jira";

    /// <summary>Senast använda CSV-fil (förifylls i TUI/CLI).</summary>
    [JsonPropertyName("defaultCsvFile")]
    public string DefaultCsvFile { get; set; } = "";

    /// <summary>Valt TUI-tema (namn enligt AppTheme.All). Standard: mörkt.</summary>
    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "Mörk";
}

public class JiraSettings
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("baseUrl")]
    public string BaseUrl { get; set; } = "https://your-domain.atlassian.net";

    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    /// <summary>customField | timeSpent | storyPoints</summary>
    [JsonPropertyName("updateMode")]
    public string UpdateMode { get; set; } = "customField";

    /// <summary>true = addera ovanpå befintligt värde, false = ersätt.</summary>
    [JsonPropertyName("addMode")]
    public bool AddMode { get; set; } = true;

    [JsonPropertyName("updateTimeField")]
    public bool UpdateTimeField { get; set; } = false;

    [JsonPropertyName("customFieldId")]
    public string CustomFieldId { get; set; } = "customfield_10057";

    [JsonPropertyName("timeEstimateField")]
    public string TimeEstimateField { get; set; } = "customfield_10049";

    [JsonPropertyName("projectKey")]
    public string ProjectKey { get; set; } = "CA";

    [JsonPropertyName("issueType")]
    public string IssueType { get; set; } = "Task";

    [JsonPropertyName("addCommentFromCsv")]
    public bool AddCommentFromCsv { get; set; } = true;

    /// <summary>
    /// Egen mall för Jira-kommentaren. TOM = standard (CSV-kommentaren, annars titeln).
    /// Platshållare: {titel} {kommentar} {jira} {företag} {projekt} {aktivitet} {datum} {timmar}. \n = radbrytning.
    /// </summary>
    [JsonPropertyName("commentTemplate")]
    public string CommentTemplate { get; set; } = "";

    /// <summary>Förvalt projekt i "Skapa Jira-ärende"-dialogen.</summary>
    [JsonPropertyName("defaultCreateProjectKey")]
    public string DefaultCreateProjectKey { get; set; } = "CIP";

    /// <summary>Förvald ärendetyp i "Skapa Jira-ärende"-dialogen.</summary>
    [JsonPropertyName("defaultCreateIssueType")]
    public string DefaultCreateIssueType { get; set; } = "Task";
}

// ---------------------------------------------------------------------------
//  Kleer-inställningar (tidsportalen my.kleer.se / web2-Remix-backend).
//  Lösenordet lagras INTE här utan i Windows Credential Manager (CredentialTarget).
// ---------------------------------------------------------------------------

public class KleerSettings
{
    /// <summary>Sätt false för att rapportera enbart till Jira (Kleer hoppas över).</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("baseUrl")]
    public string BaseUrl { get; set; } = "https://my.kleer.se";

    /// <summary>E-post för inloggning på my.kleer.se (lösenordet ligger i Credential Manager).</summary>
    [JsonPropertyName("email")]
    public string Email { get; set; } = "";

    /// <summary>Mål i Windows Credential Manager där Kleer-lösenordet lagras.</summary>
    [JsonPropertyName("credentialTarget")]
    public string CredentialTarget { get; set; } = "SystematiqTimeReporter:Kleer";

    /// <summary>Fil där session-cookien cachas (bredvid exe om relativ).</summary>
    [JsonPropertyName("cookieFile")]
    public string CookieFile { get; set; } = "kleer-cookie.txt";

    /// <summary>Fil där projekt-/aktivitetslistan cachas så mappningsdialogen funkar offline.</summary>
    [JsonPropertyName("pickerCacheFile")]
    public string PickerCacheFile { get; set; } = "kleer-picker.json";

    /// <summary>Lägg till Företag/Projekt/Aktivitet (ur CSV) formaterat i Kleer-kommentaren.</summary>
    [JsonPropertyName("addCsvDetailsToComment")]
    public bool AddCsvDetailsToComment { get; set; } = true;

    /// <summary>Ta även med Jira-ärendet i den formaterade Kleer-kommentaren.</summary>
    [JsonPropertyName("includeJiraTicketInComment")]
    public bool IncludeJiraTicketInComment { get; set; } = true;

    /// <summary>
    /// Egen mall för Kleer-kommentaren. TOM = standard (flerradig: Titel - Kommentar, JIRA, Företag,
    /// Prodjekt, Aktivitet enligt flaggorna ovan). Platshållare: {titel} {kommentar} {jira} {företag}
    /// {projekt} {aktivitet} {datum} {timmar}. \n = radbrytning.
    /// </summary>
    [JsonPropertyName("commentTemplate")]
    public string CommentTemplate { get; set; } = "";

    /// <summary>Mappning Jira-ärende (versaler) → Kleer-projekt + aktivitet. Sätts via TUI:t.</summary>
    [JsonPropertyName("ticketMappings")]
    public Dictionary<string, KleerTicketMapping> TicketMappings { get; set; } = new();

    /// <summary>
    /// Mappning för rader UTAN eget Jira-ärende, keyad på kategori (Företag|Projekt|Aktivitet, gemener).
    /// Kan även bära ett associerat Jira-ärende (AssociatedTicket) som återanvänds för samma kategori.
    /// </summary>
    [JsonPropertyName("categoryMappings")]
    public Dictionary<string, KleerTicketMapping> CategoryMappings { get; set; } = new();
}

/// <summary>Vilket Kleer-projekt + aktivitet ett visst Jira-ärende ska tidsrapporteras på.</summary>
public class KleerTicketMapping
{
    [JsonPropertyName("projectId")]
    public long ProjectId { get; set; }

    [JsonPropertyName("projectName")]
    public string ProjectName { get; set; } = "";

    [JsonPropertyName("projectNumber")]
    public string ProjectNumber { get; set; } = "";

    [JsonPropertyName("clientName")]
    public string ClientName { get; set; } = "";

    [JsonPropertyName("activityId")]
    public string ActivityId { get; set; } = "";

    [JsonPropertyName("activityName")]
    public string ActivityName { get; set; } = "";

    [JsonPropertyName("billable")]
    public bool Billable { get; set; } = true;

    /// <summary>Sant om vald aktivitet kräver internkommentar (requiredFields innehåller InternalComment).</summary>
    [JsonPropertyName("requiresInternalComment")]
    public bool RequiresInternalComment { get; set; }

    /// <summary>Associerat Jira-ärende (endast för kategori-mappningar; tomt för ticket-keyade).</summary>
    [JsonPropertyName("associatedTicket")]
    public string AssociatedTicket { get; set; } = "";

    [JsonIgnore]
    public bool IsComplete => ProjectId != 0 && !string.IsNullOrEmpty(ActivityId);

    [JsonIgnore]
    public string Summary => IsComplete
        ? $"{ProjectNumber} {ProjectName} / {ActivityName}"
        : "(ej mappad)";
}

public class CsvSettings
{
    [JsonPropertyName("separator")]
    public string Separator { get; set; } = ";";

    [JsonPropertyName("columnMapping")]
    public Dictionary<string, string> ColumnMapping { get; set; } = new()
    {
        ["date"] = "Date",
        ["customerId"] = "Company",
        ["projectId"] = "Prodjekt",
        ["activityId"] = "Aktivity",
        ["hours"] = "Time (h)",
        ["jiraTicket"] = "Jira",
        ["description"] = "Titel",
        ["jiraComment"] = "Coment",
        // Läsbara namn (för Kleer-kommentaren). OBS: "Prodjekt" förekommer även som id-kolumn –
        // importen väljer automatiskt namn-kolumnen (den som inte redan tagits av projectId).
        ["companyName"] = "Företag",
        ["projectName"] = "Prodjekt",
        ["activityName"] = "Aktivitet",
    };
}

public class PathSettings
{
    [JsonPropertyName("reportDir")]
    public string ReportDir { get; set; } = "raport";

    [JsonPropertyName("logDir")]
    public string LogDir { get; set; } = "logg";
}
