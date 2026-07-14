# Systematiq Time Reporter — Wiki

Ett fristående Windows-konsolprogram (**C# / .NET 8**) som rapporterar tid och kommentarer
till **Jira** och **Kleer** (`my.kleer.se`) från en semikolon-separerad CSV — antingen i ett
**interaktivt terminalgränssnitt (TUI)** med mus- och skrollstöd, eller via **kommandorad (CLI)**
för snabb och skriptbar körning.

## Sidor
- **[[TUI-guide]]** — det interaktiva gränssnittet, steg för steg (med skärm-illustrationer)
- **[[CLI-guide]]** — kommandoradsläget
- **[[Konfiguration]]** — `settings.json`, token, Kleer-konto och CSV-kolumnmappning

## Två lägen

| Läge | Starta med | När |
|------|------------|-----|
| **TUI** | `time-reporter.exe` (utan flaggor) | Vardagsbruk — välj dagar visuellt, se flex och Kleer-status |
| **CLI** | `time-reporter.exe --file=... --month=...` | Skript / snabb körning |

## Snabbstart
1. Bygg en fristående exe (se README): `dotnet publish ... -o dist`.
2. Starta `time-reporter.exe` utan flaggor → TUI startar.
3. Klicka **Välj CSV...**, markera en eller flera dagar, tryck **F5** (förhandsgranska).
4. Tryck **F9** och bekräfta för att rapportera skarpt till Jira + Kleer.

> 🔒 **Dry-run är standard.** Inget skrivs till Jira eller Kleer förrän du anger `--commit`
> (CLI) eller trycker **F9** och bekräftar (TUI).

## Säkerhet & hemligheter
Hemligheter lagras **aldrig** i repot eller i `settings.json`:
- Jira-API-token och Kleer-lösenord → **Windows Credential Manager**.
- Kleer-session → `kleer-cookie.txt` (gitignore:ad).
- Riktiga tidsfiler, kvitton och loggar är gitignore:ade. Se [[Konfiguration]].
