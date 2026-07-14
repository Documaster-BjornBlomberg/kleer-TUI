using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Integration mot Kleers tidsportal (my.kleer.se / web2-Remix-backend). Återskapar exakt
/// de HTTP-anrop webbläsaren gör (reverse-engineerat i kleer-api/kleer_reporter.py):
///   • GET  /web2/time-reporting/day?_data=routes/_secure              → projekt + aktiviteter
///   • POST /web2/time-reporting/day?_data=...day.(year).(month).(day) → skapa tidpost (intent=createEvents)
///   • POST /web2/login (email/password/redirectTo)                    → session-cookie
///
/// Autentiseringsstrategi (som Python-verktyget):
///   1. Finns sparad/angiven cookie och den är giltig → använd den.
///   2. Annars, finns e-post + lösenord → logga in, spara färsk cookie, använd den.
///   3. Annars → ConnectAsync returnerar (false, vägledning).
/// </summary>
public class KleerService
{
    private const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 " +
        "(KHTML, like Gecko) Chrome/149.0.0.0 Safari/537.36";

    // Remix "route id":n, redan URL-kodade precis som webbläsaren skickar dem.
    private const string DayDataEnc =
        "routes%2F_secure._app%2B%2Ftime-reporting%2B%2Fday." +
        "%28%24year%29.%28%24month%29.%28%24day%29";
    private const string SecureDataEnc = "routes%2F_secure";
    private const string WeekDataEnc =
        "routes%2F_secure._app%2B%2Ftime-reporting%2B%2Fweek.%28%24year%29.%28%24weekNumber%29";
    private const string MonthDataEnc =
        "routes%2F_secure._app%2B%2Ftime-reporting%2B%2Fmonth.%28%24year%29.%28%24month%29";

    private readonly KleerSettings _cfg;
    private readonly string? _password;
    private readonly FileLogger _log;

    private HttpClient? _client;   // satt efter lyckad ConnectAsync

    public KleerPicker? Picker { get; private set; }
    public string AuthInfo { get; private set; } = "";
    public bool IsConnected => _client is not null;

    public KleerService(KleerSettings cfg, string? password, FileLogger log)
    {
        _cfg = cfg;
        _password = password;
        _log = log;
    }

    private string BaseUrl => _cfg.BaseUrl.TrimEnd('/');
    private string UrlDayAction => $"{BaseUrl}/web2/time-reporting/day?_data={DayDataEnc}";
    private string UrlSecureLoader => $"{BaseUrl}/web2/time-reporting/day?_data={SecureDataEnc}";
    private string UrlLogin => $"{BaseUrl}/web2/login";

    private string CookiePath => Resolve(_cfg.CookieFile);
    private string PickerPath => Resolve(_cfg.PickerCacheFile);
    private static string Resolve(string p) => Path.IsPathRooted(p) ? p : Path.Combine(AppPaths.BaseDir, p);

    // --- Publikt API --------------------------------------------------------

    /// <summary>
    /// Etablerar en giltig Kleer-session och hämtar picker-datan. Vid lyckat
    /// resultat är <see cref="Picker"/> satt och posterna kan skapas med
    /// <see cref="CreateEventAsync"/>.
    /// </summary>
    public async Task<(bool ok, string message)> ConnectAsync()
    {
        // 1) Sparad/angiven cookie.
        var cookie = LoadCookie();
        if (!string.IsNullOrWhiteSpace(cookie))
        {
            var client = NewClient(useCookies: false, out _);
            client.DefaultRequestHeaders.TryAddWithoutValidation("Cookie", cookie);
            var (ok, picker, _) = await TryGetPickerAsync(client);
            if (ok)
            {
                _client = client;
                Picker = picker;
                CachePicker(picker!);
                AuthInfo = "sparad session-cookie";
                _log.Info("Kleer: ansluten via sparad cookie.");
                return (true, "Ansluten till Kleer (sparad session).");
            }
            client.Dispose();
            _log.Info("Kleer: sparad cookie ogiltig/utgången – försöker logga in.");
        }

        // 2) E-post + lösenord.
        if (!string.IsNullOrWhiteSpace(_cfg.Email) && !string.IsNullOrEmpty(_password))
        {
            var client = NewClient(useCookies: true, out var jar);
            try
            {
                await LoginAsync(client);
            }
            catch (KleerAuthException ex)
            {
                client.Dispose();
                _log.Error($"Kleer-inloggning misslyckades: {ex.Message}");
                return (false, ex.Message);
            }

            var (ok, picker, problem) = await TryGetPickerAsync(client);
            if (!ok)
            {
                client.Dispose();
                var msg = "Inloggningen avvisades – kontrollera e-post/lösenord under Kleer ▸ Konto. "
                          + "(Konton som loggar in med Mobilt BankID måste först sätta ett lösenord i Kleer.)"
                          + (problem is null ? "" : $" [{problem}]");
                _log.Error("Kleer: " + msg);
                return (false, msg);
            }

            _client = client;
            Picker = picker;
            CachePicker(picker!);
            var header = jar.GetCookieHeader(new Uri($"{BaseUrl}/web2/time-reporting/day"));
            if (!string.IsNullOrWhiteSpace(header)) SaveCookie(header);
            AuthInfo = $"inloggad som {_cfg.Email}";
            _log.Info($"Kleer: inloggad som {_cfg.Email}, session-cookie sparad.");
            return (true, $"Inloggad mot Kleer som {_cfg.Email}.");
        }

        return (false,
            "Ingen giltig Kleer-session. Fyll i e-post + lösenord under Kleer ▸ Konto, "
            + "eller lägg en färsk session-cookie i kleer-cookie.txt (eller miljövariabeln KLEER_COOKIE).");
    }

    /// <summary>Skapar en tidpost i Kleer. Kräver lyckad <see cref="ConnectAsync"/>.</summary>
    public async Task<(bool ok, string message)> CreateEventAsync(KleerEventRequest r)
    {
        if (_client is null) return (false, "Inte ansluten till Kleer (kör ConnectAsync först).");

        var fields = new List<KeyValuePair<string, string>>
        {
            new("intent", "createEvents"),
            new("pickerIsValid", "true"),
            new("project.id", r.ProjectId.ToString(CultureInfo.InvariantCulture)),
            new("project.name", r.ProjectName),
            new("project.number", r.ProjectNumber),
            new("project.clientName", r.ClientName),
            new("activityId", r.ActivityId),
            new("activity.name", r.ActivityName),
            new("activity.billable", r.Billable ? "true" : "false"),
            new("externalComment", r.ExternalComment),
        };
        if (!string.IsNullOrWhiteSpace(r.InternalComment))
            fields.Add(new("internalComment", r.InternalComment!));
        fields.Add(new("days[0].date", r.Date.ToString("yyyy-MM-dd")));
        fields.Add(new("days[0].hours.HH:MM", r.Hhmm));
        fields.Add(new("days[0].hours.decimal", r.Decimal));
        fields.Add(new("days[0].hours.input", r.Hhmm));

        try
        {
            using var content = new FormUrlEncodedContent(fields);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/x-www-form-urlencoded")
            {
                CharSet = "UTF-8",
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, UrlDayAction) { Content = content };
            req.Headers.TryAddWithoutValidation("Origin", BaseUrl);
            req.Headers.TryAddWithoutValidation("Referer", $"{BaseUrl}/web2/time-reporting/day");
            req.Headers.TryAddWithoutValidation("Accept", "*/*");

            using var res = await _client.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();

            var problem = AuthProblem(res, body);
            if (problem is not null)
            {
                _log.Error($"Kleer createEvents – auth-problem: {problem}");
                return (false, $"Ej inloggad: {problem}");
            }

            if (TryReadSuccess(body))
                return (true, "{\"success\":true}");

            var snippet = body.Length > 200 ? body[..200] : body;
            _log.Error($"Kleer createEvents misslyckades: HTTP {(int)res.StatusCode} {snippet}");
            return (false, $"HTTP {(int)res.StatusCode}: {snippet}");
        }
        catch (Exception ex)
        {
            _log.Error($"Undantag vid Kleer createEvents: {ex.Message}");
            return (false, ex.Message);
        }
    }

    // --- Flex-/tidsöversikt -------------------------------------------------

    /// <summary>
    /// Hämtar flex-/tidsöversikt: löpande flexsaldo (komptid), samt inrapporterat/förväntat
    /// för innevarande vecka och månad. Ansluter vid behov. Returnerar null om ej ansluten.
    /// "Förväntat hittills" räknar inte med dagens schema om inget rapporterats idag.
    /// </summary>
    public async Task<KleerOverview?> GetOverviewAsync(DateOnly today)
    {
        if (_client is null)
        {
            var (ok, _) = await ConnectAsync();
            if (!ok || _client is null) return null;
        }

        // Fas 1: månadstotaler jan..denna månad (billigt) – ger full innevarande månad + vilka
        // månader som har inrapporterad tid (så vi slipper hämta per-dag för tomma månader).
        var monthNumbers = Enumerable.Range(1, today.Month).ToList();
        var monthTotals = await RunLimitedAsync(monthNumbers, 6, m => FetchMonthTotalsAsync(today.Year, m));
        var totalsByMonth = monthNumbers.Zip(monthTotals).ToDictionary(x => x.First, x => x.Second);
        var activeMonths = monthNumbers.Where(m => totalsByMonth[m].reported > 0 || m == today.Month).ToList();

        // Fas 2: per-dag (vecko-loaders) för de aktiva månadernas veckor.
        var weekKeys = new List<(int year, int week)>();
        foreach (var m in activeMonths)
        {
            var mFirst = new DateOnly(today.Year, m, 1);
            var mLast = mFirst.AddMonths(1).AddDays(-1);
            for (var d = mFirst; d <= mLast; d = d.AddDays(1))
            {
                var key = (System.Globalization.ISOWeek.GetYear(d.ToDateTime(TimeOnly.MinValue)),
                           System.Globalization.ISOWeek.GetWeekOfYear(d.ToDateTime(TimeOnly.MinValue)));
                if (!weekKeys.Contains(key)) weekKeys.Add(key);
            }
        }
        var weekData = (await RunLimitedAsync(weekKeys, 6, w => FetchWeekAsync(w.year, w.week)))
            .Where(w => w is not null).Cast<KleerWeekData>().ToList();
        if (weekData.Count == 0 && monthTotals.All(t => t.reported == 0 && t.scheduled == 0)) return null;

        var allDays = weekData.SelectMany(w => w.Days).ToList();

        var curYear = System.Globalization.ISOWeek.GetYear(today.ToDateTime(TimeOnly.MinValue));
        var curWeek = System.Globalization.ISOWeek.GetWeekOfYear(today.ToDateTime(TimeOnly.MinValue));
        var current = weekData.FirstOrDefault(w => w.IsoYear == curYear && w.IsoWeek == curWeek);
        var todayReported = allDays.Any(d => d.Date == today && d.Reported > 0);

        // En dag räknas i flex bara om något rapporterats den (och den inte ligger i framtiden).
        // Det ger "exkludera idag om inget rapporterats" – och samma för äldre orapporterade dagar/månader.
        bool Counted(KleerDay d) => d.Date <= today && d.Reported > 0;

        var mFirstCur = new DateOnly(today.Year, today.Month, 1);
        var mLastCur = mFirstCur.AddMonths(1).AddDays(-1);
        var curMonthDays = allDays.Where(d => d.Date >= mFirstCur && d.Date <= mLastCur).ToList();

        var ov = new KleerOverview
        {
            Today = today,
            TodayReported = todayReported,
            TotalFlex = current?.CompTime ?? weekData.Select(w => w.CompTime).FirstOrDefault(c => !string.IsNullOrEmpty(c)) ?? "",
            MonthReportedFull = totalsByMonth[today.Month].reported,
            MonthExpectedFull = totalsByMonth[today.Month].scheduled,
            MonthReportedElapsed = curMonthDays.Where(Counted).Sum(d => d.Reported),
            MonthExpectedElapsed = curMonthDays.Where(Counted).Sum(d => d.Scheduled),
        };
        if (current is not null)
        {
            ov.WeekReportedElapsed = current.Days.Where(Counted).Sum(d => d.Reported);
            ov.WeekExpectedElapsed = current.Days.Where(Counted).Sum(d => d.Scheduled);
        }

        // Flex i år: Σ (inrapporterat − förväntat) över dagar med rapporterad tid t.o.m. idag.
        var yearDays = allDays.Where(d => d.Date.Year == today.Year && Counted(d)).ToList();
        ov.YearReported = yearDays.Sum(d => d.Reported);
        ov.YearExpected = yearDays.Sum(d => d.Scheduled);

        return ov;
    }

    /// <summary>
    /// Hämtar inrapporterade timmar per dag ur Kleer för de veckor som täcker <paramref name="days"/>.
    /// Nyckel = datum, värde = Σ inrapporterade timmar den dagen (inkl. frånvaro). Ansluter vid behov.
    /// Returnerar tom map om ingen giltig session kunde etableras.
    /// </summary>
    public async Task<Dictionary<DateOnly, double>> GetReportedHoursAsync(IEnumerable<DateOnly> days)
    {
        var result = new Dictionary<DateOnly, double>();
        var wanted = days.Distinct().ToList();
        if (wanted.Count == 0) return result;

        if (_client is null)
        {
            var (ok, _) = await ConnectAsync();
            if (!ok || _client is null) return result;
        }

        // Distinkta ISO-veckor som täcker de begärda dagarna.
        var weekKeys = new List<(int year, int week)>();
        foreach (var d in wanted)
        {
            var dt = d.ToDateTime(TimeOnly.MinValue);
            var key = (System.Globalization.ISOWeek.GetYear(dt), System.Globalization.ISOWeek.GetWeekOfYear(dt));
            if (!weekKeys.Contains(key)) weekKeys.Add(key);
        }

        var weekData = (await RunLimitedAsync(weekKeys, 6, w => FetchWeekAsync(w.year, w.week)))
            .Where(w => w is not null).Cast<KleerWeekData>().ToList();

        foreach (var wd in weekData)
            foreach (var kd in wd.Days)
                result[kd.Date] = kd.Reported;

        return result;
    }

    /// <summary>Kör asynkrona anrop med begränsad samtidighet (så vi inte spammar Kleer).</summary>
    private static async Task<R[]> RunLimitedAsync<T, R>(IEnumerable<T> items, int max, Func<T, Task<R>> f)
    {
        using var sem = new System.Threading.SemaphoreSlim(max);
        var tasks = items.Select(async it =>
        {
            await sem.WaitAsync();
            try { return await f(it); }
            finally { sem.Release(); }
        });
        return await Task.WhenAll(tasks);
    }

    /// <summary>Hämtar en (färdig) månads totala inrapporterade/förväntade timmar ur månads-loaderns widget.</summary>
    private async Task<(double reported, double scheduled)> FetchMonthTotalsAsync(int year, int month)
    {
        try
        {
            var url = $"{BaseUrl}/web2/time-reporting/month/{year}/{month:D2}?_data={MonthDataEnc}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            using var res = await _client!.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if (AuthProblem(res, body) is not null) return (0, 0);
            using var doc = JsonDocument.Parse(FirstJsonObject(body));
            if (doc.RootElement.TryGetProperty("widgets", out var widgets) && widgets.ValueKind == JsonValueKind.Array)
                foreach (var w in widgets.EnumerateArray())
                    if (w.TryGetProperty("title", out var t) && t.GetString() == "Reported / Scheduled"
                        && w.TryGetProperty("value", out var v))
                    {
                        // "168:10 / 164:00 h"
                        var parts = (v.GetString() ?? "").Replace("h", "").Split('/');
                        if (parts.Length == 2) return (ParseHm(parts[0]), ParseHm(parts[1]));
                    }
            return (0, 0);
        }
        catch (Exception ex) { _log.Warn($"Kunde inte hämta Kleer-månad {year}/{month}: {ex.Message}"); return (0, 0); }
    }

    /// <summary>Tolkar "H:MM" (ev. med minustecken) till decimaltimmar.</summary>
    public static double ParseHm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        s = s.Trim();
        var neg = s.StartsWith('-'); if (neg) s = s[1..].Trim();
        var parts = s.Split(':');
        double.TryParse(parts[0], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var h);
        double m = 0;
        if (parts.Length > 1) double.TryParse(parts[1], System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out m);
        var v = h + m / 60.0;
        return neg ? -v : v;
    }

    private async Task<KleerWeekData?> FetchWeekAsync(int isoYear, int isoWeek)
    {
        try
        {
            var url = $"{BaseUrl}/web2/time-reporting/week/{isoYear}/{isoWeek}?_data={WeekDataEnc}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            using var res = await _client!.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if (AuthProblem(res, body) is not null) return null;

            using var doc = JsonDocument.Parse(FirstJsonObject(body));
            var root = doc.RootElement;
            var wd = new KleerWeekData { IsoYear = isoYear, IsoWeek = isoWeek };

            // Inrapporterat per dag: Σ data[].days[isoDate].totalHours
            var reportedByDate = new Dictionary<string, double>();
            if (root.TryGetProperty("data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                foreach (var row in dataArr.EnumerateArray())
                    if (row.TryGetProperty("days", out var daysObj) && daysObj.ValueKind == JsonValueKind.Object)
                        foreach (var p in daysObj.EnumerateObject())
                            if (p.Value.TryGetProperty("totalHours", out var th) && th.ValueKind == JsonValueKind.Number)
                                reportedByDate[p.Name] = reportedByDate.GetValueOrDefault(p.Name) + th.GetDouble();

            if (root.TryGetProperty("days", out var daysArr) && daysArr.ValueKind == JsonValueKind.Array)
                foreach (var d in daysArr.EnumerateArray())
                {
                    var iso = d.TryGetProperty("isoDate", out var isv) ? isv.GetString() : null;
                    if (string.IsNullOrEmpty(iso) || !DateOnly.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
                        continue;
                    var sched = d.TryGetProperty("scheduledHours", out var sh) && sh.ValueKind == JsonValueKind.Number ? sh.GetDouble() : 0;
                    wd.Days.Add(new KleerDay { Date = date, Scheduled = sched, Reported = reportedByDate.GetValueOrDefault(iso) });
                }

            if (root.TryGetProperty("widgets", out var widgets) && widgets.ValueKind == JsonValueKind.Array)
                foreach (var w in widgets.EnumerateArray())
                    if (w.TryGetProperty("title", out var t) && t.GetString() == "Comp time"
                        && w.TryGetProperty("value", out var v))
                        wd.CompTime = (v.GetString() ?? "").Trim();

            return wd;
        }
        catch (Exception ex)
        {
            _log.Warn($"Kunde inte hämta Kleer-vecka {isoYear}/{isoWeek}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Formaterar decimaltimmar som (±)H:MM.</summary>
    public static string FormatHm(double hours)
    {
        var sign = hours < 0 ? "-" : "";
        var mins = (int)Math.Round(Math.Abs(hours) * 60.0, MidpointRounding.AwayFromZero);
        return $"{sign}{mins / 60}:{mins % 60:00}";
    }

    /// <summary>Formaterar översikten som textrader (delas av TUI och CLI).</summary>
    public static List<string> OverviewLines(KleerOverview o)
    {
        static string Hm(double h) => FormatHm(h);
        static string Flex(double h) => (h >= 0 ? "+" : "") + FormatHm(h);
        var lines = new List<string>
        {
            $"Kleer-översikt ({o.Today:yyyy-MM-dd}):",
            $"  Total flex (komptid):        {(string.IsNullOrEmpty(o.TotalFlex) ? "—" : o.TotalFlex)}",
            $"  Flex i år (t.o.m. idag):     {Flex(o.YearFlex),-7}  (in {Hm(o.YearReported)} / förväntat {Hm(o.YearExpected)})",
            $"  Flex denna vecka:            {Flex(o.WeekFlex),-7}  (hittills: in {Hm(o.WeekReportedElapsed)} / förväntat {Hm(o.WeekExpectedElapsed)})",
            $"  Flex denna månad:            {Flex(o.MonthFlex),-7}  (hittills: in {Hm(o.MonthReportedElapsed)} / förväntat {Hm(o.MonthExpectedElapsed)})",
            $"  Inrapporterat denna månad:   {Hm(o.MonthReportedFull)} av förväntat {Hm(o.MonthExpectedFull)}",
        };
        if (!o.TodayReported)
            lines.Add("  (inget inrapporterat idag – dagens schema räknas ej med i flex)");
        return lines;
    }

    // --- Picker-cache (offline-stöd för mappningsdialogen) ------------------

    public void CachePicker(KleerPicker picker)
    {
        try
        {
            File.WriteAllText(PickerPath, JsonSerializer.Serialize(picker, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { _log.Warn($"Kunde inte cacha Kleer-picker: {ex.Message}"); }
    }

    public KleerPicker? LoadCachedPicker()
    {
        try
        {
            if (File.Exists(PickerPath))
            {
                var p = JsonSerializer.Deserialize<KleerPicker>(File.ReadAllText(PickerPath));
                if (p is not null) { Picker = p; return p; }
            }
        }
        catch (Exception ex) { _log.Warn($"Kunde inte läsa cachad Kleer-picker: {ex.Message}"); }
        return null;
    }

    // --- Tidsomvandling -----------------------------------------------------

    /// <summary>
    /// Omvandlar decimaltimmar till Kleers HH:MM + decimal-format. Returnerar false
    /// om tiden är ≤ 0 (Kleer kan inte skapa en post på noll timmar).
    /// </summary>
    public static bool TryFormatHours(double hours, out string hhmm, out string dec)
    {
        var minutes = (int)Math.Round(hours * 60.0, MidpointRounding.AwayFromZero);
        if (minutes <= 0) { hhmm = ""; dec = ""; return false; }
        hhmm = $"{minutes / 60}:{minutes % 60:00}";
        dec = (minutes / 60.0).ToString("0.####", CultureInfo.InvariantCulture);
        return true;
    }

    // --- Internt ------------------------------------------------------------

    private HttpClient NewClient(bool useCookies, out CookieContainer jar)
    {
        jar = new CookieContainer();
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = useCookies,
            CookieContainer = jar,
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        c.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "sv-SE,sv;q=0.9,en;q=0.8");
        return c;
    }

    private async Task LoginAsync(HttpClient client)
    {
        try
        {
            using var _ = await client.GetAsync(UrlLogin);  // etablerar ev. cookies servern vill ha
        }
        catch (Exception e)
        {
            throw new KleerAuthException($"Kunde inte nå Kleers login-sida: {e.Message}");
        }

        var form = new Dictionary<string, string>
        {
            ["email"] = _cfg.Email,
            ["password"] = _password!,
            ["redirectTo"] = "/web2/dashboard",
        };
        try
        {
            using var content = new FormUrlEncodedContent(form);
            using var req = new HttpRequestMessage(HttpMethod.Post, UrlLogin) { Content = content };
            req.Headers.TryAddWithoutValidation("Origin", BaseUrl);
            req.Headers.TryAddWithoutValidation("Referer", UrlLogin);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
            using var res = await client.SendAsync(req);
            // Verifiering sker av anroparen via TryGetPickerAsync (Kleer svarar inte med 401 här).
        }
        catch (Exception e)
        {
            throw new KleerAuthException($"Nätverksfel vid inloggning: {e.Message}");
        }
    }

    private async Task<(bool ok, KleerPicker? picker, string? problem)> TryGetPickerAsync(HttpClient client)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, UrlSecureLoader);
            req.Headers.TryAddWithoutValidation("Accept", "*/*");
            using var res = await client.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            var problem = AuthProblem(res, body);
            if (problem is not null) return (false, null, problem);
            return (true, ParsePicker(body), null);
        }
        catch (Exception e)
        {
            return (false, null, e.Message);
        }
    }

    private string? LoadCookie()
    {
        var env = Environment.GetEnvironmentVariable("KLEER_COOKIE");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        try
        {
            if (File.Exists(CookiePath))
            {
                var txt = File.ReadAllText(CookiePath).Trim();
                if (txt.Length > 0) return txt;
            }
        }
        catch { /* strunta i trasig cookie-fil */ }
        return null;
    }

    private void SaveCookie(string header)
    {
        try { File.WriteAllText(CookiePath, header); }
        catch (Exception ex) { _log.Warn($"Kunde inte spara Kleer-cookie: {ex.Message}"); }
    }

    /// <summary>
    /// Returnerar ett felmeddelande om svaret betyder "ej inloggad", annars null.
    /// Kleers Remix-backend svarar med HTTP 204 + headern x-remix-redirect: /web2/login
    /// när sessionen saknas/utgått (inte en vanlig 302).
    /// </summary>
    private static string? AuthProblem(HttpResponseMessage res, string body)
    {
        if (res.Headers.TryGetValues("x-remix-redirect", out var redir))
            return $"Kleer omdirigerar till {string.Join(",", redir)} – sessionen gäller inte web2-tidsportalen.";

        var sc = (int)res.StatusCode;
        if (sc is 301 or 302 or 303 or 307 or 308)
            return $"Omdirigering (status {sc}) – ej inloggad.";

        var ctype = res.Content.Headers.ContentType?.MediaType ?? "";
        if (ctype.Contains("application/json", StringComparison.OrdinalIgnoreCase)) return null;

        var trimmed = body.TrimStart();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('[')) return null;

        return $"Fick inget JSON-svar (status {sc}) – troligen utgången cookie/session.";
    }

    private static bool TryReadSuccess(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(FirstJsonObject(body));
            return doc.RootElement.TryGetProperty("success", out var s)
                   && s.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    private static KleerPicker ParsePicker(string body)
    {
        using var doc = JsonDocument.Parse(FirstJsonObject(body));
        var root = doc.RootElement;
        var picker = new KleerPicker();

        if (root.TryGetProperty("projectAbsencePickerItems", out var paps) && paps.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in paps.EnumerateArray())
            {
                if (Str(it, "type") != "project") continue;
                var pr = new KleerProject
                {
                    Id = (it.TryGetProperty("id", out var idv) && idv.ValueKind == JsonValueKind.Number) ? idv.GetInt64() : 0,
                    Name = Str(it, "projectName") ?? Str(it, "name") ?? "",
                    Number = Str(it, "projectNumber") ?? "",
                    ClientName = Str(it, "clientName") ?? "",
                    AllActivities = it.TryGetProperty("allActivities", out var aa) && aa.ValueKind == JsonValueKind.True,
                };
                if (it.TryGetProperty("activities", out var acts) && acts.ValueKind == JsonValueKind.Array)
                    foreach (var a in acts.EnumerateArray())
                        if (a.ValueKind == JsonValueKind.String) pr.ActivityIds.Add(a.GetString()!);
                picker.Projects.Add(pr);
            }
        }

        if (root.TryGetProperty("activityPickerItems", out var aps) && aps.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in aps.EnumerateArray())
            {
                var id = Str(it, "id");
                if (string.IsNullOrEmpty(id)) continue;
                var ac = new KleerActivity
                {
                    Id = id,
                    Name = (Str(it, "name") ?? "").Trim(),
                    // billable saknas eller true => fakturerbar; endast explicit false => ej fakt.
                    Billable = !(it.TryGetProperty("billable", out var b) && b.ValueKind == JsonValueKind.False),
                };
                if (it.TryGetProperty("requiredFields", out var rf) && rf.ValueKind == JsonValueKind.Array)
                    foreach (var r in rf.EnumerateArray())
                        if (r.ValueKind == JsonValueKind.String) ac.RequiredFields.Add(r.GetString()!);
                picker.Activities.Add(ac);
            }
        }

        return picker;
    }

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>
    /// Remix-loaders kan svara med ett JSON-objekt följt av extra "deferred"-rader.
    /// Plockar ut det första kompletta toppnivå-objektet (motsvarar Pythons raw_decode).
    /// </summary>
    private static string FirstJsonObject(string s)
    {
        s = s.TrimStart();
        try { using var _ = JsonDocument.Parse(s); return s; } catch { /* trailing data – extrahera nedan */ }

        int depth = 0, start = -1;
        bool inStr = false, esc = false;
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (inStr)
            {
                if (esc) esc = false;
                else if (c == '\\') esc = true;
                else if (c == '"') inStr = false;
                continue;
            }
            if (c == '"') { inStr = true; continue; }
            if (c == '{') { if (depth == 0) start = i; depth++; }
            else if (c == '}') { depth--; if (depth == 0 && start >= 0) return s.Substring(start, i - start + 1); }
        }
        return s;
    }
}
