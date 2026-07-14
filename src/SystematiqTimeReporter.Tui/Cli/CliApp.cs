using SystematiqTimeReporter.Core;

namespace SystematiqTimeReporter.Cli;

/// <summary>Headless-läget (kommandorad). Returnerar processens exit-kod.</summary>
public static class CliApp
{
    public static async Task<int> RunAsync(CliOptions opt)
    {
        if (opt.Errors.Count > 0)
        {
            foreach (var e in opt.Errors) Console.Error.WriteLine($"Fel: {e}");
            Console.Error.WriteLine("Kör 'time-reporter --help' för hjälp.");
            return 2;
        }

        var configService = new ConfigService(opt.ConfigPath);
        var settings = configService.Load();
        if (configService.CreatedDefaults)
            Console.WriteLine($"Ingen settings.json hittades – skapade en med standardvärden: {configService.SettingsPath}");
        var credentials = new CredentialStore(settings.CredentialTarget);

        // --- Spara token -----------------------------------------------------
        if (opt.SetToken)
            return await SetToken(settings, configService, credentials, opt.TokenFile);

        // --- Testa enbart Jira-anslutningen ---------------------------------
        if (opt.TestConnection)
            return await TestConnection(settings, credentials);

        // --- Testa enbart Kleer-anslutningen (läsande) ----------------------
        if (opt.TestKleer)
            return await TestKleer(settings);

        // --- Testa Jira-metadata (läsande): projekt, mig, sök ----------------
        if (opt.TestJira)
            return await TestJira(settings, credentials);

        // --- Flex-/tidsöversikt (läsande) ------------------------------------
        if (opt.ShowFlex)
            return await ShowFlex(settings);

        // --- Hitta CSV-fil ---------------------------------------------------
        var file = opt.File ?? (string.IsNullOrWhiteSpace(settings.DefaultCsvFile) ? null : settings.DefaultCsvFile);
        if (string.IsNullOrWhiteSpace(file))
        {
            Console.Error.WriteLine("Fel: ingen CSV-fil angiven. Använd --file=\"...\" eller starta TUI utan flaggor.");
            return 2;
        }
        if (!File.Exists(file))
        {
            Console.Error.WriteLine($"Fel: filen finns inte: {file}");
            return 2;
        }

        // --- Datumintervall --------------------------------------------------
        var range = opt.ResolveRange(DateOnly.FromDateTime(DateTime.Now), out var rangeErr);
        if (range is null) { Console.Error.WriteLine($"Fel: {rangeErr}"); return 2; }

        // --- Läs CSV ---------------------------------------------------------
        var importer = new CsvImporter(settings.Csv);
        CsvImporter.ImportReport import;
        try { import = importer.Import(file); }
        catch (Exception ex) { Console.Error.WriteLine($"Fel vid läsning av CSV: {ex.Message}"); return 1; }

        foreach (var w in import.Warnings) Console.Error.WriteLine($"Varning: {w}");
        Console.WriteLine($"Läste {import.Entries.Count} tidsposter ur {Path.GetFileName(file)} (hoppade över {import.SkippedLines} rader).");

        // Resolvera effektivt Jira-ärende + Kleer-tilldelning per rad (ur ticket-/kategori-mappningar).
        KleerAssignments.Apply(import.Entries, settings.Kleer);

        var inRange = ReportRunner.Filter(import.Entries, range.Value);
        Console.WriteLine($"Intervall {range}: {inRange.Count} poster med Jira-ärende.");

        if (opt.Tickets.Count > 0)
        {
            var want = opt.Tickets.ToHashSet();
            inRange = inRange.Where(e => e.AssociatedTicket != null && want.Contains(e.AssociatedTicket)).ToList();
            Console.WriteLine($"Filtrerat på ärende(n) {string.Join(", ", opt.Tickets)}: {inRange.Count} poster kvar.");
        }
        Console.WriteLine();

        // --- Endast lista ----------------------------------------------------
        if (opt.ListOnly)
        {
            PrintEntries(inRange);
            return 0;
        }

        // --- Kleer-omfång + validering --------------------------------------
        var kleerEnabled = settings.Kleer.Enabled && !opt.NoKleer;
        var kleerScope = new List<TimeEntry>();
        if (kleerEnabled)
        {
            kleerScope = KleerReportRunner.Filter(import.Entries, range.Value);
            if (opt.Tickets.Count > 0)
            {
                var want = opt.Tickets.ToHashSet();
                kleerScope = kleerScope.Where(e => e.AssociatedTicket != null && want.Contains(e.AssociatedTicket)).ToList();
            }
        }

        if (inRange.Count == 0 && kleerScope.Count == 0)
        {
            Console.WriteLine("Inget att rapportera för intervallet.");
            return 0;
        }

        if (kleerEnabled)
        {
            var unmapped = KleerReportRunner.UnmappedEntries(kleerScope);
            if (unmapped.Count > 0)
            {
                Console.Error.WriteLine($"Kleer: {unmapped.Count} rad(er) saknar projekt/aktivitet:");
                foreach (var e in unmapped.Take(15)) Console.Error.WriteLine("  - " + KleerReportRunner.Label(e));
                if (unmapped.Count > 15) Console.Error.WriteLine($"  ... och {unmapped.Count - 15} till");
                if (opt.Commit)
                {
                    Console.Error.WriteLine("Avbryter: sätt Kleer-projekt/aktivitet för alla rader i TUI:t (per rad eller Kleer ▸ Projektmappning) före skarp rapportering, eller kör med --no-kleer.");
                    return 2;
                }
                Console.Error.WriteLine("(dry-run: omappade rader hoppas över)");
            }
        }

        using var logger = new FileLogger(settings);
        var receipts = new ReceiptWriter(settings);

        // --- Jira (endast rader med effektivt ärende) -----------------------
        var jiraOutcome = new ReportRunner.RunOutcome { DryRun = !opt.Commit };
        if (inRange.Count > 0)
        {
            var (token, source) = credentials.GetToken();
            if (token is null)
            {
                Console.Error.WriteLine("Fel: ingen Jira-API-token hittades. Kör 'time-reporter --set-token' först.");
                return 2;
            }
            Console.WriteLine($"Token läst från: {source}");

            var jira = new JiraService(settings.Jira, token, logger);
            if (opt.Commit)
            {
                var (ok, msg) = await jira.TestConnectionAsync();
                Console.WriteLine($"Jira-anslutning: {(ok ? "OK" : "MISSLYCKADES")} – {msg}");
                if (!ok) { Console.Error.WriteLine("Avbryter: kunde inte autentisera mot Jira."); return 1; }
            }

            var runner = new ReportRunner(jira, settings.Jira, logger, receipts);
            Console.WriteLine(opt.Commit
                ? "== SKARPT LÄGE (--commit): skriver till Jira =="
                : "== DRY-RUN: inget skrivs till Jira (lägg till --commit för skarpt) ==");
            Console.WriteLine();

            jiraOutcome = await runner.RunAsync(inRange, range.ToString()!, opt.Commit, r =>
            {
                var tag = r.DryRun ? "[DRY]" : (r.Success ? "[OK]" : "[FAIL]");
                Console.WriteLine($"  {tag,-6} {r.Date:yyyy-MM-dd}  {r.Ticket,-12} {r.Hours,5:0.##}h  {r.Message}");
            });

            Console.WriteLine();
            Console.WriteLine($"Jira: {jiraOutcome.SuccessCount} ok, {jiraOutcome.FailCount} fel, {jiraOutcome.TotalHours:0.##}h.");
            foreach (var f in jiraOutcome.ReceiptFiles) Console.WriteLine($"Kvitto: {f}");
        }
        else
        {
            Console.WriteLine("(inga rader med Jira-ärende i intervallet – hoppar över Jira)");
        }

        // --- Kleer-rapportering ---------------------------------------------
        var kleerFail = 0;
        if (kleerEnabled && kleerScope.Count > 0)
        {
            var (kpwd, _) = new CredentialStore(settings.Kleer.CredentialTarget, "kleerPassword", "KLEER_PASSWORD", "kleerEmail").GetToken();
            var kleer = new KleerService(settings.Kleer, kpwd, logger);
            if (opt.Commit)
            {
                var (kok, kmsg) = await kleer.ConnectAsync();
                Console.WriteLine();
                Console.WriteLine($"Kleer-anslutning: {(kok ? "OK" : "MISSLYCKADES")} – {kmsg}");
                if (!kok) { Console.Error.WriteLine("Avbryter Kleer: kunde inte ansluta."); return 1; }
            }
            var kleerRunner = new KleerReportRunner(kleer, settings.Kleer, logger, receipts);
            Console.WriteLine();
            Console.WriteLine(opt.Commit ? "== Kleer SKARPT: skriver till my.kleer.se ==" : "== Kleer DRY-RUN: inget skrivs ==");
            var kleerOutcome = await kleerRunner.RunAsync(kleerScope, range.ToString()!, opt.Commit, r =>
            {
                var tag = r.DryRun ? "[DRY]" : (r.Success ? "[OK]" : "[FAIL]");
                Console.WriteLine($"  {tag,-6} {r.Date:yyyy-MM-dd}  {r.Ticket,-12} {r.Hours,5:0.##}h  {r.Message}");
            });
            Console.WriteLine();
            Console.WriteLine($"Kleer: {kleerOutcome.SuccessCount} ok, {kleerOutcome.FailCount} fel, {kleerOutcome.TotalHours:0.##}h.");
            foreach (var f in kleerOutcome.ReceiptFiles) Console.WriteLine($"Kvitto: {f}");
            kleerFail = kleerOutcome.FailCount;
        }

        return (jiraOutcome.FailCount == 0 && kleerFail == 0) ? 0 : 1;
    }

    private static async Task<int> TestConnection(AppSettings settings, CredentialStore credentials)
    {
        var (token, source) = credentials.GetToken();
        if (token is null)
        {
            Console.Error.WriteLine("Ingen Jira-API-token hittades. Kör 'time-reporter --set-token' först.");
            return 2;
        }
        Console.WriteLine($"Token läst från: {source} (längd {token.Length})");
        Console.WriteLine($"Användare: {settings.Jira.Username}");
        Console.WriteLine($"BaseUrl:   {settings.Jira.BaseUrl}");

        using var logger = new FileLogger(settings);
        var jira = new JiraService(settings.Jira, token, logger);
        var (ok, msg) = await jira.TestConnectionAsync();
        Console.WriteLine($"Resultat:  {(ok ? "OK" : "MISSLYCKADES")} – {msg}");
        return ok ? 0 : 1;
    }

    private static async Task<int> TestKleer(AppSettings settings)
    {
        Console.WriteLine($"E-post:  {settings.Kleer.Email}");
        Console.WriteLine($"BaseUrl: {settings.Kleer.BaseUrl}");
        var (pwd, source) = new CredentialStore(settings.Kleer.CredentialTarget, "kleerPassword", "KLEER_PASSWORD", "kleerEmail").GetToken();
        Console.WriteLine($"Lösenord: {(pwd is null ? "(saknas – använder ev. cookie)" : $"läst från {source}")}");

        using var logger = new FileLogger(settings);
        var kleer = new KleerService(settings.Kleer, pwd, logger);
        var (ok, msg) = await kleer.ConnectAsync();
        Console.WriteLine($"Resultat: {(ok ? "OK" : "MISSLYCKADES")} – {msg}");
        if (ok && kleer.Picker is not null)
        {
            Console.WriteLine($"  Projekt:    {kleer.Picker.Projects.Count}");
            Console.WriteLine($"  Aktiviteter: {kleer.Picker.Activities.Count}");
            foreach (var p in kleer.Picker.Projects.Take(10))
                Console.WriteLine($"    {p.Id,8}  {p.Number,3}  {p.Name}  — {(string.IsNullOrEmpty(p.ClientName) ? "(internt)" : p.ClientName)}");
        }
        return ok ? 0 : 1;
    }

    private static async Task<int> ShowFlex(AppSettings settings)
    {
        var (pwd, _) = new CredentialStore(settings.Kleer.CredentialTarget, "kleerPassword", "KLEER_PASSWORD", "kleerEmail").GetToken();
        using var logger = new FileLogger(settings);
        var kleer = new KleerService(settings.Kleer, pwd, logger);
        var overview = await kleer.GetOverviewAsync(DateOnly.FromDateTime(DateTime.Now));
        if (overview is null)
        {
            Console.Error.WriteLine("Kunde inte hämta Kleer-översikt (ingen giltig session). Fyll i konto i TUI:t (Kleer ▸ Konto) eller lägg en cookie i kleer-cookie.txt.");
            return 1;
        }
        foreach (var line in KleerService.OverviewLines(overview)) Console.WriteLine(line);
        return 0;
    }

    private static async Task<int> TestJira(AppSettings settings, CredentialStore credentials)
    {
        var (token, source) = credentials.GetToken();
        if (token is null) { Console.Error.WriteLine("Ingen Jira-API-token. Kör 'time-reporter --set-token' först."); return 2; }
        Console.WriteLine($"Token läst från: {source}");
        using var logger = new FileLogger(settings);
        var jira = new JiraService(settings.Jira, token, logger);

        var me = await jira.GetMyAccountIdAsync();
        Console.WriteLine($"Mitt accountId: {(string.IsNullOrEmpty(me) ? "(kunde inte läsa)" : me)}");

        var projects = await jira.GetCreatableProjectsAsync();
        Console.WriteLine($"Skapbara projekt: {projects.Count}");
        foreach (var p in projects.Take(15))
            Console.WriteLine($"  {p.Key,-9} {p.Name}  [typer: {string.Join(", ", p.IssueTypes.Select(t => t.Name))}]");

        if (projects.Count > 0)
        {
            var users = await jira.GetAssignableUsersAsync(projects[0].Key);
            Console.WriteLine($"Tilldelningsbara användare i {projects[0].Key}: {users.Count}");
            foreach (var u in users.Take(5)) Console.WriteLine($"  {u.DisplayName}");
        }

        var mine = await jira.SearchIssuesAsync("assignee = currentUser() ORDER BY updated DESC", 5);
        Console.WriteLine($"Mina senaste ärenden: {mine.Count}");
        foreach (var i in mine) Console.WriteLine("  " + i.Display);

        if (projects.Count > 0)
        {
            var sample = await jira.SearchIssuesAsync($"project = {projects[0].Key} ORDER BY created DESC", 5);
            Console.WriteLine($"Sökexempel (project = {projects[0].Key}): {sample.Count} träffar");
            foreach (var i in sample) Console.WriteLine("  " + i.Display);
        }

        return projects.Count > 0 ? 0 : 1;
    }

    private static void PrintEntries(List<TimeEntry> entries)
    {
        if (entries.Count == 0) { Console.WriteLine("(inga poster)"); return; }
        Console.WriteLine($"{"Datum",-12} {"Ticket",-12} {"Tim",5}  Kommentar/Beskrivning");
        Console.WriteLine(new string('-', 70));
        foreach (var e in entries)
        {
            var text = string.IsNullOrWhiteSpace(e.JiraComment) ? e.Description : e.JiraComment;
            if (text.Length > 40) text = text[..37] + "...";
            Console.WriteLine($"{e.Date:yyyy-MM-dd}  {e.JiraTicket,-12} {e.Hours,5:0.##}  {text}");
        }
    }

    private static async Task<int> SetToken(AppSettings settings, ConfigService configService, CredentialStore credentials, string? tokenFile)
    {
        string user;
        string token;

        if (!string.IsNullOrWhiteSpace(tokenFile))
        {
            // Icke-interaktivt: läs token ur fil (trunkerings-säkert, ingen klistring i dolt fält).
            if (!File.Exists(tokenFile)) { Console.Error.WriteLine($"Token-filen finns inte: {tokenFile}"); return 2; }
            token = File.ReadAllText(tokenFile).Trim();
            user = settings.Jira.Username;
            if (string.IsNullOrWhiteSpace(user)) { Console.Error.WriteLine("settings.json saknar jira.username."); return 2; }
        }
        else
        {
            Console.Write($"Jira-användare (e-post) [{settings.Jira.Username}]: ");
            user = (Console.ReadLine() ?? "").Trim();
            if (string.IsNullOrWhiteSpace(user)) user = settings.Jira.Username;
            if (string.IsNullOrWhiteSpace(user)) { Console.Error.WriteLine("Ingen användare angiven."); return 2; }

            Console.Write("Jira-API-token (visas ej, klistra in och tryck Enter): ");
            token = ReadHidden().Trim();
            Console.WriteLine();
        }

        if (string.IsNullOrWhiteSpace(token)) { Console.Error.WriteLine("Ingen token angiven."); return 2; }

        var where = credentials.SaveToken(user, token);
        if (!string.Equals(settings.Jira.Username, user, StringComparison.OrdinalIgnoreCase))
        {
            settings.Jira.Username = user;
            configService.Save(settings);
        }
        Console.WriteLine($"Token sparad i: {where} (längd {token.Length}).");

        // Auto-verifiera direkt så fel fångas på en gång.
        Console.WriteLine("Verifierar mot Jira...");
        using var logger = new FileLogger(settings);
        var jira = new JiraService(settings.Jira, token, logger);
        var (ok, msg) = await jira.TestConnectionAsync();
        Console.WriteLine($"Verifiering: {(ok ? "OK" : "MISSLYCKADES")} – {msg}");
        if (!ok)
            Console.Error.WriteLine("Token sparades men godtogs INTE av Jira. Kontrollera att hela token kopierats (inget tecken saknas) och att den inte är utgången. Prova: time-reporter --token-file <fil>.");
        return ok ? 0 : 1;
    }

    private static string ReadHidden()
    {
        var sb = new System.Text.StringBuilder();
        try
        {
            ConsoleKeyInfo key;
            while ((key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter)
            {
                if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
                else if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
            }
        }
        catch (InvalidOperationException)
        {
            // Ingen interaktiv konsol (t.ex. omdirigerad stdin) – läs vanlig rad.
            return Console.ReadLine() ?? "";
        }
        return sb.ToString();
    }
}
