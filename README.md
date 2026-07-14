# Systematiq Time Reporter v2 (TUI + CLI)

Ett fristående konsolprogram för Windows som rapporterar **tid och kommentarer till Jira**
utifrån en CSV-fil – antingen i ett **interaktivt terminalgränssnitt (TUI)** med mus- och
skrollstöd, eller via **kommandorad** (wildcard-läge) för snabb och skriptbar körning.

Programmet är en konsol-variant av det befintliga `systematiq-time-reporter-web` och
återanvänder dess Jira-logik och CSV-kolumnmappning, men gör **endast** Jira-delen
(ingen tidsportal, ingen e-post, ingen SharePoint).

---

## Innehåll
- [Projektbeskrivning](#projektbeskrivning)
- [Språk & ramverk (förslag)](#språk--ramverk-förslag)
- [Funktioner](#funktioner)
- [Arkitektur & mappstruktur](#arkitektur--mappstruktur)
- [Bygga projektet](#bygga-projektet)
- [Konfiguration & token](#konfiguration--token)
- [Användning – läge 1: interaktivt (TUI)](#användning--läge-1-interaktivt-tui)
- [Användning – läge 2: kommandorad (wildcard)](#användning--läge-2-kommandorad-wildcard)
- [Kommandoreferens (`--help`)](#kommandoreferens---help)
- [CSV-format](#csv-format)
- [Kvitton & loggar](#kvitton--loggar)
- [Verifierat mot CA-1044](#verifierat-mot-ca-1044)

---

## Projektbeskrivning

Programmet läser en tidsrapporterings-CSV (t.ex. den månadsvisa Excel-exporten i
`Exempel/`), låter dig **välja en enskild dag eller ett datumintervall**, och rapporterar
in alla poster med en Jira-ticket för de valda dagarna:

- **Timmar** skrivs till Jiras **timfält** (`customfield_10057`) – additivt eller ersättande
  enligt inställning (`addMode`).
- **Kommentaren** från CSV-kolumnen *Coment* läggs som en **Jira-kommentar** på tickten.

Allt styrs av en `settings.json` bredvid programmet, och Jira-API-token lagras säkert i
**Windows Credential Manager** (med krypterad/separat `secrets.json` som fallback).
Varje körning sparar ett **kvitto** (renskriven CSV) och en **logg** så att du i efterhand
kan se exakt vad som rapporterades in.

**Säkerhet i förgrunden:** programmet kör som standard i **dry-run** och visar bara vad som
*skulle* rapporteras. Först med flaggan `--commit` (eller knappen i TUI) skrivs något till Jira.

---

## Språk & ramverk (förslag)

| Lager | Val | Motivering |
|---|---|---|
| Språk / runtime | **C# / .NET 8** | Samma stack som `systematiq-time-reporter-web`. Jira-logiken, konfigurationsmodellen och CSV-mappningen kunde återanvändas nästan rakt av. |
| Terminalgränssnitt (TUI) | **[Terminal.Gui](https://github.com/gui-cs/Terminal.Gui) 1.17** | De facto-standard för .NET-TUI. Ger **musklick + skroll**, fil-öppna-dialog, listvyer med kryssrutor, meny- och statusrad – allt som krävdes för "klicka fram fil och markera dagar". |
| CLI-parsing | **Egen lättviktsparser** | Full kontroll över `-h/--help`, svenska alias (`--dag`, `--fran`, `--till`) och `file="..."`-syntaxen utan beroende av beta-bibliotek. |
| Hemligheter | **Windows Credential Manager** (P/Invoke mot `advapi32`) | API-token lagras i Windows inbyggda kontouppgifter. Fallback: `secrets.json` eller miljövariabeln `JIRA_API_TOKEN`. |
| Serialisering | **System.Text.Json** (inbyggt) | Inga extra beroenden för `settings.json`. |
| CSV-läsning | **Egen parser** | Hanterar den breda Excel-exporten (dubbletter i headern, ojämna kolumnantal, komma-decimaler, Windows-1252/UTF-8). |

Enda externa NuGet-beroendena är `Terminal.Gui` och `System.Text.Encoding.CodePages`.

---

## Funktioner

- 🖱️ **Interaktiv TUI** med mus och skroll: klickbar filväljare, markerbar dag-lista, datavy per dag.
- ⌨️ **CLI-läge** för skript: `--file`, `--date`, `--from/--to`, `--month`, `--commit`, `--list`.
- 📅 Rapportera **en dag** eller ett **intervall** (eller godtyckligt markerade dagar i TUI).
- 🔒 **Dry-run som standard** – skarp skrivning kräver uttryckligt `--commit`.
- 🔑 Token i **Windows Credential Manager** (fallback `secrets.json` / miljövariabel).
- 🧾 **Kvitto** per rapporterad dag: `raport/<år>/<månad>/<dag>/report-*.csv`.
- 📝 **Daglig logg**: `logg/log-<datum>.txt` bredvid programmet.
- ⚙️ Använder samma **custom-fält och standardinställningar** som `working-tid-raporter/config.json`.

---

## Arkitektur & mappstruktur

```
systematiq-time-reporter-v2/
├─ src/SystematiqTimeReporter.Tui/
│  ├─ Program.cs                 # Entry – väljer CLI- eller TUI-läge
│  ├─ settings.json              # Inställningar (kopieras till utdatamappen)
│  ├─ Core/
│  │  ├─ Models.cs               # TimeEntry, AppSettings m.fl.
│  │  ├─ ConfigService.cs        # Läs/skriv settings.json + sökvägar
│  │  ├─ CredentialStore.cs      # Windows Credential Manager (P/Invoke) + fallback
│  │  ├─ CsvImporter.cs          # Robust CSV-läsning (semikolon, komma-decimal)
│  │  ├─ JiraService.cs          # Jira REST v2/v3 (customField, kommentar, worklog)
│  │  ├─ ReportRunner.cs         # Filtrerar på datum, orkestrerar rapportering
│  │  ├─ ReceiptWriter.cs        # Skriver kvitto-CSV per dag
│  │  └─ FileLogger.cs           # Daglig fil-logg
│  ├─ Cli/
│  │  ├─ CliOptions.cs           # Argumentparser + datumtolkning
│  │  ├─ HelpText.cs             # --help-texten
│  │  └─ CliApp.cs               # Headless-körning
│  └─ Tui/
│     └─ TuiApp.cs               # Terminal.Gui-gränssnittet
├─ Exempel/
│  └─ sample-timesheet.csv        # Anonymt exempel (riktiga tidsfiler är gitignore:ade)
├─ .vscode/
│  ├─ tasks.json                 # build / publish / run
│  └─ launch.json                # Felsökningsprofiler
└─ README.md
```

Vid körning skapas `logg/` och `raport/` **bredvid exe-filen** (i utdatamappen).

---

## Bygga projektet

Förutsättning: **.NET 8 SDK** (kontrollera med `dotnet --version`).

### Via VS Code (rekommenderas)
Öppna mappen i VS Code och kör en task (`Ctrl+Shift+B` eller *Terminal ▸ Run Task...*):

| Task | Vad den gör | Utdatamapp |
|---|---|---|
| **build** | Snabb debug-build | `src/.../bin/Debug` |
| **publish (mapp: build/)** | Release, ramverksberoende (flera filer) | `build/` |
| **publish single-file exe (mapp: dist/)** | **Self-contained – endast `time-reporter.exe` + `settings.json`** | `dist/` |
| **run TUI** | Startar interaktivt läge | – |

> **Rekommenderat bygge:** *publish single-file exe (mapp: dist/)* ger en enda fristående
> `.exe` (ca 35 MB, ingen .NET-installation krävs på målmaskinen) med bara `settings.json`
> bredvid sig.

### Via kommandorad
```powershell
# Bygg
dotnet build src/SystematiqTimeReporter.Tui/SystematiqTimeReporter.Tui.csproj -c Debug

# Publicera till mappen build/ (ramverksberoende)
dotnet publish src/SystematiqTimeReporter.Tui/SystematiqTimeReporter.Tui.csproj `
  -c Release -r win-x64 --self-contained false -o build

# Publicera som EN fristående .exe till dist/ (endast time-reporter.exe + settings.json)
dotnet publish src/SystematiqTimeReporter.Tui/SystematiqTimeReporter.Tui.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false `
  -o dist
```

Den färdiga filen heter **`time-reporter.exe`**. Single-file-bygget lägger bara två filer
i `dist/`: själva exe-filen och `settings.json`.

---

## Konfiguration & token

Inställningar ligger i **`settings.json`** bredvid programmet. **Saknas filen vid start skapas
den automatiskt med standardvärden** (programmet skriver ut att en ny config skapades).
Standardvärdena kommer från `working-tid-raporter/config.json`:

```json
{
  "jira": {
    "enabled": true,
    "baseUrl": "https://your-domain.atlassian.net",
    "username": "you@example.com",
    "updateMode": "customField",      // customField | timeSpent | storyPoints
    "addMode": true,                   // true = addera ovanpå befintligt, false = ersätt
    "updateTimeField": false,
    "customFieldId": "customfield_10057",
    "timeEstimateField": "customfield_10049",
    "projectKey": "CA",
    "issueType": "Task",
    "addCommentFromCsv": true
  },
  "csv": { "separator": ";", "columnMapping": { /* se nedan */ } },
  "paths": { "reportDir": "raport", "logDir": "logg" },
  "credentialTarget": "SystematiqTimeReporter:Jira",
  "defaultCsvFile": "",
  "theme": "Mörk"
}
```

**Token (hemlighet) lagras INTE i settings.json.** Spara den en gång:

```powershell
# Interaktivt (frågar efter användare + token, token visas ej)
time-reporter.exe --set-token

# Klistra-fritt och trunkerings-säkert: läs token ur en textfil
time-reporter.exe --token-file="C:\sökväg\token.txt"

# Testa bara inloggningen (skriver inget)
time-reporter.exe --test-connection
```

Efter att token sparats **verifieras den automatiskt mot Jira** – du får direkt veta om den
godtogs. I TUI: **Arkiv ▸ Token / inställningar...** (knappen heter *Spara & verifiera*).

> **Tips:** API-token är ~192 tecken. Om den klipps av vid inklistring (t.ex. ett tecken
> tappas) avvisar Jira den med `HTTP 401 – Client must be authenticated`. Använd då
> `--token-file` så kan inget tecken försvinna.

Läsordning vid körning: **Windows Credential Manager → `secrets.json` → miljövariabel `JIRA_API_TOKEN`.**

---

## Användning – läge 1: interaktivt (TUI)

Starta utan flaggor:
```powershell
time-reporter.exe
```

1. Klicka **"Välj CSV..."** (eller *Arkiv ▸ Öppna CSV*, eller `Ctrl+O`) och peka ut din `.csv`.
2. Listan **Dagar** fylls med varje datum + antal poster och summa timmar.
   Klicka en dag för att se dess poster i **"Poster för vald dag"**.
3. **Markera** en eller flera dagar med **mellanslag** eller klick (markerade dagar = det som rapporteras).
   Markerar du inget används den dag du står på.
4. Tryck **F5** (*Förhandsgranska / dry-run*) för att se exakt vad som skulle skrivas.
5. Tryck **F9** (*Rapportera skarpt*) och bekräfta för att skriva till Jira.
6. Logg, resultat och kvittosökväg visas längst ner.

Allt fungerar med både tangentbord och mus (klick + skroll).

### Teman
Byt färgtema direkt i appen via **Visa ▸ Tema**. Inbyggda teman: **Mörk** (standard),
**Ljus**, **Blå**, **Hög kontrast** och **Matrix**. Valet sparas i `settings.json` (`theme`)
och återställs vid nästa start.

### Ändra inställningar i appen
Via **Arkiv ▸ Inställningar...** (eller knappen *Inställningar*) öppnas en editor där **alla
fält i `settings.json`** kan ändras och sparas: Jira-uppgifter (baseUrl, username, updateMode,
addMode, customFieldId m.m.), CSV-separator och kolumnmappning, samt sökvägar och
`credentialTarget`. Ändrad separator/kolumnmappning läser automatiskt om den öppna filen.
(API-token hanteras separat under **Arkiv ▸ Token...** och lagras i Credential Manager.)

---

## Användning – läge 2: kommandorad (wildcard)

```powershell
# Lista vad som finns för en dag (kontaktar inte Jira)
time-reporter.exe --file="Exempel\sample-timesheet.csv" --month=2026-01 --list

# Dry-run för idag (standard om inget datum anges)
time-reporter.exe --file="Tid.csv"

# Skarp rapportering för en specifik dag
time-reporter.exe --file="Tid.csv" --date=2026-06-22 --commit

# Ett intervall
time-reporter.exe --file="Tid.csv" --from=2026-06-01 --to=2026-06-05 --commit

# Hela månaden (dry-run)
time-reporter.exe --file="Tid.csv" --month=2026-06

# file="..."-syntaxen fungerar också
time-reporter.exe file="Tid.csv" --date=today
```

Anges ingen `--file` används `defaultCsvFile` från `settings.json` (sätts automatiskt till
senast använda fil).

---

## Kommandoreferens (`--help`)

```
ANVÄNDNING
  time-reporter                                 Starta interaktivt läge (TUI)
  time-reporter --file="<fil.csv>" [datumval] [--commit]
  time-reporter --set-token                     Spara Jira-API-token (interaktivt) + verifiera
  time-reporter --token-file=<fil>              Spara token från fil (klistra-fritt) + verifiera
  time-reporter --test-connection               Testa enbart inloggningen mot Jira
  time-reporter -h | --help                     Visa hjälp

FILVAL
  -f, --file=<sökväg>     CSV-fil att läsa (annars senast använda)
      --config=<sökväg>   Använd en annan settings.json

DATUMVAL  (utan datumval används IDAG)
  -d, --date=<spec>       today | idag | yesterday | igår | YYYY-MM-DD
      --from=YYYY-MM-DD    Intervallets startdatum
      --to=YYYY-MM-DD      Intervallets slutdatum
      --month=YYYY-MM      Hela månaden
      --ticket=KEY[,KEY]   Rapportera bara dessa ärenden (t.ex. CLIENTOP-63,CLIENTOP-2)

KÖRLÄGE
      (standard)          DRY-RUN – visar vad som SKULLE rapporteras
      --commit            SKARPT – skriver till Jira (alias: --apply, --skarpt)
      --list              Lista bara inlästa poster, kontakta inte Jira
  -i, --tui               Tvinga interaktivt läge
      --version           Visa version
```

---

## CSV-format

Filen är semikolon-separerad. Endast rader med ett **giltigt datum** i datumkolumnen
tolkas som tidsposter – övriga rader (dagrubriker som "Måndag", summeringar, uppslagstabeller)
hoppas över automatiskt. Timmar får ha komma-decimal (`2,75`).

Kolumnerna mappas via `csv.columnMapping` i `settings.json`:

| Logiskt namn | CSV-kolumn | Används till |
|---|---|---|
| `date` | `Date` | Datum (filtrering på dag/intervall) |
| `customerId` | `Company` | (metadata) |
| `projectId` | `Prodjekt` | (metadata) |
| `activityId` | `Aktivity` | (metadata) |
| `hours` | `Time (h)` | Timmar som rapporteras |
| `jiraTicket` | `Jira` | Jira-ticket (t.ex. `CA-1044`) |
| `description` | `Titel` | Beskrivning (kommentar-fallback) |
| `jiraComment` | `Coment` | Text som läggs som Jira-kommentar |

---

## Kvitton & loggar

- **Kvitto** skrivs per rapporterad dag (även i dry-run, då med suffixet `-dryrun`):
  ```
  raport\2026\06\29\report-10-49-50-commit.csv
  ```
  Innehåll: `Date;Ticket;Hours;DryRun;Success;Comment;Message`
- **Logg** per dag bredvid programmet:
  ```
  logg\log-2026-06-29.txt
  ```

---

## Verifierat mot CA-1044

Programmet testkördes mot en dedikerad test-ticket på Jira-instansen. Resultatet
bekräftades oberoende via Jira:

| Fält | Före | Efter | Kommentar |
|---|---|---|---|
| `customfield_10057` | 2,5h | **2,75h** | `addMode` adderade 0,25h |
| Jira-kommentar | – | **lades till** | Texten från CSV-kolumnen *Coment* |
| `timetracking` (worklog) | 49h | 49h | Oförändrad – korrekt eftersom `updateMode=customField` |

Dry-run visade korrekt den projicerade summan **innan** något skrevs, och en
skarp körning (`--commit`) skrev fältet och kommentaren som förväntat.
