namespace SystematiqTimeReporter.Cli;

public static class HelpText
{
    /// <summary>Version ur assembly-metadatan (styrs av &lt;Version&gt; i csproj).</summary>
    public static string Version
        => System.Reflection.Assembly.GetExecutingAssembly().GetName().Version is { } v
            ? $"{v.Major}.{v.Minor}.{v.Build}"
            : "1.0.0";

    public static string Build() => $"""
Systematiq Time Reporter v{Version}
Rapporterar tid och kommentarer till Jira OCH Kleer (my.kleer.se) från en CSV-fil – interaktivt (TUI) eller via kommandorad.

ANVÄNDNING
  time-reporter                                 Starta interaktivt läge (TUI) med mus & skroll
  time-reporter --file="<fil.csv>" [datumval] [--commit]
  time-reporter --set-token                     Spara Jira-API-token (frågar interaktivt) + verifierar
  time-reporter --token-file=<fil>              Spara token från fil (klistra-fritt) + verifierar
  time-reporter --test-connection               Testa enbart inloggningen mot Jira
  time-reporter --kleer-test                     Testa Kleer-anslutningen (läsande) + lista projekt
  time-reporter --jira-test                      Testa Jira-metadata (läsande): projekt, användare, sök
  time-reporter --flex                           Visa flex-/tidsöversikt från Kleer (komptid, vecka, månad)
  time-reporter -h | --help                     Visa denna hjälp

FILVAL
  -f, --file=<sökväg>     CSV-fil att läsa (annars senast använda från settings.json)
      --config=<sökväg>   Använd en annan settings.json

DATUMVAL  (utan datumval används IDAG)
  -d, --date=<spec>       today | idag | yesterday | igår | YYYY-MM-DD
      --from=YYYY-MM-DD    Intervallets startdatum
      --to=YYYY-MM-DD      Intervallets slutdatum (utelämnas = samma som --from)
      --month=YYYY-MM      Hela månaden
      --ticket=KEY[,KEY]   Rapportera bara dessa ärenden (t.ex. --ticket=CLIENTOP-63,CLIENTOP-2)

KÖRLÄGE
      (standard)          DRY-RUN – visar vad som SKULLE rapporteras, skriver inget
      --commit            SKARPT – skriver faktiskt till Jira + Kleer (alias: --apply, --skarpt)
      --list              Lista bara inlästa poster för intervallet, kontakta inte Jira/Kleer
      --no-kleer          Rapportera bara till Jira denna körning (hoppa över Kleer)
  -i, --tui               Tvinga interaktivt läge

KLEER (my.kleer.se)
      ALLA tider (timmar > 0) rapporteras till Kleer när kleer.enabled är på – Jira-ärende är
      frivilligt. Varje rad får Kleer-projekt + aktivitet via TUI:t: per rad (F2 / Redigera rad,
      dropdowns) eller per ärende (Kleer ▸ Projektmappning). Rader utan ärende minns sin mappning
      per kategori (Företag/Projekt/Aktivitet). Kommentaren till Kleer innehåller Företag/Projekt/
      Aktivitet (+ ev. Jira-ärende) formaterat. Skarp körning blockeras tills ALLA rader som ska
      rapporteras har projekt + aktivitet satta.
      I TUI:t kan man även skapa ett nytt Jira-ärende eller söka/koppla ett befintligt per rad.
      Konto/lösenord sätts i TUI:t (Kleer ▸ Konto) och lagras i Windows Credential Manager.

ÖVRIGT
      --version           Visa version

EXEMPEL
  time-reporter --file="Tid.csv" --date=today
  time-reporter -f Tid.csv --date=2026-06-22 --commit
  time-reporter -f Tid.csv --from=2026-06-01 --to=2026-06-05
  time-reporter -f Tid.csv --month=2026-06 --list
  time-reporter                       (öppnar TUI där du klickar fram fil och markerar dagar)

OM
  Inställningar:  settings.json (bredvid programmet)
  Token:         Windows Credential Manager / KDE Wallet på Linux  (target enligt settings.credentialTarget)
  Kvitton:       raport\<år>\<månad>\<dag>\report-*.csv
  Loggar:        logg\log-<datum>.txt
""";
}
