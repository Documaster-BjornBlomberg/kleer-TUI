using System.Globalization;
using System.Text;
using SystematiqTimeReporter.Core;
using Terminal.Gui;

namespace SystematiqTimeReporter.Tui;

/// <summary>
/// Interaktivt terminalgränssnitt (Terminal.Gui) med mus- och skrollstöd:
///  • klicka "Välj CSV..." för att öppna en fildialog,
///  • markera en eller flera dagar i listan (mellanslag/klick),
///  • granska posterna och kör Förhandsgranska (dry-run) eller Rapportera (skarpt).
/// </summary>
public static class TuiApp
{
    private static ConfigService _configService = null!;
    private static AppSettings _settings = null!;
    private static CredentialStore _credentials = null!;

    private static string? _currentFile;
    private static List<TimeEntry> _entries = new();
    private static List<DateOnly> _days = new();

    /// <summary>Inrapporterade timmar per dag enligt Kleer (visas i dag-listan; fylls i bakgrunden).</summary>
    private static Dictionary<DateOnly, double> _kleerReportedByDate = new();

    /// <summary>Ökas vid varje filinläsning så en pågående bakgrundshämtning för en tidigare fil kan ignoreras.</summary>
    private static int _loadGeneration;

    /// <summary>Senast hämtade/cachade Kleer-projekt & aktiviteter (för mappningsdialogen).</summary>
    private static KleerPicker? _kleerPicker;

    /// <summary>Poster för den dag som visas just nu (matchar _entriesList:s index).</summary>
    private static List<TimeEntry> _dayEntries = new();

    /// <summary>Cachade Jira-metadata för skapa-dialogen.</summary>
    private static List<JiraProject>? _jiraProjects;
    private static string _myAccountId = "";

    private static Label _fileLabel = null!;
    private static Label _summaryLabel = null!;

    // Alltid synlig Kleer-mätare (flex + månadens rapporterade/förväntade timmar)
    private static FrameView _kleerFrame = null!;
    private static Label _flexLabel = null!;
    private static Label _monthMeterLabel = null!;
    private static ProgressBar _monthBar = null!;
    private static KleerOverview? _lastOverview;

    private static ListView _daysList = null!;
    private static ListView _entriesList = null!;
    private static TextView _logView = null!;
    private static readonly StringBuilder _logBuffer = new();

    // Vyer som temat tillämpas på
    private static MenuBar _menu = null!;
    private static Window _win = null!;
    private static StatusBar _status = null!;
    private static FrameView _daysFrame = null!;
    private static FrameView _entriesFrame = null!;
    private static FrameView _logFrame = null!;
    private static MenuItem[] _themeItems = Array.Empty<MenuItem>();

    public static void Run(string? configPath, string? initialFile)
    {
        _configService = new ConfigService(configPath);
        _settings = _configService.Load();
        _credentials = new CredentialStore(_settings.CredentialTarget);

        Application.Init();
        var top = Application.Top;

        // Temaval som radioknappar i menyn
        _themeItems = AppTheme.All
            .Select(t => new MenuItem(t.Name, "", () => SetTheme(t.Name)) { CheckType = MenuItemCheckStyle.Radio })
            .ToArray();

        _menu = new MenuBar(new MenuBarItem[]
        {
            new MenuBarItem("_Arkiv", new MenuItem[]
            {
                new MenuItem("_Öppna CSV...", "Ctrl+O", OpenFileDialog),
                new MenuItem("_Inställningar...", "", SettingsDialog),
                new MenuItem("_Token...", "", TokenDialog),
                null!,
                new MenuItem("_Avsluta", "Ctrl+Q", () => Application.RequestStop()),
            }),
            new MenuBarItem("_Rapportera", new MenuItem[]
            {
                new MenuItem("_Förhandsgranska (dry-run)", "F5", () => StartReport(commit: false)),
                new MenuItem("_Rapportera skarpt (commit)", "F9", () => StartReport(commit: true)),
            }),
            new MenuBarItem("_Kleer", new MenuItem[]
            {
                new MenuItem("_Flex-översikt", "", () => RefreshKleerOverview(verbose: true)),
                new MenuItem("_Konto / inloggning...", "", KleerAccountDialog),
                new MenuItem("_Projektmappning...", "", KleerMappingDialog),
                new MenuItem("_Hämta projekt/aktiviteter", "", () => RefreshKleerPicker(verbose: true)),
            }),
            new MenuBarItem("_Visa", new MenuItem[]
            {
                new MenuBarItem("_Tema", _themeItems),
            }),
            new MenuBarItem("_Hjälp", new MenuItem[]
            {
                new MenuItem("_Om", "", AboutDialog),
            }),
        });

        _win = new Window("Systematiq Time Reporter")
        {
            X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Fill(1)
        };

        var btnOpen = new Button("Välj CSV...") { X = 1, Y = 0 };
        btnOpen.Clicked += OpenFileDialog;
        var btnSettings = new Button("Inställningar") { X = Pos.Right(btnOpen) + 2, Y = 0 };
        btnSettings.Clicked += SettingsDialog;

        _fileLabel = new Label("Ingen fil vald") { X = Pos.Right(btnSettings) + 2, Y = 0, Width = Dim.Fill(1) };
        _summaryLabel = new Label("") { X = 1, Y = 1, Width = Dim.Fill(1) };

        // Alltid synlig Kleer-mätare
        _kleerFrame = new FrameView("Kleer – flex & månadsmätare")
        {
            X = 0, Y = 2, Width = Dim.Fill(), Height = 4
        };
        _flexLabel = new Label("Flex: (hämtar från Kleer...)") { X = 1, Y = 0, Width = Dim.Fill(1) };
        _monthMeterLabel = new Label("Denna månad: –") { X = 1, Y = 1, Width = 30 };
        _monthBar = new ProgressBar { X = 32, Y = 1, Width = Dim.Fill(2), Height = 1, Fraction = 0f };
        _kleerFrame.Add(_flexLabel, _monthMeterLabel, _monthBar);

        _daysFrame = new FrameView("Dagar  (mellanslag/klick = markera)")
        {
            X = 0, Y = Pos.Bottom(_kleerFrame), Width = Dim.Percent(40), Height = Dim.Fill(11)
        };
        _daysList = new ListView(new List<string>())
        {
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(),
            AllowsMarking = true, AllowsMultipleSelection = true,
        };
        _daysList.SelectedItemChanged += _ => RefreshEntriesForSelectedDay();
        _daysFrame.Add(_daysList);

        _entriesFrame = new FrameView("Poster för vald dag")
        {
            X = Pos.Right(_daysFrame), Y = Pos.Bottom(_kleerFrame), Width = Dim.Fill(), Height = Dim.Fill(11)
        };
        _entriesList = new ListView(new List<string>())
        {
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(),
        };
        _entriesList.OpenSelectedItem += _ => EditSelectedRow();
        _entriesFrame.Add(_entriesList);

        _logFrame = new FrameView("Logg / resultat")
        {
            X = 0, Y = Pos.Bottom(_daysFrame), Width = Dim.Fill(), Height = Dim.Fill(2)
        };
        _logView = new TextView { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(), ReadOnly = true };
        _logFrame.Add(_logView);

        var btnEdit = new Button("Redigera rad (F2)") { X = 1, Y = Pos.Bottom(_logFrame) };
        btnEdit.Clicked += EditSelectedRow;
        var btnPreview = new Button("Förhandsgranska (F5)") { X = Pos.Right(btnEdit) + 2, Y = Pos.Bottom(_logFrame) };
        btnPreview.Clicked += () => StartReport(commit: false);
        var btnCommit = new Button("Rapportera skarpt (F9)") { X = Pos.Right(btnPreview) + 2, Y = Pos.Bottom(_logFrame) };
        btnCommit.Clicked += () => StartReport(commit: true);

        _win.Add(btnOpen, btnSettings, _fileLabel, _summaryLabel, _kleerFrame, _daysFrame, _entriesFrame, _logFrame, btnEdit, btnPreview, btnCommit);

        _status = new StatusBar(new StatusItem[]
        {
            new StatusItem(Key.CtrlMask | Key.O, "~Ctrl+O~ Öppna", OpenFileDialog),
            new StatusItem(Key.F2, "~F2~ Redigera rad", EditSelectedRow),
            new StatusItem(Key.F5, "~F5~ Dry-run", () => StartReport(false)),
            new StatusItem(Key.F9, "~F9~ Commit", () => StartReport(true)),
            new StatusItem(Key.CtrlMask | Key.Q, "~Ctrl+Q~ Avsluta", () => Application.RequestStop()),
        });

        top.Add(_menu, _win, _status);

        // Tillämpa valt tema (mörkt som standard)
        ApplyTheme(AppTheme.ByName(_settings.Theme));
        UpdateThemeChecks();

        // Startstatus
        if (_configService.CreatedDefaults)
            AppendLog($"Ingen settings.json hittades – skapade en med standardvärden: {_configService.SettingsPath}");
        AppendLog($"Token: {(_credentials.HasToken() ? "hittad" : "SAKNAS – sätt via Arkiv ▸ Token...")}");
        var fileToLoad = initialFile ?? (string.IsNullOrWhiteSpace(_settings.DefaultCsvFile) ? null : _settings.DefaultCsvFile);
        if (!string.IsNullOrWhiteSpace(fileToLoad) && File.Exists(fileToLoad))
            LoadFile(fileToLoad);

        // Visa flex-/tidsöversikt från Kleer direkt vid start (i bakgrunden).
        RefreshKleerOverview(verbose: false);

        Application.Run();
        Application.Shutdown();
    }

    // --- Fil & datavisning --------------------------------------------------

    private static void OpenFileDialog()
    {
        var dlg = new OpenDialog("Välj CSV-fil", "Välj en .csv-fil att läsa in")
        {
            CanChooseDirectories = false,
            CanChooseFiles = true,
            AllowsMultipleSelection = false,
        };
        Application.Run(dlg);
        if (!dlg.Canceled && dlg.FilePaths.Count > 0)
        {
            var path = dlg.FilePaths[0];
            if (!path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.ErrorQuery("Fel filtyp", "Välj en fil som slutar på .csv", "OK");
                return;
            }
            LoadFile(path);
        }
    }

    private static void LoadFile(string path)
    {
        try
        {
            var importer = new CsvImporter(_settings.Csv);
            var report = importer.Import(path);
            _entries = report.Entries;
            _currentFile = path;
            _days = _entries.Select(e => e.Date).Distinct().OrderBy(d => d).ToList();
            _loadGeneration++;
            KleerAssignments.Apply(_entries, _settings.Kleer);

            _fileLabel.Text = path;
            UpdateSummary();

            _daysList.SetSource(BuildDayLabels());
            RefreshEntriesForSelectedDay();

            // Spara senast använda fil
            _settings.DefaultCsvFile = path;
            _configService.Save(_settings);

            AppendLog($"Inläst: {Path.GetFileName(path)} – {_entries.Count} poster, {report.SkippedLines} rader överhoppade.");
            foreach (var w in report.Warnings) AppendLog("Varning: " + w);

            // Hämta i bakgrunden hur mycket som redan är inrapporterat/dag i Kleer.
            RefreshReportedDays();
        }
        catch (Exception ex)
        {
            MessageBox.ErrorQuery("Fel vid inläsning", ex.Message, "OK");
        }
    }

    private static void RefreshEntriesForSelectedDay()
    {
        if (_days.Count == 0) { _dayEntries = new(); _entriesList.SetSource(new List<string>()); return; }
        var idx = Math.Clamp(_daysList.SelectedItem, 0, _days.Count - 1);
        var day = _days[idx];
        _dayEntries = _entries.Where(e => e.Date == day).OrderBy(e => e.SourceLine).ToList();
        var rows = _dayEntries.Select(FormatEntryRow).ToList();
        if (rows.Count == 0) rows.Add("(inga poster denna dag)");
        _entriesList.SetSource(rows);
    }

    /// <summary>Bygger etiketterna för dag-listan (CSV-timmar + ev. Kleer-inrapporterat/dag).</summary>
    private static List<string> BuildDayLabels()
        => _days.Select(d =>
        {
            var dayEntries = _entries.Where(e => e.Date == d).ToList();
            var hours = dayEntries.Sum(e => e.Hours);
            string kleer = _kleerReportedByDate.TryGetValue(d, out var rep)
                ? (rep > 0 ? $"K:{rep:0.#}h✓" : "K:0h")
                : "K:?";
            return $"{d:yyyy-MM-dd} {Weekday(d),-4} {dayEntries.Count,2}p {hours,5:0.##}h  {kleer}";
        }).ToList();

    /// <summary>Ritar om dag-listan men behåller markeringar och markören (för oförändrat _days).</summary>
    private static void RenderDays()
    {
        var marks = new bool[_days.Count];
        if (_daysList.Source is not null)
            for (int i = 0; i < _days.Count && i < _daysList.Source.Count; i++)
                marks[i] = _daysList.Source.IsMarked(i);
        var sel = _daysList.SelectedItem;

        _daysList.SetSource(BuildDayLabels());

        if (_daysList.Source is not null)
            for (int i = 0; i < _days.Count && i < _daysList.Source.Count; i++)
                if (marks[i]) _daysList.Source.SetMark(i, true);
        if (sel >= 0 && sel < _days.Count) _daysList.SelectedItem = sel;
    }

    /// <summary>
    /// Hämtar (i bakgrunden) inrapporterade timmar/dag från Kleer för de inlästa dagarna och
    /// visar dem i dag-listan, så man snabbt ser vilka dagar som redan är rapporterade.
    /// </summary>
    private static void RefreshReportedDays()
    {
        if (!_settings.Kleer.Enabled || _days.Count == 0) return;
        var gen = _loadGeneration;
        var days = _days.ToList();
        var (pwd, _) = KleerCredentials().GetToken();
        AppendLog("Hämtar inrapporterade timmar/dag från Kleer...");
        Task.Run(async () =>
        {
            Dictionary<DateOnly, double>? rep = null;
            try
            {
                using var logger = new FileLogger(_settings);
                var kleer = new KleerService(_settings.Kleer, pwd, logger);
                rep = await kleer.GetReportedHoursAsync(days);
            }
            catch { /* ingen giltig session – lämnas som okänt (K:?) */ }

            Application.MainLoop.Invoke(() =>
            {
                if (gen != _loadGeneration) return;   // en annan fil har laddats under tiden
                if (rep is null || rep.Count == 0)
                {
                    AppendLog("Kleer: kunde inte hämta inrapporterade timmar/dag (ingen giltig session).");
                    return;
                }
                _kleerReportedByDate = rep;
                RenderDays();
                var reported = _days.Count(d => _kleerReportedByDate.TryGetValue(d, out var h) && h > 0);
                AppendLog($"Kleer: {reported} av {_days.Count} dagar har redan inrapporterad tid.");
            });
        });
    }

    private static string FormatEntryRow(TimeEntry e)
    {
        var kleerOk = e.Kleer is { } k && k.IsComplete;
        var status = e.Hours <= 0 ? "·" : (kleerOk ? "✓" : "✗");
        var ticket = !string.IsNullOrWhiteSpace(e.AssociatedTicket) ? e.AssociatedTicket!
                   : KleerReportRunner.TicketsOf(e).Count > 0 ? KleerReportRunner.TicketsOf(e)[0]
                   : "[Skapa/Sök]";
        var kleer = kleerOk ? $"{e.Kleer!.ProjectNumber} {e.Kleer.ProjectName}/{e.Kleer.ActivityName}" : "(ingen Kleer-mappning)";

        // Visa både titeln (Titel-kolumnen) och kommentaren (Coment-kolumnen), samt kund (Företag).
        var title = (e.Description ?? "").Trim();
        var comment = (e.JiraComment ?? "").Trim();
        var text = title.Length > 0 && comment.Length > 0 ? $"{title} – {comment}"
                 : title.Length > 0 ? title
                 : comment;

        return $"{status} {ticket,-11} {e.Hours,5:0.##}h  {Trunc(e.CompanyText, 16),-16} {Trunc(text, 30),-30}  → {Trunc(kleer, 24)}";
    }

    /// <summary>Trunkerar en sträng till <paramref name="max"/> tecken med ellips.</summary>
    private static string Trunc(string? s, int max)
    {
        s = (s ?? "").Trim();
        if (s.Length <= max) return s;
        return max <= 1 ? s[..max] : s[..(max - 1)] + "…";
    }

    private static void UpdateSummary()
    {
        var reportable = _entries.Count(e => e.Hours > 0);
        var kleerReady = _entries.Count(e => e.Hours > 0 && e.Kleer is { } k && k.IsComplete);
        var withTicket = _entries.Count(e => !string.IsNullOrWhiteSpace(e.AssociatedTicket));
        _summaryLabel.Text = $"{_entries.Count} poster · {_days.Count} dagar · {kleerReady}/{reportable} klara för Kleer · {withTicket} med Jira-ärende";
    }

    private static HashSet<DateOnly> SelectedDays()
    {
        var set = new HashSet<DateOnly>();
        for (int i = 0; i < _days.Count; i++)
            if (_daysList.Source.IsMarked(i)) set.Add(_days[i]);
        if (set.Count == 0 && _days.Count > 0)
            set.Add(_days[Math.Clamp(_daysList.SelectedItem, 0, _days.Count - 1)]);
        return set;
    }

    // --- Rapportering -------------------------------------------------------

    private static bool _running;

    /// <summary>CredentialStore för Kleer-lösenordet (egna nycklar, separat från Jira-token).</summary>
    private static CredentialStore KleerCredentials()
        => new(_settings.Kleer.CredentialTarget, "kleerPassword", "KLEER_PASSWORD", "kleerEmail");

    private static void StartReport(bool commit)
    {
        if (_running) return;
        if (_entries.Count == 0) { MessageBox.ErrorQuery("Ingen fil", "Öppna en CSV-fil först.", "OK"); return; }

        var days = SelectedDays();
        var label = string.Join(", ", days.OrderBy(d => d).Select(d => d.ToString("yyyy-MM-dd")));

        // Säkerställ aktuell resolvering (ärende + Kleer-mappning) innan filtrering.
        KleerAssignments.Apply(_entries, _settings.Kleer);

        var jiraToReport = ReportRunner.Filter(_entries, days);
        var kleerEnabled = _settings.Kleer.Enabled;
        var kleerToReport = kleerEnabled ? KleerReportRunner.Filter(_entries, days) : new List<TimeEntry>();

        if (jiraToReport.Count == 0 && kleerToReport.Count == 0)
        {
            MessageBox.Query("Inget att rapportera", "De markerade dagarna har inga rapporterbara poster.", "OK");
            return;
        }

        // Spärr: ALLA rader som ska rapporteras (timmar > 0) måste ha Kleer-projekt + aktivitet.
        var unmapped = kleerEnabled ? KleerReportRunner.UnmappedEntries(kleerToReport) : new();
        if (unmapped.Count > 0)
        {
            var rows = string.Join("\n  ", unmapped.Take(12).Select(KleerReportRunner.Label));
            if (unmapped.Count > 12) rows += $"\n  ... och {unmapped.Count - 12} till";
            var msg = $"{unmapped.Count} rad(er) saknar Kleer-projekt/aktivitet:\n  {rows}"
                      + "\n\nSätt det per rad (F2 / Redigera rad) eller i Kleer ▸ Projektmappning innan du rapporterar.";
            if (commit)
            {
                MessageBox.ErrorQuery("Kan inte rapportera", msg, "OK");
                return;   // blockerar HELA den skarpa körningen tills allt är mappat
            }
            AppendLog($"VARNING (Kleer): {unmapped.Count} omappade rader hoppas över.");
        }

        // Jira-token krävs bara om något ska till Jira.
        string? jiraToken = null;
        if (jiraToReport.Count > 0)
        {
            (jiraToken, _) = _credentials.GetToken();
            if (jiraToken is null)
            {
                MessageBox.ErrorQuery("Token saknas", "Ingen Jira-API-token. Sätt den via Arkiv ▸ Token...", "OK");
                return;
            }
        }

        if (commit)
        {
            var ans = MessageBox.Query("Bekräfta skarp rapportering",
                "Rapportera SKARPT?\n\n"
                + $"Jira:  {jiraToReport.Count} poster\n"
                + (kleerEnabled ? $"Kleer: {kleerToReport.Count} poster\n" : "Kleer: (avstängt)\n")
                + $"\nDagar: {label}", "Avbryt", "Rapportera");
            if (ans != 1) return;
        }

        _running = true;
        AppendLog($"--- {(commit ? "SKARP RAPPORTERING" : "DRY-RUN")} ({label}) – Jira: {jiraToReport.Count}, Kleer: {(kleerEnabled ? kleerToReport.Count : 0)} ---");

        var logger = new FileLogger(_settings);
        var receipts = new ReceiptWriter(_settings);
        var jira = jiraToken != null ? new JiraService(_settings.Jira, jiraToken, logger) : null;
        var jiraRunner = jira != null ? new ReportRunner(jira, _settings.Jira, logger, receipts) : null;

        var (kleerPwd, _) = KleerCredentials().GetToken();
        var kleer = new KleerService(_settings.Kleer, kleerPwd, logger);
        var kleerRunner = new KleerReportRunner(kleer, _settings.Kleer, logger, receipts);

        Task.Run(async () =>
        {
            var outcomes = new List<(string target, ReportRunner.RunOutcome outcome)>();
            try
            {
                // --- Jira ---
                if (jiraRunner != null && jiraToReport.Count > 0)
                {
                    if (commit)
                    {
                        var (ok, msg) = await jira!.TestConnectionAsync();
                        AppendLog($"Jira-anslutning: {(ok ? "OK" : "FEL")} – {msg}");
                        if (!ok) { Finish(commit, outcomes, "Avbröt: kunde inte autentisera mot Jira."); return; }
                    }
                    var jo = await jiraRunner.RunAsync(jiraToReport, label, commit,
                        r => AppendLog($"  [Jira]  {(r.DryRun ? "DRY" : r.Success ? "OK" : "FAIL")} {r.Date:yyyy-MM-dd} {r.Ticket} {r.Hours:0.##}h – {r.Message}"));
                    outcomes.Add(("Jira", jo));
                }

                // --- Kleer ---
                if (kleerEnabled && kleerToReport.Count > 0)
                {
                    if (commit)
                    {
                        var (ok, msg) = await kleer.ConnectAsync();
                        AppendLog($"Kleer-anslutning: {(ok ? "OK" : "FEL")} – {msg}");
                        if (!ok) { Finish(commit, outcomes, "Avbröt Kleer: " + msg); return; }
                        if (kleer.Picker != null) _kleerPicker = kleer.Picker;
                    }
                    var ko = await kleerRunner.RunAsync(kleerToReport, label, commit,
                        r => AppendLog($"  [Kleer] {(r.DryRun ? "DRY" : r.Success ? "OK" : "FAIL")} {r.Date:yyyy-MM-dd} {r.Ticket} {r.Hours:0.##}h – {r.Message}"));
                    outcomes.Add(("Kleer", ko));
                }

                Finish(commit, outcomes, null);
            }
            catch (Exception ex)
            {
                AppendLog("FEL: " + ex.Message);
                Finish(commit, outcomes, ex.Message);
            }
            finally { logger.Dispose(); }
        });
    }

    private static void Finish(bool commit, List<(string target, ReportRunner.RunOutcome outcome)> outcomes, string? abortMessage)
    {
        _running = false;
        Application.MainLoop.Invoke(() =>
        {
            var lines = new List<string>();
            var allReceipts = new List<string>();
            foreach (var (target, o) in outcomes)
            {
                lines.Add($"{target}: {o.SuccessCount} ok, {o.FailCount} fel, {o.TotalHours:0.##}h");
                allReceipts.AddRange(o.ReceiptFiles);
            }

            if (abortMessage != null) AppendLog(abortMessage);
            foreach (var l in lines) AppendLog("Klart – " + l);
            foreach (var f in allReceipts) AppendLog("Kvitto: " + f);

            var body = abortMessage ?? "";
            if (lines.Count > 0) body += (body.Length > 0 ? "\n\n" : "") + string.Join("\n", lines);
            if (body.Length == 0) body = "Inget rapporterades.";
            if (allReceipts.Count > 0) body += "\n\nKvitto: " + allReceipts[0];

            MessageBox.Query(commit ? "Rapportering klar" : "Förhandsgranskning klar", body, "OK");

            // Efter skarp rapportering: uppdatera flex-/månadsmätaren och dagarnas Kleer-status.
            if (commit && _settings.Kleer.Enabled)
            {
                RefreshKleerOverview(verbose: false);
                RefreshReportedDays();
            }
        });
    }

    // --- Dialoger -----------------------------------------------------------

    private static void TokenDialog()
    {
        var dlg = new Dialog("Jira – aktivera API-token", 68, 16);
        dlg.Add(new Label("Användare (e-post):") { X = 1, Y = 1 });
        var userField = new TextField(_settings.Jira.Username) { X = 1, Y = 2, Width = Dim.Fill(2) };
        dlg.Add(userField);
        dlg.Add(new Label("API-token (visas ej):") { X = 1, Y = 4 });
        var tokenField = new TextField("") { X = 1, Y = 5, Width = Dim.Fill(2), Secret = true };
        dlg.Add(tokenField);
        var lenLabel = new Label("Längd: 0 tecken") { X = 1, Y = 6, Width = Dim.Fill(2) };
        dlg.Add(lenLabel);
        tokenField.TextChanged += _ =>
            lenLabel.Text = $"Längd: {CleanToken(tokenField.Text?.ToString()).Length} tecken";

        // Läser urklippet direkt i stället för tangent-för-tangent-klistring, som
        // kan tappa tecken i dolda fält (så trunkerade tokens uppstår).
        var paste = new Button("Klistra in från urklipp") { X = 1, Y = 7 };
        paste.Clicked += () =>
        {
            if (!Clipboard.TryGetClipboardData(out var clip) || string.IsNullOrWhiteSpace(clip))
            {
                MessageBox.ErrorQuery("Urklipp",
                    "Urklippet är tomt eller kan inte läsas.\n(Wayland kräver wl-clipboard, X11 xclip/xsel.)", "OK");
                return;
            }
            var cleaned = CleanToken(clip);
            tokenField.Text = cleaned;
            lenLabel.Text = $"Längd: {cleaned.Length} tecken";
        };
        dlg.Add(paste);

        dlg.Add(new Label("Skapa token på id.atlassian.com ▸ Security ▸ API tokens.\nIngen PIN/kod behövs – Jiras svar visas direkt här.\nLagras i systemets nyckelvalv (Secret Service/KWallet).")
        { X = 1, Y = 9, Width = Dim.Fill(2), Height = 3 });

        var save = new Button("Aktivera");
        save.Clicked += () =>
        {
            var user = (userField.Text?.ToString() ?? "").Trim();
            var token = CleanToken(tokenField.Text?.ToString());
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(token))
            {
                MessageBox.ErrorQuery("Saknas", "Fyll i både användare och token.", "OK");
                return;
            }

            // Verifiera mot Jira INNAN något sparas, med användaren från fältet.
            var probeCfg = new JiraSettings { BaseUrl = _settings.Jira.BaseUrl, Username = user };
            var (ok, msg) = RunWithProgress("Aktiverar", "Kontrollerar token mot Jira...", async () =>
            {
                using var logger = new FileLogger(_settings);
                return await new JiraService(probeCfg, token, logger).TestConnectionAsync();
            });

            if (!ok)
            {
                var choice = MessageBox.ErrorQuery("Token avvisad av Jira",
                    $"{msg}\n\nKontrollera att HELA token kom med (se längden i dialogen)\noch att den inte är utgången eller återkallad.", "Ändra", "Spara ändå");
                if (choice != 1) return; // tillbaka till dialogen för rättning
            }

            var where = _credentials.SaveToken(user, token);
            if (!string.Equals(_settings.Jira.Username, user, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Jira.Username = user;
                _configService.Save(_settings);
            }
            AppendLog($"Token aktiverad ({(ok ? "verifierad: " + msg : "EJ verifierad")}) – sparad i: {where} (längd {token.Length}).");
            if (ok) MessageBox.Query("Token aktiverad", $"{msg}\nSparad i: {where}.", "OK");
            Application.RequestStop();
        };
        var cancel = new Button("Avbryt");
        cancel.Clicked += () => Application.RequestStop();
        dlg.AddButton(save);
        dlg.AddButton(cancel);
        Application.Run(dlg);
    }

    /// <summary>Rensar inklistrad token: tar bort all whitespace (radbrytningar och mellanslag som följer med urklipp).</summary>
    private static string CleanToken(string? raw)
        => string.IsNullOrEmpty(raw) ? "" : string.Concat(raw.Where(c => !char.IsWhiteSpace(c)));

    private static void AboutDialog()
        => MessageBox.Query("Om", $"Systematiq Time Reporter v{Cli.HelpText.Version}\nTidsrapportering till Jira + Kleer från CSV.\n\nTema: {_settings.Theme}\nInställningar: {_configService.SettingsPath}", "OK");

    // --- Kleer --------------------------------------------------------------

    /// <summary>Kör ett asynkront arbete med en modal "vänta"-ruta och returnerar resultatet.</summary>
    private static T RunWithProgress<T>(string title, string message, Func<Task<T>> work)
    {
        T result = default!;
        var dlg = new Dialog(title, Math.Min(64, Application.Driver.Cols - 4), 7);
        dlg.Add(new Label(message) { X = 1, Y = 1, Width = Dim.Fill(2) });
        Task.Run(async () =>
        {
            try { result = await work(); }
            catch { /* fel hanteras av anroparen via resultatet */ }
            finally { Application.MainLoop.Invoke(() => Application.RequestStop(dlg)); }
        });
        Application.Run(dlg);
        return result;
    }

    /// <summary>Hämtar Kleer-projekt/aktiviteter (live → cache) och uppdaterar <see cref="_kleerPicker"/>.</summary>
    private static void RefreshKleerPicker(bool verbose)
    {
        var (pwd, _) = KleerCredentials().GetToken();
        var (ok, msg, picker) = RunWithProgress("Kleer", "Ansluter och hämtar projekt/aktiviteter...",
            async () =>
            {
                using var logger = new FileLogger(_settings);
                var kleer = new KleerService(_settings.Kleer, pwd, logger);
                var (connected, m) = await kleer.ConnectAsync();
                if (connected && kleer.Picker != null) return (true, m, kleer.Picker);
                return (false, m, kleer.LoadCachedPicker());
            });

        if (picker != null)
        {
            _kleerPicker = picker;
            var src = ok ? "live" : "cache";
            AppendLog($"Kleer: {(ok ? "ansluten" : "kunde inte ansluta")} – {msg}. Projekt/aktiviteter ({src}): {picker.Projects.Count}/{picker.Activities.Count}.");
            if (verbose)
                MessageBox.Query("Kleer",
                    $"{(ok ? "Ansluten." : "Använder cachad lista.")}\n{msg}\n\nProjekt: {picker.Projects.Count}\nAktiviteter: {picker.Activities.Count}", "OK");
        }
        else
        {
            AppendLog("Kleer: " + msg);
            if (verbose)
                MessageBox.ErrorQuery("Kleer", msg + "\n\nFyll i konto under Kleer ▸ Konto, eller lägg en cookie i kleer-cookie.txt.", "OK");
        }
    }

    /// <summary>Hämtar och visar flex-/tidsöversikt från Kleer (i bakgrunden) i loggen.</summary>
    private static void RefreshKleerOverview(bool verbose)
    {
        if (!_settings.Kleer.Enabled)
        {
            if (verbose) MessageBox.Query("Kleer", "Kleer är avstängt. Aktivera under Kleer ▸ Konto.", "OK");
            return;
        }
        var (pwd, _) = KleerCredentials().GetToken();
        AppendLog("Hämtar Kleer-översikt...");
        Task.Run(async () =>
        {
            KleerOverview? ov = null;
            KleerPicker? picker = null;
            try
            {
                using var logger = new FileLogger(_settings);
                var kleer = new KleerService(_settings.Kleer, pwd, logger);
                ov = await kleer.GetOverviewAsync(DateOnly.FromDateTime(DateTime.Now));
                picker = kleer.Picker;
            }
            catch { /* visas som "ingen session" nedan */ }

            Application.MainLoop.Invoke(() =>
            {
                if (picker is not null) _kleerPicker = picker;   // passa på att cacha picker
                _lastOverview = ov;
                UpdateKleerMeter(ov);
                if (ov is null)
                {
                    AppendLog("Kleer-översikt: ingen giltig session – logga in via Kleer ▸ Konto.");
                    if (verbose) MessageBox.ErrorQuery("Kleer", "Kunde inte hämta översikt.\nLogga in via Kleer ▸ Konto.", "OK");
                    return;
                }
                var lines = KleerService.OverviewLines(ov);
                foreach (var l in lines) AppendLog(l);
                if (verbose) MessageBox.Query("Kleer – flex-översikt", string.Join("\n", lines), "OK");
            });
        });
    }

    /// <summary>Uppdaterar den alltid synliga mätaren (flex-rad + månadens progress-bar).</summary>
    private static void UpdateKleerMeter(KleerOverview? o)
    {
        static string Hm(double h) => KleerService.FormatHm(h);
        static string Flex(double h) => (h >= 0 ? "+" : "") + KleerService.FormatHm(h);

        if (o is null)
        {
            _flexLabel.Text = "Flex: (ingen Kleer-session – sätt konto under Kleer ▸ Konto)";
            _monthMeterLabel.Text = "Denna månad: –";
            _monthBar.Fraction = 0f;
            return;
        }
        _flexLabel.Text = $"Flex i år: {Flex(o.YearFlex)}   månad: {Flex(o.MonthFlex)}   vecka: {Flex(o.WeekFlex)}   komptid: {(string.IsNullOrEmpty(o.TotalFlex) ? "—" : o.TotalFlex)}";
        _monthMeterLabel.Text = $"Månad: {Hm(o.MonthReportedFull)} / {Hm(o.MonthExpectedFull)} h";
        _monthBar.Fraction = o.MonthExpectedFull > 0
            ? (float)Math.Min(1.0, o.MonthReportedFull / o.MonthExpectedFull)
            : 0f;
        _kleerFrame.SetNeedsDisplay();
    }

    private static void KleerAccountDialog()
    {
        var dlg = new Dialog("Kleer – konto & inloggning", 66, 15);
        var enabled = new CheckBox("Kleer aktiverad (rapportera även till Kleer)") { X = 1, Y = 0, Checked = _settings.Kleer.Enabled };
        dlg.Add(enabled);
        dlg.Add(new Label("E-post:") { X = 1, Y = 2 });
        var emailField = new TextField(string.IsNullOrWhiteSpace(_settings.Kleer.Email) ? _settings.Jira.Username : _settings.Kleer.Email)
            { X = 1, Y = 3, Width = Dim.Fill(2) };
        dlg.Add(emailField);
        dlg.Add(new Label("Lösenord (visas ej, lagras i Credential Manager):") { X = 1, Y = 5 });
        var pwdField = new TextField("") { X = 1, Y = 6, Width = Dim.Fill(2), Secret = true };
        dlg.Add(pwdField);
        dlg.Add(new Label("Lämna lösenordet tomt för att behålla det redan sparade.") { X = 1, Y = 8 });

        var save = new Button("Spara & logga in");
        save.Clicked += () =>
        {
            _settings.Kleer.Enabled = enabled.Checked;
            var email = (emailField.Text?.ToString() ?? "").Trim();
            var pwd = (pwdField.Text?.ToString() ?? "").Trim();
            if (string.IsNullOrWhiteSpace(email)) { MessageBox.ErrorQuery("Saknas", "Fyll i e-post.", "OK"); return; }
            _settings.Kleer.Email = email;
            if (!string.IsNullOrEmpty(pwd)) KleerCredentials().SaveToken(email, pwd);
            try { _configService.Save(_settings); } catch (Exception ex) { AppendLog("Kunde inte spara: " + ex.Message); }
            AppendLog($"Kleer-konto sparat ({email}). Testar anslutning...");
            RefreshKleerPicker(verbose: true);   // nästlad vänta-/resultatruta över denna dialog
            RefreshKleerOverview(verbose: false); // visa flex-översikt i loggen efter inloggning
            Application.RequestStop();
        };
        var cancel = new Button("Avbryt");
        cancel.Clicked += () => Application.RequestStop();
        dlg.AddButton(save);
        dlg.AddButton(cancel);
        Application.Run(dlg);
    }

    private static void KleerMappingDialog()
    {
        if (_entries.Count == 0) { MessageBox.ErrorQuery("Ingen fil", "Öppna en CSV-fil först.", "OK"); return; }

        // Säkerställ att vi har projekt/aktiviteter (live → cache).
        if (_kleerPicker == null) RefreshKleerPicker(verbose: false);
        if (_kleerPicker == null || _kleerPicker.Projects.Count == 0)
        {
            MessageBox.ErrorQuery("Kleer", "Kunde inte hämta projekt/aktiviteter.\nLogga in via Kleer ▸ Konto först.", "OK");
            return;
        }
        var picker = _kleerPicker;
        var projectDisplays = picker.Projects.Select(p => p.Display).ToList();

        // Distinkta Jira-ärenden i filen.
        var tickets = _entries.Where(e => e.HasJiraTicket)
                              .SelectMany(KleerReportRunner.TicketsOf)
                              .Select(t => t.ToUpperInvariant())
                              .Distinct()
                              .OrderBy(t => t)
                              .ToList();
        if (tickets.Count == 0)
        {
            MessageBox.Query("Kleer", "Filen innehåller inga Jira-ärenden att mappa.", "OK");
            return;
        }

        // Arbetskopia (sparas först när användaren klickar Spara).
        var work = new Dictionary<string, KleerTicketMapping>();
        foreach (var t in tickets)
        {
            work[t] = _settings.Kleer.TicketMappings.TryGetValue(t, out var m)
                ? new KleerTicketMapping
                {
                    ProjectId = m.ProjectId, ProjectName = m.ProjectName, ProjectNumber = m.ProjectNumber,
                    ClientName = m.ClientName, ActivityId = m.ActivityId, ActivityName = m.ActivityName,
                    Billable = m.Billable, RequiresInternalComment = m.RequiresInternalComment,
                }
                : new KleerTicketMapping();
        }

        var height = Math.Min(28, Math.Max(16, Application.Driver.Rows - 2));
        var dlg = new Dialog("Kleer – projektmappning", Math.Min(104, Application.Driver.Cols - 2), height);

        var info = new Label("Markera ett Jira-ärende och välj Kleer-projekt + aktivitet via dropdown. ✓ = klart.")
            { X = 1, Y = 0, Width = Dim.Fill(1) };

        var leftFrame = new FrameView("Jira-ärenden") { X = 0, Y = 1, Width = Dim.Percent(42), Height = Dim.Fill(3) };
        var ticketList = new ListView(new List<string>()) { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill() };
        leftFrame.Add(ticketList);

        var rightFrame = new FrameView("Mappning för valt ärende") { X = Pos.Right(leftFrame), Y = 1, Width = Dim.Fill(), Height = Dim.Fill(3) };
        var ticketLabel = new Label("") { X = 1, Y = 0, Width = Dim.Fill(1) };
        rightFrame.Add(ticketLabel);
        rightFrame.Add(new Label("Projekt:") { X = 1, Y = 1 });
        var projectCombo = new ComboBox { X = 1, Y = 2, Width = Dim.Fill(2), Height = 6 };
        rightFrame.Add(projectCombo);
        rightFrame.Add(new Label("Aktivitet:") { X = 1, Y = 8 });
        var activityCombo = new ComboBox { X = 1, Y = 9, Width = Dim.Fill(2), Height = 6 };
        rightFrame.Add(activityCombo);

        var status = new Label("") { X = 1, Y = Pos.AnchorEnd(1), Width = Dim.Fill(1) };
        dlg.Add(info, leftFrame, rightFrame, status);

        // Delat tillstånd (closures fångar variablerna by-ref).
        var current = tickets[0];
        var acts = new List<KleerActivity>();   // aktuell aktivitetslista (matchar activityCombo)
        var suppress = false;                    // hindrar event-loopar vid programmatiskt val

        string TicketRow(string t)
        {
            var m = work[t];
            return $"{(m.IsComplete ? "✓" : "✗")} {t,-12} {(m.IsComplete ? m.Summary : "(ej mappad)")}";
        }
        void RefreshTicketList()
        {
            var prev = suppress; suppress = true;
            var sel = ticketList.SelectedItem;
            ticketList.SetSource(tickets.Select(TicketRow).ToList());
            if (sel >= 0 && sel < tickets.Count) ticketList.SelectedItem = sel;
            suppress = prev;
            status.Text = $"{tickets.Count(t => work[t].IsComplete)}/{tickets.Count} ärenden mappade.";
        }
        void LoadTicketIntoCombos(string t)
        {
            suppress = true;
            current = t;
            ticketLabel.Text = $"Ärende: {t}";
            var m = work[t];

            projectCombo.SetSource(projectDisplays);   // återställer intern selektion
            var pIdx = m.ProjectId != 0 ? picker.Projects.FindIndex(p => p.Id == m.ProjectId) : -1;
            if (pIdx >= 0) { projectCombo.SelectedItem = pIdx; projectCombo.Text = projectDisplays[pIdx]; }
            else projectCombo.Text = "";

            var proj = picker.FindProject(m.ProjectId);
            acts = proj != null ? picker.ActivitiesFor(proj) : new List<KleerActivity>();
            activityCombo.SetSource(acts.Select(a => a.Display).ToList());
            var aIdx = !string.IsNullOrEmpty(m.ActivityId) ? acts.FindIndex(a => a.Id == m.ActivityId) : -1;
            if (aIdx >= 0) { activityCombo.SelectedItem = aIdx; activityCombo.Text = acts[aIdx].Display; }
            else activityCombo.Text = "";

            suppress = false;
        }

        ticketList.SelectedItemChanged += _ =>
        {
            if (suppress) return;
            var idx = ticketList.SelectedItem;
            if (idx >= 0 && idx < tickets.Count) LoadTicketIntoCombos(tickets[idx]);
        };

        projectCombo.SelectedItemChanged += e =>
        {
            if (suppress) return;
            if (e.Item < 0 || e.Item >= picker.Projects.Count) return;
            var p = picker.Projects[e.Item];
            var m = work[current];
            m.ProjectId = p.Id; m.ProjectName = p.Name; m.ProjectNumber = p.Number; m.ClientName = p.ClientName;

            suppress = true;
            acts = picker.ActivitiesFor(p);
            activityCombo.SetSource(acts.Select(a => a.Display).ToList());
            var keep = string.IsNullOrEmpty(m.ActivityId) ? -1 : acts.FindIndex(a => a.Id == m.ActivityId);
            if (keep >= 0) { activityCombo.SelectedItem = keep; activityCombo.Text = acts[keep].Display; }
            else { m.ActivityId = ""; m.ActivityName = ""; m.RequiresInternalComment = false; activityCombo.Text = ""; }
            suppress = false;

            RefreshTicketList();
        };

        activityCombo.SelectedItemChanged += e =>
        {
            if (suppress) return;
            if (e.Item < 0 || e.Item >= acts.Count) return;
            var a = acts[e.Item];
            var m = work[current];
            m.ActivityId = a.Id; m.ActivityName = a.Name; m.Billable = a.Billable; m.RequiresInternalComment = a.RequiresInternalComment;
            RefreshTicketList();
        };

        RefreshTicketList();
        suppress = true; ticketList.SelectedItem = 0; suppress = false;
        LoadTicketIntoCombos(tickets[0]);

        var save = new Button("Spara");
        save.Clicked += () =>
        {
            foreach (var kv in work) _settings.Kleer.TicketMappings[kv.Key] = kv.Value;
            try
            {
                _configService.Save(_settings);
                AppendLog($"Kleer-mappning sparad: {tickets.Count(t => work[t].IsComplete)}/{tickets.Count} ärenden mappade.");
                Application.RequestStop();
            }
            catch (Exception ex) { MessageBox.ErrorQuery("Kunde inte spara", ex.Message, "OK"); }
        };
        var close = new Button("Stäng");
        close.Clicked += () => Application.RequestStop();
        dlg.AddButton(save);
        dlg.AddButton(close);

        Application.Run(dlg);
        KleerAssignments.Apply(_entries, _settings.Kleer);
        RefreshEntriesForSelectedDay();
        UpdateSummary();
    }

    /// <summary>Säkerställer att _kleerPicker är laddad (live → cache).</summary>
    private static bool EnsureKleerPickerLoaded()
    {
        if (_kleerPicker is null) RefreshKleerPicker(verbose: false);
        return _kleerPicker is { Projects.Count: > 0 };
    }

    // --- Per-rad-redigering: skapa/sök/koppla ärende + sätt Kleer -----------

    private static void EditSelectedRow()
    {
        if (_dayEntries.Count == 0) { MessageBox.Query("Ingen rad", "Markera en post i listan först.", "OK"); return; }
        var idx = _entriesList.SelectedItem;
        if (idx < 0 || idx >= _dayEntries.Count) return;
        RowDialog(_dayEntries[idx]);
    }

    private static void RowDialog(TimeEntry e)
    {
        var csvTickets = KleerReportRunner.TicketsOf(e);
        var hasCsvTicket = csvTickets.Count > 0;

        var dlg = new Dialog("Rad-åtgärder", 80, 17);
        var info = new Label("") { X = 1, Y = 0, Width = Dim.Fill(1), Height = 6 };
        dlg.Add(info);

        void RefreshInfo()
        {
            KleerAssignments.Apply(_entries, _settings.Kleer);
            var ticket = !string.IsNullOrWhiteSpace(e.AssociatedTicket) ? e.AssociatedTicket!
                       : hasCsvTicket ? csvTickets[0] : "(inget)";
            var kleer = e.Kleer is { } k && k.IsComplete
                ? $"{k.ProjectNumber} {k.ProjectName} / {k.ActivityName}" : "(ingen – krävs för Kleer)";
            info.Text =
                $"Datum:    {e.Date:yyyy-MM-dd}   Tid: {e.Hours:0.##}h\n" +
                $"Text:     {(string.IsNullOrWhiteSpace(e.JiraComment) ? e.Description : e.JiraComment)}\n" +
                $"Kategori: {e.CategoryKey}\n" +
                $"Jira:     {ticket}{(hasCsvTicket ? "  (ur CSV)" : "")}\n" +
                $"Kleer:    {kleer}";
            RefreshEntriesForSelectedDay();
            UpdateSummary();
        }
        RefreshInfo();

        var y = 7;
        Button Add(string text, Action onClick)
        {
            var b = new Button(text) { X = 1, Y = y++ };
            b.Clicked += onClick;
            dlg.Add(b);
            return b;
        }

        if (!hasCsvTicket)
        {
            Add("Skapa nytt Jira-ärende...", () => { if (CreateIssueForRow(e)) RefreshInfo(); });
            Add("Sök / koppla befintligt ärende...", () =>
            {
                var key = SearchIssueDialog("Sök Jira-ärende att koppla", selectMode: false);
                if (!string.IsNullOrEmpty(key)) { AssociateTicketWithRow(e, key); RefreshInfo(); }
            });
            if (!string.IsNullOrWhiteSpace(e.AssociatedTicket))
                Add("Ta bort kopplat ärende", () => { AssociateTicketWithRow(e, ""); RefreshInfo(); });
        }

        Add("Sätt Kleer projekt + aktivitet...", () => { if (SetRowKleer(e)) RefreshInfo(); });

        var close = new Button("Stäng");
        close.Clicked += () => Application.RequestStop();
        dlg.AddButton(close);
        Application.Run(dlg);
    }

    /// <summary>Kopplar (eller rensar) ett associerat ärende för radens kategori och sparar.</summary>
    private static void AssociateTicketWithRow(TimeEntry e, string key)
    {
        var map = KleerAssignments.CategoryMappingFor(e, _settings.Kleer);
        map.AssociatedTicket = key.Trim().ToUpperInvariant();
        try { _configService.Save(_settings); } catch (Exception ex) { AppendLog("Kunde inte spara: " + ex.Message); }
        AppendLog(string.IsNullOrEmpty(key)
            ? $"Kopplat ärende borttaget för kategori '{e.CategoryKey}'."
            : $"Kopplade {map.AssociatedTicket} till kategori '{e.CategoryKey}'.");
    }

    /// <summary>Öppnar Kleer-dropdowns för raden; sparar till ticket- eller kategori-mappning.</summary>
    private static bool SetRowKleer(TimeEntry e)
    {
        var csv = KleerReportRunner.TicketsOf(e);
        KleerTicketMapping target;
        string title;
        if (csv.Count > 0)
        {
            var key = csv[0].ToUpperInvariant();
            if (!_settings.Kleer.TicketMappings.TryGetValue(key, out target!)) { target = new(); _settings.Kleer.TicketMappings[key] = target; }
            title = $"Kleer-mappning för {key}";
        }
        else
        {
            target = KleerAssignments.CategoryMappingFor(e, _settings.Kleer);
            title = "Kleer-mappning för kategori: " + e.CategoryKey;
        }
        if (!PickKleerMapping(title, target)) return false;
        try { _configService.Save(_settings); } catch (Exception ex) { AppendLog("Kunde inte spara: " + ex.Message); }
        AppendLog($"Kleer-mappning satt: {target.ProjectNumber} {target.ProjectName} / {target.ActivityName}.");
        return true;
    }

    /// <summary>Två dropdowns (projekt + aktivitet). Skriver valet till <paramref name="target"/>. Returnerar true om sparat.</summary>
    private static bool PickKleerMapping(string title, KleerTicketMapping target)
    {
        if (!EnsureKleerPickerLoaded())
        {
            MessageBox.ErrorQuery("Kleer", "Kunde inte hämta projekt/aktiviteter.\nLogga in via Kleer ▸ Konto först.", "OK");
            return false;
        }
        var picker = _kleerPicker!;
        var projectDisplays = picker.Projects.Select(p => p.Display).ToList();

        var dlg = new Dialog(title, 82, 16);
        dlg.Add(new Label("Projekt:") { X = 1, Y = 0 });
        var projectCombo = new ComboBox { X = 1, Y = 1, Width = Dim.Fill(2), Height = 6 };
        projectCombo.SetSource(projectDisplays);
        dlg.Add(projectCombo);
        dlg.Add(new Label("Aktivitet:") { X = 1, Y = 7 });
        var activityCombo = new ComboBox { X = 1, Y = 8, Width = Dim.Fill(2), Height = 6 };
        dlg.Add(activityCombo);

        var acts = new List<KleerActivity>();
        var suppress = false;

        void LoadActs(KleerProject? p, string keepActId)
        {
            acts = p != null ? picker.ActivitiesFor(p) : new List<KleerActivity>();
            activityCombo.SetSource(acts.Select(a => a.Display).ToList());
            var ai = string.IsNullOrEmpty(keepActId) ? -1 : acts.FindIndex(a => a.Id == keepActId);
            if (ai >= 0) { activityCombo.SelectedItem = ai; activityCombo.Text = acts[ai].Display; }
            else activityCombo.Text = "";
        }

        suppress = true;
        var pIdx = target.ProjectId != 0 ? picker.Projects.FindIndex(p => p.Id == target.ProjectId) : -1;
        if (pIdx >= 0) { projectCombo.SelectedItem = pIdx; projectCombo.Text = projectDisplays[pIdx]; }
        LoadActs(pIdx >= 0 ? picker.Projects[pIdx] : null, target.ActivityId);
        suppress = false;

        projectCombo.SelectedItemChanged += ev =>
        {
            if (suppress) return;
            if (ev.Item < 0 || ev.Item >= picker.Projects.Count) return;
            suppress = true; LoadActs(picker.Projects[ev.Item], ""); suppress = false;
        };

        var saved = false;
        var ok = new Button("OK");
        ok.Clicked += () =>
        {
            var pi = projectCombo.SelectedItem;
            var ai = activityCombo.SelectedItem;
            if (pi < 0 || pi >= picker.Projects.Count) { MessageBox.ErrorQuery("Kleer", "Välj ett projekt.", "OK"); return; }
            if (ai < 0 || ai >= acts.Count) { MessageBox.ErrorQuery("Kleer", "Välj en aktivitet.", "OK"); return; }
            var p = picker.Projects[pi]; var a = acts[ai];
            target.ProjectId = p.Id; target.ProjectName = p.Name; target.ProjectNumber = p.Number; target.ClientName = p.ClientName;
            target.ActivityId = a.Id; target.ActivityName = a.Name; target.Billable = a.Billable; target.RequiresInternalComment = a.RequiresInternalComment;
            saved = true; Application.RequestStop();
        };
        var cancel = new Button("Avbryt");
        cancel.Clicked += () => Application.RequestStop();
        dlg.AddButton(ok);
        dlg.AddButton(cancel);
        Application.Run(dlg);
        return saved;
    }

    /// <summary>Hämtar (en gång) Jira-projekt + mitt accountId. Returnerar false om det misslyckas.</summary>
    private static bool EnsureJiraMeta()
    {
        if (_jiraProjects is { Count: > 0 }) return true;
        var (token, _) = _credentials.GetToken();
        if (token is null) { MessageBox.ErrorQuery("Token saknas", "Ingen Jira-API-token. Sätt den via Arkiv ▸ Token...", "OK"); return false; }
        var (projects, me) = RunWithProgress("Jira", "Hämtar projekt...", async () =>
        {
            using var logger = new FileLogger(_settings);
            var jira = new JiraService(_settings.Jira, token, logger);
            var ps = await jira.GetCreatableProjectsAsync();
            var acc = await jira.GetMyAccountIdAsync();
            return (ps, acc);
        });
        if (projects.Count == 0) { MessageBox.ErrorQuery("Jira", "Kunde inte hämta projekt från Jira.", "OK"); return false; }
        _jiraProjects = projects;
        _myAccountId = me;
        return true;
    }

    /// <summary>Skapa-dialog. Skapar ärendet skarpt och kopplar det till radens kategori. Returnerar true vid lyckat.</summary>
    private static bool CreateIssueForRow(TimeEntry e)
    {
        if (!EnsureJiraMeta()) return false;
        var (token, _) = _credentials.GetToken();
        if (token is null) return false;
        var projects = _jiraProjects!;

        var dlg = new Dialog("Skapa Jira-ärende", 86, 22);
        dlg.Add(new Label("Projekt:") { X = 1, Y = 0 });
        var projCombo = new ComboBox { X = 1, Y = 1, Width = Dim.Fill(2), Height = 5 };
        projCombo.SetSource(projects.Select(p => p.Display).ToList());
        dlg.Add(projCombo);
        dlg.Add(new Label("Ärendetyp:") { X = 1, Y = 6 });
        var typeCombo = new ComboBox { X = 1, Y = 7, Width = 36, Height = 5 };
        dlg.Add(typeCombo);
        dlg.Add(new Label("Sammanfattning:") { X = 1, Y = 12 });
        var summaryField = new TextField(e.Description) { X = 1, Y = 13, Width = Dim.Fill(2) };
        dlg.Add(summaryField);
        dlg.Add(new Label("Tilldelad:") { X = 1, Y = 14 });
        var assigneeCombo = new ComboBox { X = 1, Y = 15, Width = 40, Height = 4 };
        dlg.Add(assigneeCombo);
        var parentCheck = new CheckBox("Förälder:") { X = 1, Y = 19 };
        dlg.Add(parentCheck);
        var parentLabel = new Label("(ingen)") { X = 14, Y = 19, Width = 24 };
        dlg.Add(parentLabel);
        var parentBtn = new Button("Välj...") { X = 40, Y = 19 };
        var parentKey = "";
        parentBtn.Clicked += () =>
        {
            var k = SearchIssueDialog("Välj förälder-ärende", selectMode: true);
            if (!string.IsNullOrEmpty(k)) { parentKey = k; parentLabel.Text = k; parentCheck.Checked = true; }
        };
        dlg.Add(parentBtn);

        var types = new List<JiraIssueType>();
        var users = new List<JiraUser>();

        void LoadProject(JiraProject p)
        {
            types = p.IssueTypes;
            typeCombo.SetSource(types.Select(t => t.Display).ToList());
            var ti = types.FindIndex(t => t.Name.Equals(_settings.Jira.DefaultCreateIssueType, StringComparison.OrdinalIgnoreCase));
            if (ti < 0) ti = types.FindIndex(t => !t.Subtask && t.HierarchyLevel == 0);
            if (ti < 0 && types.Count > 0) ti = 0;
            if (ti >= 0) { typeCombo.SelectedItem = ti; typeCombo.Text = types[ti].Display; }

            users = RunWithProgress("Jira", $"Hämtar användare för {p.Key}...", async () =>
            {
                using var logger = new FileLogger(_settings);
                var jira = new JiraService(_settings.Jira, token, logger);
                return await jira.GetAssignableUsersAsync(p.Key);
            });
            assigneeCombo.SetSource(users.Select(u => u.Display).ToList());
            var mi = string.IsNullOrEmpty(_myAccountId) ? -1 : users.FindIndex(u => u.AccountId == _myAccountId);
            if (mi >= 0) { assigneeCombo.SelectedItem = mi; assigneeCombo.Text = users[mi].Display; }
        }

        projCombo.SelectedItemChanged += ev =>
        {
            if (ev.Item < 0 || ev.Item >= projects.Count) return;
            LoadProject(projects[ev.Item]);
        };

        // Förvalt projekt
        var defIdx = projects.FindIndex(p => p.Key.Equals(_settings.Jira.DefaultCreateProjectKey, StringComparison.OrdinalIgnoreCase));
        if (defIdx < 0) defIdx = 0;
        projCombo.SelectedItem = defIdx; projCombo.Text = projects[defIdx].Display;
        LoadProject(projects[defIdx]);

        var created = false;
        var create = new Button("Skapa");
        create.Clicked += () =>
        {
            var pi = projCombo.SelectedItem; var ti = typeCombo.SelectedItem;
            var summary = (summaryField.Text?.ToString() ?? "").Trim();
            if (pi < 0 || pi >= projects.Count) { MessageBox.ErrorQuery("Jira", "Välj ett projekt.", "OK"); return; }
            if (ti < 0 || ti >= types.Count) { MessageBox.ErrorQuery("Jira", "Välj en ärendetyp.", "OK"); return; }
            if (string.IsNullOrWhiteSpace(summary)) { MessageBox.ErrorQuery("Jira", "Fyll i en sammanfattning.", "OK"); return; }
            var proj = projects[pi]; var type = types[ti];
            var ai = assigneeCombo.SelectedItem;
            var assignee = (ai >= 0 && ai < users.Count) ? users[ai].AccountId : (_myAccountId.Length > 0 ? _myAccountId : null);
            var parent = parentCheck.Checked && !string.IsNullOrEmpty(parentKey) ? parentKey : null;

            var (ok, key, msg) = RunWithProgress("Jira", $"Skapar ärende i {proj.Key}...", async () =>
            {
                using var logger = new FileLogger(_settings);
                var jira = new JiraService(_settings.Jira, token, logger);
                return await jira.CreateIssueAsync(proj.Key, type.Id, summary, e.Description, assignee, parent);
            });

            if (ok)
            {
                AssociateTicketWithRow(e, key);
                created = true;
                AppendLog($"Skapade {key} ({proj.Key}/{type.Name}) och kopplade till kategori '{e.CategoryKey}'.");
                Application.RequestStop();
            }
            else
            {
                MessageBox.ErrorQuery("Kunde inte skapa ärende", msg, "OK");
            }
        };
        var cancel = new Button("Avbryt");
        cancel.Clicked += () => Application.RequestStop();
        dlg.AddButton(create);
        dlg.AddButton(cancel);
        Application.Run(dlg);
        return created;
    }

    /// <summary>Sök-dialog. Returnerar vald ärendenyckel eller "" om avbrutet.</summary>
    private static string SearchIssueDialog(string title, bool selectMode)
    {
        var (token, _) = _credentials.GetToken();
        if (token is null) { MessageBox.ErrorQuery("Token saknas", "Ingen Jira-API-token. Sätt den via Arkiv ▸ Token...", "OK"); return ""; }

        var dlg = new Dialog(title, 92, Math.Min(24, Math.Max(16, Application.Driver.Rows - 4)));
        dlg.Add(new Label("Sök (text eller ärendenyckel):") { X = 1, Y = 0 });
        var queryField = new TextField("") { X = 1, Y = 1, Width = Dim.Fill(2) };
        dlg.Add(queryField);

        var results = new List<JiraIssueRef>();
        var listFrame = new FrameView("Träffar") { X = 0, Y = 3, Width = Dim.Fill(), Height = Dim.Fill(3) };
        var list = new ListView(new List<string>()) { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill() };
        listFrame.Add(list);
        dlg.Add(listFrame);

        void Search(string jql)
        {
            results = RunWithProgress("Jira", "Söker...", async () =>
            {
                using var logger = new FileLogger(_settings);
                var jira = new JiraService(_settings.Jira, token, logger);
                return await jira.SearchIssuesAsync(jql, 40);
            });
            list.SetSource(results.Count > 0 ? results.Select(r => r.Display).ToList() : new List<string> { "(inga träffar)" });
        }

        var picked = "";
        void Use()
        {
            var i = list.SelectedItem;
            if (i >= 0 && i < results.Count) { picked = results[i].Key; Application.RequestStop(); }
        }
        list.OpenSelectedItem += _ => Use();

        var btnText = new Button("Sök text") { X = 1, Y = Pos.AnchorEnd(1) };
        btnText.Clicked += () =>
        {
            var q = (queryField.Text?.ToString() ?? "").Trim();
            if (string.IsNullOrEmpty(q)) return;
            var jql = JiraService.ExtractTickets(q).Count > 0
                ? $"key = {JiraService.ExtractTickets(q)[0]}"
                : $"text ~ \"{q.Replace("\"", "\\\"")}\" ORDER BY updated DESC";
            Search(jql);
        };
        var btnMine = new Button("Mina ärenden") { X = Pos.Right(btnText) + 2, Y = Pos.AnchorEnd(1) };
        btnMine.Clicked += () => Search("assignee = currentUser() ORDER BY updated DESC");
        var btnUse = new Button("Använd") { X = Pos.Right(btnMine) + 2, Y = Pos.AnchorEnd(1) };
        btnUse.Clicked += Use;
        var btnCancel = new Button("Avbryt") { X = Pos.Right(btnUse) + 2, Y = Pos.AnchorEnd(1) };
        btnCancel.Clicked += () => Application.RequestStop();
        dlg.Add(btnText, btnMine, btnUse, btnCancel);

        Application.Run(dlg);
        return picked;
    }

    // --- Teman --------------------------------------------------------------

    private static void ApplyTheme(AppTheme t)
    {
        var baseS = t.BaseScheme();
        Colors.Base = baseS;
        Colors.TopLevel = baseS;
        Colors.Menu = t.MenuScheme();
        Colors.Dialog = t.DialogScheme();
        Colors.Error = t.ErrorScheme();

        Application.Top.ColorScheme = baseS;
        _menu.ColorScheme = Colors.Menu;
        _status.ColorScheme = Colors.Menu;
        _win.ColorScheme = baseS;
        _kleerFrame.ColorScheme = baseS;
        _monthBar.ColorScheme = baseS;
        _daysFrame.ColorScheme = baseS;
        _entriesFrame.ColorScheme = baseS;
        _logFrame.ColorScheme = baseS;
        _daysList.ColorScheme = baseS;
        _entriesList.ColorScheme = baseS;
        _logView.ColorScheme = baseS;

        Application.Top.SetNeedsDisplay();
        Application.Refresh();
    }

    private static void SetTheme(string name)
    {
        var t = AppTheme.ByName(name);
        _settings.Theme = t.Name;
        try { _configService.Save(_settings); } catch (Exception ex) { AppendLog("Kunde inte spara tema: " + ex.Message); }
        ApplyTheme(t);
        UpdateThemeChecks();
        AppendLog($"Tema: {t.Name}");
    }

    private static void UpdateThemeChecks()
    {
        foreach (var mi in _themeItems)
            mi.Checked = string.Equals(mi.Title?.ToString(), _settings.Theme, StringComparison.OrdinalIgnoreCase);
    }

    // --- Inställningar (hela settings.json) ---------------------------------

    private static void SettingsDialog()
    {
        int height = Math.Min(26, Math.Max(12, Application.Driver.Rows - 2));
        var dlg = new Dialog("Inställningar (settings.json)", 78, height);

        var sv = new ScrollView
        {
            X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill(1),
            ShowVerticalScrollIndicator = true,
            ShowHorizontalScrollIndicator = false,
        };

        int y = 0;
        TextField AddText(string label, string? value)
        {
            sv.Add(new Label(label + ":") { X = 1, Y = y, Width = 22 });
            var tf = new TextField(value ?? "") { X = 24, Y = y, Width = 48 };
            sv.Add(tf);
            y += 1;
            return tf;
        }
        CheckBox AddCheck(string label, bool value)
        {
            var cb = new CheckBox(label) { X = 1, Y = y, Checked = value };
            sv.Add(cb);
            y += 1;
            return cb;
        }
        void Header(string text)
        {
            if (y > 0) y += 1;
            sv.Add(new Label("— " + text + " —") { X = 1, Y = y });
            y += 1;
        }

        Header("Jira");
        var enabled = AddCheck("enabled (Jira aktiverad)", _settings.Jira.Enabled);
        var baseUrl = AddText("baseUrl", _settings.Jira.BaseUrl);
        var user = AddText("username", _settings.Jira.Username);
        var updateMode = AddText("updateMode", _settings.Jira.UpdateMode);
        var addMode = AddCheck("addMode (addera ovanpå)", _settings.Jira.AddMode);
        var updTime = AddCheck("updateTimeField", _settings.Jira.UpdateTimeField);
        var customField = AddText("customFieldId", _settings.Jira.CustomFieldId);
        var estField = AddText("timeEstimateField", _settings.Jira.TimeEstimateField);
        var projKey = AddText("projectKey", _settings.Jira.ProjectKey);
        var issueType = AddText("issueType", _settings.Jira.IssueType);
        var addComment = AddCheck("addCommentFromCsv", _settings.Jira.AddCommentFromCsv);
        var jiraCommentTpl = AddText("commentTemplate", _settings.Jira.CommentTemplate.Replace("\n", "\\n"));
        sv.Add(new Label("  tom = standard. Platsh.: {titel} {kommentar} {jira} {företag} {projekt} {aktivitet}. \\n = radbryt")
            { X = 1, Y = y, Width = Dim.Fill(2) });
        y += 1;

        Header("Kleer");
        var kleerEnabled = AddCheck("enabled (rapportera till Kleer)", _settings.Kleer.Enabled);
        var kleerBaseUrl = AddText("baseUrl", _settings.Kleer.BaseUrl);
        var kleerEmail = AddText("email", _settings.Kleer.Email);
        var kleerDetails = AddCheck("addCsvDetailsToComment (Företag/Projekt/Aktivitet)", _settings.Kleer.AddCsvDetailsToComment);
        var kleerJira = AddCheck("includeJiraTicketInComment", _settings.Kleer.IncludeJiraTicketInComment);
        var kleerCommentTpl = AddText("commentTemplate", _settings.Kleer.CommentTemplate.Replace("\n", "\\n"));
        sv.Add(new Label("  tom = standardformatet ovan. Samma platshållare som Jira")
            { X = 1, Y = y, Width = Dim.Fill(2) });
        y += 1;
        var kleerCredTarget = AddText("credentialTarget", _settings.Kleer.CredentialTarget);
        var kleerCookieFile = AddText("cookieFile", _settings.Kleer.CookieFile);

        Header("CSV");
        var sep = AddText("separator", _settings.Csv.Separator);
        var mapFields = new Dictionary<string, TextField>();
        foreach (var key in new[] { "date", "customerId", "projectId", "activityId", "hours", "jiraTicket", "description", "jiraComment", "companyName", "projectName", "activityName" })
        {
            _settings.Csv.ColumnMapping.TryGetValue(key, out var v);
            mapFields[key] = AddText($"kolumn[{key}]", v);
        }

        Header("Sökvägar & övrigt");
        var reportDir = AddText("reportDir", _settings.Paths.ReportDir);
        var logDir = AddText("logDir", _settings.Paths.LogDir);
        var credTarget = AddText("credentialTarget", _settings.CredentialTarget);
        var defCsv = AddText("defaultCsvFile", _settings.DefaultCsvFile);

        sv.ContentSize = new Size(74, y + 1);
        dlg.Add(sv);

        string T(TextField f) => (f.Text?.ToString() ?? "").Trim();

        var save = new Button("Spara");
        save.Clicked += () =>
        {
            _settings.Jira.Enabled = enabled.Checked;
            _settings.Jira.BaseUrl = T(baseUrl);
            _settings.Jira.Username = T(user);
            _settings.Jira.UpdateMode = T(updateMode);
            _settings.Jira.AddMode = addMode.Checked;
            _settings.Jira.UpdateTimeField = updTime.Checked;
            _settings.Jira.CustomFieldId = T(customField);
            _settings.Jira.TimeEstimateField = T(estField);
            _settings.Jira.ProjectKey = T(projKey);
            _settings.Jira.IssueType = T(issueType);
            _settings.Jira.AddCommentFromCsv = addComment.Checked;
            _settings.Jira.CommentTemplate = T(jiraCommentTpl).Replace("\\n", "\n");
            _settings.Kleer.Enabled = kleerEnabled.Checked;
            _settings.Kleer.BaseUrl = string.IsNullOrEmpty(T(kleerBaseUrl)) ? "https://my.kleer.se" : T(kleerBaseUrl);
            _settings.Kleer.Email = T(kleerEmail);
            _settings.Kleer.AddCsvDetailsToComment = kleerDetails.Checked;
            _settings.Kleer.IncludeJiraTicketInComment = kleerJira.Checked;
            _settings.Kleer.CommentTemplate = T(kleerCommentTpl).Replace("\\n", "\n");
            _settings.Kleer.CredentialTarget = string.IsNullOrEmpty(T(kleerCredTarget)) ? "SystematiqTimeReporter:Kleer" : T(kleerCredTarget);
            _settings.Kleer.CookieFile = string.IsNullOrEmpty(T(kleerCookieFile)) ? "kleer-cookie.txt" : T(kleerCookieFile);
            _settings.Csv.Separator = string.IsNullOrEmpty(T(sep)) ? ";" : T(sep);
            foreach (var kv in mapFields) _settings.Csv.ColumnMapping[kv.Key] = T(kv.Value);
            _settings.Paths.ReportDir = T(reportDir);
            _settings.Paths.LogDir = T(logDir);
            _settings.CredentialTarget = T(credTarget);
            _settings.DefaultCsvFile = T(defCsv);

            try
            {
                _configService.Save(_settings);
                _credentials = new CredentialStore(_settings.CredentialTarget);
                AppendLog($"Inställningar sparade: {_configService.SettingsPath}");
                Application.RequestStop();
                // Läs om aktuell fil ifall separator/kolumnmappning ändrats
                if (!string.IsNullOrEmpty(_currentFile) && File.Exists(_currentFile)) LoadFile(_currentFile!);
            }
            catch (Exception ex)
            {
                MessageBox.ErrorQuery("Kunde inte spara", ex.Message, "OK");
            }
        };
        var cancel = new Button("Avbryt");
        cancel.Clicked += () => Application.RequestStop();
        dlg.AddButton(save);
        dlg.AddButton(cancel);

        Application.Run(dlg);
    }

    // --- Hjälpare -----------------------------------------------------------

    private static void AppendLog(string line)
    {
        void Apply()
        {
            _logBuffer.AppendLine(line);
            _logView.Text = _logBuffer.ToString();
            _logView.MoveEnd();
        }
        if (Application.MainLoop is not null && _running) Application.MainLoop.Invoke(Apply);
        else Apply();
    }

    private static string Weekday(DateOnly d)
        => CultureInfo.GetCultureInfo("sv-SE").DateTimeFormat.GetAbbreviatedDayName(d.DayOfWeek);
}
