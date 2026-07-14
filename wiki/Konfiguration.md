# Konfiguration

Alla inställningar (utom hemligheter) ligger i **`settings.json`** bredvid `time-reporter.exe`.
Saknas filen vid start skapas den automatiskt med standardvärden.

## settings.json

```json
{
  "jira": {
    "enabled": true,
    "baseUrl": "https://your-domain.atlassian.net",
    "username": "",
    "updateMode": "customField",
    "addMode": true,
    "customFieldId": "customfield_10057",
    "projectKey": "CA",
    "issueType": "Task"
  },
  "kleer": {
    "enabled": true,
    "baseUrl": "https://my.kleer.se",
    "email": "",
    "addCsvDetailsToComment": true,
    "includeJiraTicketInComment": true,
    "ticketMappings": {},
    "categoryMappings": {}
  },
  "csv": { "separator": ";", "columnMapping": { /* se nedan */ } },
  "paths": { "reportDir": "raport", "logDir": "logg" },
  "theme": "Mörk"
}
```

> Fyll i `jira.baseUrl` / `jira.username` och `kleer.email` med **dina egna** uppgifter.
> De committade filerna i repot innehåller medvetet tomma platshållare.

## Hemligheter (lagras aldrig i settings.json eller i repot)

| Hemlighet | Var den lagras | Hur den sätts |
|-----------|----------------|---------------|
| Jira-API-token | Windows Credential Manager (`SystematiqTimeReporter:Jira`) | `--set-token` / `--token-file`, eller TUI: *Arkiv ▸ Token* |
| Kleer-lösenord | Windows Credential Manager (`SystematiqTimeReporter:Kleer`) | TUI: *Kleer ▸ Konto / inloggning* |
| Kleer-session | `kleer-cookie.txt` (gitignore:ad) | Sätts automatiskt efter inloggning |

Fallback-läsordning för Jira-token: **Credential Manager → `secrets.json` → miljövariabel `JIRA_API_TOKEN`.**
För Kleer: **`kleer-cookie.txt` / `KLEER_COOKIE` → e-post + lösenord.**

## Kleer-konto
I TUI: **Kleer ▸ Konto / inloggning** — fyll i e-post + lösenord (lösenordet hamnar i
Credential Manager). Loggar du normalt in med **Mobilt BankID** måste du först sätta ett
vanligt lösenord i Kleer, eftersom BankID inte kan automatiseras.

## CSV-kolumnmappning

Filen är semikolon-separerad; bara rader med ett **giltigt datum** tolkas som tidsposter.

| Logiskt namn | CSV-kolumn | Används till |
|--------------|-----------|--------------|
| `date` | `Date` | Datum (filtrering) |
| `hours` | `Time (h)` | Timmar som rapporteras (komma-decimal ok) |
| `jiraTicket` | `Jira` | Jira-ärende |
| `description` | `Titel` | Titel (visas + del av kommentar) |
| `jiraComment` | `Coment` | Kommentar-text |
| `companyName` | `Företag` | Kund (visas + i Kleer-kommentaren) |
| `projectName` | `Prodjekt` | Projektnamn (läsbart) |
| `activityName` | `Aktivitet` | Aktivitetsnamn (läsbart) |

Ett minimalt, anonymt exempel finns i [`Exempel/sample-timesheet.csv`](../Exempel/sample-timesheet.csv).

## Mappning till Kleer

Varje tidspost bokförs på ett Kleer-projekt + aktivitet:
- **Rader med Jira-ärende** → `kleer.ticketMappings[ÄRENDE]`.
- **Rader utan Jira-ärende** → `kleer.categoryMappings[Företag|Projekt|Aktivitet]`
  (återanvänds automatiskt vid framtida import).

Sätts enklast i TUI:t — se [[TUI-guide]] (F2 per rad, eller Kleer ▸ Projektmappning).
