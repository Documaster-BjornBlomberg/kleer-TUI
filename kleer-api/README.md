# Kleer Time Reporter (API-översättare)

Ett litet kommandoradsverktyg i **Python** som rapporterar tid till Kleers tidsportal
(`my.kleer.se`) genom att återskapa exakt de HTTP-anrop som webbläsaren gör. Tanken är
att kunna logga sin tid snabbt och skriptbart istället för att klicka i webbgränssnittet.

> Verktyget är **reverse-engineerat ur HAR-loggar** (browser-export av nätverkstrafik)
> som ligger i [`logs-/`](logs-/). Inget officiellt/publikt Kleer-API används – vi härmar
> bara den inloggade webbläsaren.

Kör som syster-verktyget för Jira i **dry-run som standard** – inget skrivs till Kleer
förrän du anger `--commit`.

---

## Innehåll
- [Så fungerar Kleers tidsportal (vad loggarna avslöjade)](#så-fungerar-kleers-tidsportal-vad-loggarna-avslöjade)
- [Autentisering – session-cookie](#autentisering--session-cookie)
- [Installation](#installation)
- [Snabbstart](#snabbstart)
- [Kommandoreferens](#kommandoreferens)
- [Inställningar (`kleer-settings.json`)](#inställningar-kleer-settingsjson)
- [Datamodell: projekt & aktiviteter](#datamodell-projekt--aktiviteter)
- [Kvitton & loggar](#kvitton--loggar)
- [Säkerhet](#säkerhet)
- [Felsökning](#felsökning)
- [Verifierat anrop](#verifierat-anrop)

---

## Så fungerar Kleers tidsportal (vad loggarna avslöjade)

Kleer kör två frontend-stackar på samma domän:

| Del | Stack | Används till |
|---|---|---|
| `my.kleer.se/web/...` | **JSF / PrimeFaces** (`.xhtml`, ViewState) | Inloggning + äldre vyer |
| `my.kleer.se/web2/...` | **Remix** (JSON-loaders med `?_data=`) | **Nya tidsportalen** |

Tidrapporteringen sker helt i `web2`-delen. Två anrop är intressanta:

### 1. Hämta projekt & aktiviteter (GET)
```
GET https://my.kleer.se/web2/time-reporting/day?_data=routes/_secure
```
Svaret är JSON med:
- `projectAbsencePickerItems` – dina projekt (`id`, `projectNumber`, `projectName`,
  `clientName`, tillåtna `activities`) samt frånvarotyper.
- `activityPickerItems` – alla aktiviteter (`id`, `name`, `billable`, ev. `requiredFields`).

### 2. Skapa en tidpost (POST)
```
POST https://my.kleer.se/web2/time-reporting/day?_data=routes/_secure._app+/time-reporting+/day.($year).($month).($day)
Content-Type: application/x-www-form-urlencoded;charset=UTF-8
```
Body (form-urlencoded), i denna ordning:

| Fält | Exempel | Kommentar |
|---|---|---|
| `intent` | `createEvents` | Vilken Remix-action som körs |
| `pickerIsValid` | `true` | |
| `project.id` | `2367448` | |
| `project.name` | `Internal Operations` | |
| `project.number` | `34` | |
| `project.clientName` | `Example Client AB` | tom sträng för interna projekt |
| `activityId` | `019c7554-8925-7f3c-b9f2-39b2877081c3` | |
| `activity.name` | `Maintenance/Operations/Support` | |
| `activity.billable` | `true` | |
| `externalComment` | `gg-test` | kommentaren som syns på posten |
| `days[0].date` | `2026-06-29` | ISO-datum (datumet ligger i **bodyn**, inte i URL:en) |
| `days[0].hours.HH:MM` | `2:30` | |
| `days[0].hours.decimal` | `2.5` | |
| `days[0].hours.input` | `2:30` | |

Lyckat svar:
```json
{"success":true}
```

Vissa aktiviteter har `requiredFields: ["InternalComment"]` – då måste även
`internalComment` skickas med (stöds via `--internal-comment`).

---

## Autentisering – session-cookie

Kleers nya tidsportal (`/web2`) loggar in via ett vanligt **Remix-formulär** med
e-post/lösenord (`POST /web2/login` med fälten `email`, `password`, `redirectTo` – inget
CSRF-token, ingen ViewState). Det går därför att automatisera helt. Portalen håller sedan
sessionen i en cookie.

> **Viktigt:** `/web2` har en **egen session** skild från den gamla `/web`-delen. En cookie
> från ett `/web/...`-anrop räcker inte – då svarar Kleer med `x-remix-redirect: /web2/login`.

Det finns två sätt att autentisera. **Alternativ A rekommenderas.**

### Alternativ A – e-post/lösenord i en fil (verktyget loggar in själv)

1. Kopiera mallen och fyll i dina uppgifter:
   ```powershell
   copy kleer-credentials.example.json kleer-credentials.json
   notepad kleer-credentials.json
   ```
   ```json
   {
     "email": "din.epost@example.com",
     "password": "DITT-LÖSENORD",
     "redirectTo": "/web2/dashboard"
   }
   ```
   Filen är **gitignore:ad** och delas/committas aldrig.
2. Logga in (sparar sessionen i `kleer-cookie.txt`):
   ```powershell
   python kleer_reporter.py login
   ```
3. Klart. `report`/`whoami`/`projects` använder sedan sessionen automatiskt – och
   **loggar in på nytt av sig själv** om cookien gått ut (så länge credentials-filen finns).

> OBS: detta är e-post/lösenord-inloggningen. Loggar du normalt in med **Mobilt BankID**
> måste du först sätta ett lösenord i Kleer (BankID kan inte automatiseras).
> Uppgifter kan även anges via `--email/--password` eller miljövariablerna
> `KLEER_EMAIL`/`KLEER_PASSWORD`.

### Alternativ B – klistra in en session-cookie från webbläsaren

Om du inte vill lägga lösenordet i en fil:

1. Logga in på <https://my.kleer.se> och gå till **tidsportalen**.
2. DevTools (**F12**) → **Network** → leta upp ett anrop mot **`/web2/time-reporting/...`**.
3. Klicka på anropet → **Headers** → **Request Headers** → kopiera hela värdet efter `cookie:`.
4. Spara den:
   ```powershell
   python kleer_reporter.py set-cookie          # klistra in när den frågar
   ```
   Cookien sparas i `kleer-cookie.txt` (gitignore:ad). Den måste uppdateras manuellt när
   sessionen går ut.

Läsordning för cookie: **`--cookie` → `KLEER_COOKIE` → `kleer-cookie.txt`.**
Läsordning för uppgifter: **`--email/--password` → `KLEER_EMAIL/KLEER_PASSWORD` → `kleer-credentials.json`.**

---

## Installation

Förutsättning: **Python 3.10+** (testat med 3.13).

```powershell
cd kleer-api
python -m pip install -r requirements.txt   # enda beroendet är 'requests'
```

---

## Snabbstart

```powershell
# 1. Lägg in dina uppgifter (Alternativ A) och logga in
copy kleer-credentials.example.json kleer-credentials.json   # fyll i email + password
python kleer_reporter.py login

# 2. Verifiera att sessionen är giltig
python kleer_reporter.py whoami

# 3. Se vad som SKULLE rapporteras (dry-run) – inget skickas
python kleer_reporter.py report --hours 2:30 --comment "gg-test"

# 4. Rapportera skarpt för idag
python kleer_reporter.py report --hours 2:30 --comment "gg-test" --commit
```

---

## Kommandoreferens

```
python kleer_reporter.py <kommando> [flaggor]
```

### `login` – logga in med e-post/lösenord
Läser uppgifter (se [Alternativ A](#alternativ-a--e-postlösenord-i-en-fil-verktyget-loggar-in-själv)),
loggar in mot `/web2/login` och sparar sessionen i `kleer-cookie.txt`.
| Flagga | Beskrivning |
|---|---|
| *(ingen)* | Läser `kleer-credentials.json` (eller `KLEER_EMAIL`/`KLEER_PASSWORD`) |
| `--email <e-post>` | Ange e-post direkt |
| `--password "<lösen>"` | Ange lösenord direkt (undvik – hamnar i skal-historik) |

### `set-cookie` – spara session-cookie
| Flagga | Beskrivning |
|---|---|
| *(ingen)* | Frågar interaktivt – klistra in cookien och tryck Enter |
| `--from-file <fil>` | Läser cookien ur en textfil (klistra-fritt) |
| `--value "<cookie>"` | Anger cookien direkt (undvik – hamnar i skal-historik) |

### `whoami` – verifiera sessionen
Hämtar projektlistan och bekräftar att cookien är giltig. Visar även dina standardval.

### `projects` – lista projekt och aktiviteter
| Flagga | Beskrivning |
|---|---|
| *(ingen)* | Lista alla projekt (`project.id`, nummer, namn, kund) |
| `--activities` | Lista även **alla** aktiviteter med deras `activityId` |
| `--project <id/nr/namn>` | Visa **ett projekts tillåtna aktiviteter** (varje projekt tillåter bara en delmängd) |

```powershell
python kleer_reporter.py projects                       # alla projekt
python kleer_reporter.py projects --activities          # + alla aktiviteter
python kleer_reporter.py projects --project Migrationer # tillåtna aktiviteter för projektet
```

### `report` – rapportera tid
| Flagga | Krävs | Beskrivning |
|---|---|---|
| `--hours <tid>` | ja | `2:30` eller `2.5` eller `2,5` |
| `--comment "<text>"` | ja | Extern kommentar (syns på posten) |
| `--date <spec>` | nej | `today` (default) \| `yesterday` \| `YYYY-MM-DD` |
| `--internal-comment "<text>"` | nej | Internkommentar (krävs av vissa aktiviteter) |
| `--project <id/nr/namn>` | nej | Projekt – anges som **id, projektnummer eller namn** (slås upp mot Kleer). Annars `defaultProject` |
| `--activity <id/namn>` | nej | Aktivitet – anges som **id eller namn** (slås upp). Annars `defaultActivity` |
| `--project-name` / `--project-number` / `--client-name` / `--activity-name` | nej | Skriv över metadata manuellt (sällan nödvändigt) |
| `--commit` | nej | **Skriver skarpt till Kleer.** Utan flaggan = dry-run |
| `--cookie "<cookie>"` | nej | Ange cookie direkt istället för fil/miljövariabel |

När en session finns slår verktyget upp projekt/aktivitet mot Kleer, fyller i rätt
metadata (namn, nummer, kund, fakturerbar) och **varnar** om aktiviteten inte är tillåten
för projektet eller om en obligatorisk internkommentar saknas. Raden `Uppslag:` visar om
värdena verifierats mot Kleer.

Exempel:
```powershell
# Ange projekt och aktivitet med NAMN (slås upp automatiskt)
python kleer_reporter.py report --hours 1:00 --comment "Möte" `
  --project "Internal Operations" --activity "Client meeting" --commit

# Eller med id/nummer, för igår
python kleer_reporter.py report --hours 7:30 --comment "Utveckling" `
  --date yesterday --project 32 --activity 019c7556-8e55-7764-a1ed-953aab7cd8ca --commit
```

---

## Inställningar (`kleer-settings.json`)

Skapas automatiskt vid första körning bredvid skriptet. Standardprojekt/-aktivitet
används när du inte anger `--project`/`--activity`:

```json
{
  "baseUrl": "https://my.kleer.se",
  "defaultProject": {
    "id": 2367448,
    "name": "Internal Operations",
    "number": "34",
    "clientName": "Example Client AB"
  },
  "defaultActivity": {
    "id": "019c7554-8925-7f3c-b9f2-39b2877081c3",
    "name": "Maintenance/Operations/Support",
    "billable": true
  },
  "cookieFile": "kleer-cookie.txt"
}
```

Kör `python kleer_reporter.py projects --activities` för att hitta rätt id:n och
uppdatera defaultvärdena.

---

## Datamodell: projekt & aktiviteter

Hämtat ur loggen (`logs-/raport-rid/`). **Kör `projects` för en aktuell lista** – detta är
bara en referens.

### Projekt
| project.id | nr | namn | kund |
|---|---|---|---|
| 2367447 | 33 | Client Operations | Example Client AB |
| 2367448 | 34 | Internal Operations | Example Client AB |
| 2367407 | 31 | Internt | *(internt)* |
| 2367449 | 35 | Migrationer | Example Client AB |
| 2367446 | 32 | Produktutveckling | Example Client AB |
| 2367450 | 36 | Projektledning | Example Client AB |
| 2364073 | 7 | Support | Example Client AB |

### Vanliga aktiviteter (urval)
| activityId | namn | billable |
|---|---|---|
| `019c7554-8925-7f3c-b9f2-39b2877081c3` | Maintenance/Operations/Support | ja |
| `019c7556-8e55-7764-a1ed-953aab7cd8ca` | Software Engineering | ja |
| `019c7555-be6c-74c7-8629-35c09a70b054` | Project management | ja |
| `019c7554-f85d-7b82-a4e5-515b08b29fdc` | Client meeting | ja |
| `019d2a19-f22f-707d-9bf3-63b149d0ba6a` | Product Management | ja |
| `019c7554-c729-7de7-8e03-e8e1e510b3ad` | Ω Internal meeting – planned | nej (kräver InternalComment) |
| `019c7554-30b1-78fd-be3b-c155dc145269` | Ω Administration | nej |

Frånvaro (semester, VAB, sjuk m.m.) ligger i `projectAbsencePickerItems` med `type:"absence"`.
Frånvarorapportering har en annan body-struktur och stöds **inte** av detta verktyg ännu.

---

## Kvitton & loggar

- **Kvitto** per rapport (även i dry-run, då med `-dryrun`-suffix):
  ```
  raport\2026\06\29\report-16-27-05-commit.json
  ```
  Innehåller tidsstämpel, om det committades, Kleers svar och hela request-bodyn.
- **Daglig logg**:
  ```
  logg\log-2026-06-29.txt
  ```

---

## Säkerhet

- **Dry-run som standard.** `--commit` krävs för att skriva.
- `kleer-credentials.json` (lösenord) och `kleer-cookie.txt` (session) är båda
  `.gitignore`:ade och ska aldrig delas eller committas. Lägg **aldrig** riktiga uppgifter
  i `kleer-credentials.example.json` – den är tänkt att checkas in.
- Med credentials-filen loggar verktyget in på nytt automatiskt när sessionen gått ut.
  Använder du bara cookie (Alternativt B) måste den uppdateras manuellt med `set-cookie`.

---

## Felsökning

| Symptom | Orsak / åtgärd |
|---|---|
| `Kleer omdirigerar till /web2/login` | Sessionen saknas/utgången → kör `login` (eller `set-cookie` med en `/web2`-cookie). |
| `Inloggningen avvisades` | Fel e-post/lösenord i `kleer-credentials.json`, eller kontot använder BankID utan satt lösenord. |
| `Ingen giltig session` | Varken giltig cookie eller credentials hittades → skapa `kleer-credentials.json` eller kör `set-cookie`. |
| Posten skapas men på fel projekt | Kontrollera `--project`/`--activity` eller `defaultProject` i settings. |
| `requiredFields: ["InternalComment"]`-aktivitet avvisas | Lägg till `--internal-comment "..."`. |
| Konstiga tecken i konsolen | Verktyget tvingar UTF-8; kör i Windows Terminal för bäst resultat. |

---

## Verifierat anrop

Den loggade, lyckade rapporteringen (i `logs-/raport-rid/`) såg ut så här:

```
POST /web2/time-reporting/day?_data=routes/_secure._app+/time-reporting+/day.($year).($month).($day)
intent=createEvents&...&externalComment=test
&days[0].date=2026-06-29&days[0].hours.HH:MM=1:15&days[0].hours.decimal=1.25&days[0].hours.input=1:15
→ {"success":true}   (skapade event id 23797237, 1,25 h)
```

Verktygets `report --hours 2:30 --comment "gg-test"` bygger en **byte-identisk** body
(förutom de avsedda skillnaderna i tid och kommentar).

### Skarp end-to-end-körning (2026-06-29)

Hela flödet testades skarpt mot ett riktigt Kleer-konto:

```
login   → inloggad mot /web2/login (e-post/lösenord), session sparad
report --hours 2:30 --comment "gg-test" --commit
        → {"success": true}
```

Oberoende verifiering via dag-loadern bekräftade posten:

| event | tid | kommentar | projekt / aktivitet |
|---|---|---|---|
| 23797237 | 1:15 | test | 34 - Internal Operations / Maintenance/Operations/Support |
| **23798190** | **2:30** | **gg-test** | 34 - Internal Operations / Maintenance/Operations/Support |

Dagens fakturerbara tid gick från 1:15 till **3:45 h** – exakt +2:30 som rapporterades.
(Testposten kan tas bort i Kleers webbgränssnitt.)
