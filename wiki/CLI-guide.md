# CLI-guide (kommandorad)

Kör headless/skriptbart genom att ange minst en styrande flagga (annars startar TUI).

```powershell
# Lista vad som finns i filen för en månad (kontaktar inte Jira/Kleer)
time-reporter.exe --file="Exempel\sample-timesheet.csv" --month=2026-01 --list

# Dry-run för idag (standard om inget datum anges) – visar vad som SKULLE rapporteras
time-reporter.exe --file="Tid.csv"

# Skarp rapportering för en specifik dag (Jira + Kleer)
time-reporter.exe --file="Tid.csv" --date=2026-01-07 --commit

# Ett intervall
time-reporter.exe --file="Tid.csv" --from=2026-01-01 --to=2026-01-05 --commit

# Hela månaden, men bara till Kleer (hoppa över Jira)
time-reporter.exe --file="Tid.csv" --month=2026-01 --no-kleer   # (eller tvärtom: bara Jira)
```

## Flaggor

| Flagga | Beskrivning |
|--------|-------------|
| `-f, --file=<sökväg>` | CSV-fil att läsa (annars `defaultCsvFile` / senast använda) |
| `--config=<sökväg>` | Använd en annan `settings.json` |
| `-d, --date=<spec>` | `today` / `idag` / `yesterday` / `igår` / `YYYY-MM-DD` |
| `--from=YYYY-MM-DD` / `--to=YYYY-MM-DD` | Datumintervall |
| `--month=YYYY-MM` | Hela månaden |
| `--ticket=KEY[,KEY]` | Rapportera bara dessa Jira-ärenden |
| `--commit` | **Skarpt** — skriver till Jira/Kleer (alias: `--apply`, `--skarpt`) |
| `--list` | Lista bara inlästa poster (ingen anslutning) |
| `--no-kleer` | Hoppa över Kleer i denna körning |
| `--flex` | Visa flex-/tidsöversikt från Kleer (läsande) |
| `--set-token` / `--token-file=<fil>` | Spara Jira-API-token + verifiera |
| `--test-connection` | Testa Jira-inloggningen |
| `--kleer-test` | Testa Kleer-anslutningen (läsande) |
| `--jira-test` | Testa Jira-metadata: projekt, mig, sök |
| `-i, --tui` | Tvinga interaktivt läge |
| `-h, --help` / `--version` | Hjälp / version |

## Körläge & exitkoder

- **Standard = DRY-RUN.** Inget skrivs förrän `--commit` anges.
- Skarp körning **avbryts** om någon rad i omfånget saknar Kleer-projekt/aktivitet
  (fyll i mappningen i TUI:t först, eller kör `--no-kleer`).
- Exitkod `0` = allt ok, `1` = något fel vid rapportering, `2` = felaktig indata/flaggor.

Se [[Konfiguration]] för hur token och Kleer-konto sätts upp.
