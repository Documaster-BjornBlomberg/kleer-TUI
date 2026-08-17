using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Jira-integration (REST API v2/v3, Basic Auth med e-post + API-token).
/// Anpassad från webbprojektets JiraService men endast Jira-delen.
/// Stödjer updateMode = customField | timeSpent | storyPoints, samt kommentarer.
/// </summary>
public class JiraService
{
    private readonly HttpClient _http;
    private readonly JiraSettings _cfg;
    private readonly string _token;
    private readonly FileLogger _log;

    public JiraService(JiraSettings cfg, string token, FileLogger log, HttpClient? http = null)
    {
        _cfg = cfg;
        _token = token;
        _log = log;
        _http = http ?? new HttpClient();
        _http.Timeout = TimeSpan.FromSeconds(30);
    }

    private void AddAuth(HttpRequestMessage req)
    {
        var auth = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{_cfg.Username}:{_token}"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
    }

    // Upplöst API-bas: antingen site-URL:en (klassisk token) eller
    // api.atlassian.com/ex/jira/{cloudId} (scopad token). Cache:as per instans.
    private string? _apiBase;

    /// <summary>
    /// Atlassians scopade API-tokens ("API token with scopes") ger 401 mot
    /// *.atlassian.net och fungerar bara via gatewayn api.atlassian.com/ex/jira/{cloudId}.
    /// Vi provar därför site-URL:en först och faller tillbaka på gatewayn vid 401.
    /// </summary>
    private async Task<string> GetApiBaseAsync()
    {
        if (_apiBase != null) return _apiBase;
        var site = _cfg.BaseUrl.TrimEnd('/');

        using (var probe = new HttpRequestMessage(HttpMethod.Get, $"{site}/rest/api/3/myself"))
        {
            AddAuth(probe);
            using var res = await _http.SendAsync(probe);
            if (res.StatusCode != System.Net.HttpStatusCode.Unauthorized)
                return _apiBase = site;
        }

        var cloudId = await GetCloudIdAsync(site);
        if (string.IsNullOrEmpty(cloudId))
        {
            _log.Warn("401 mot site-URL:en och cloudId kunde inte hämtas – fortsätter mot site-URL:en.");
            return _apiBase = site;
        }
        _log.Info($"Token accepteras inte av {site} (troligen scopad token) – använder https://api.atlassian.com/ex/jira/{cloudId}");
        return _apiBase = $"https://api.atlassian.com/ex/jira/{cloudId}";
    }

    /// <summary>Hämtar sajtens cloudId via den öppna endpointen /_edge/tenant_info.</summary>
    private async Task<string> GetCloudIdAsync(string site)
    {
        try
        {
            using var res = await _http.GetAsync($"{site}/_edge/tenant_info");
            if (!res.IsSuccessStatusCode) return "";
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("cloudId", out var c) ? c.GetString() ?? "" : "";
        }
        catch (Exception ex)
        {
            _log.Warn($"Kunde inte hämta cloudId: {ex.Message}");
            return "";
        }
    }

    // Jira-projektnyckel: börjar med bokstav, följt av bokstäver/siffror (t.ex. CA, KP, INTOP,
    // CLIENTOP). Tillåter upp till 15 tecken i nyckeln så långa nycklar som CLIENTOP fångas.
    private static readonly Regex TicketRegex = new(@"\b[A-Z][A-Z0-9]{1,14}-\d{1,6}\b", RegexOptions.IgnoreCase);

    public static List<string> ExtractTickets(string text)
    {
        if (string.IsNullOrEmpty(text)) return new();
        return TicketRegex.Matches(text).Select(m => m.Value.ToUpperInvariant()).Distinct().ToList();
    }

    /// <summary>Verifierar att autentiseringen fungerar (GET /myself).</summary>
    public async Task<(bool ok, string message)> TestConnectionAsync()
    {
        // Diagnostik utan att läcka hemligheten: logga längd och ett maskat fingeravtryck.
        var masked = string.IsNullOrEmpty(_token)
            ? "(TOM)"
            : $"längd={_token.Length}, börjar='{_token[..Math.Min(4, _token.Length)]}…', slutar='…{_token[^Math.Min(4, _token.Length)..]}'";
        _log.Info($"Testar Jira-anslutning mot {_cfg.BaseUrl} som '{_cfg.Username}' (token: {masked})");
        try
        {
            var apiBase = await GetApiBaseAsync();
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{apiBase}/rest/api/3/myself");
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                var name = doc.RootElement.TryGetProperty("displayName", out var n) ? n.GetString() : _cfg.Username;
                _log.Info($"Jira-anslutning OK – inloggad som {name}");
                return (true, $"Inloggad som {name}");
            }
            _log.Error($"Jira-anslutning misslyckades: HTTP {(int)res.StatusCode} – {body}");
            if ((int)res.StatusCode == 401)
                return (false, $"HTTP 401: {body}\nTips: kontrollera att token inte är utgången/återkallad, och att den skapats för rätt konto ({_cfg.Username}). Scopade tokens kräver scopen read:jira-user, read:jira-work och write:jira-work.");
            return (false, $"HTTP {(int)res.StatusCode}: {body}");
        }
        catch (Exception ex)
        {
            _log.Error($"Jira-anslutning – undantag: {ex.Message}");
            return (false, ex.Message);
        }
    }

    /// <summary>Läser nuvarande timvärde (i sekunder) beroende på updateMode. För addMode.</summary>
    public async Task<int> GetCurrentSecondsAsync(string ticket)
    {
        try
        {
            string field = _cfg.UpdateMode.ToLowerInvariant() switch
            {
                "customfield" when !string.IsNullOrEmpty(_cfg.CustomFieldId) => _cfg.CustomFieldId,
                "storypoints" => "customfield_10002",
                _ => "timetracking",
            };

            using var req = new HttpRequestMessage(HttpMethod.Get, $"{await GetApiBaseAsync()}/rest/api/2/issue/{ticket}?fields={field}");
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return 0;

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("fields", out var fields)) return 0;

            if (field == "timetracking")
            {
                if (fields.TryGetProperty("timetracking", out var tt)
                    && tt.TryGetProperty("timeSpentSeconds", out var ts)
                    && ts.ValueKind == JsonValueKind.Number)
                    return ts.GetInt32();
                return 0;
            }

            if (fields.TryGetProperty(field, out var val) && val.ValueKind == JsonValueKind.Number)
                return (int)(val.GetDouble() * 3600);
            return 0;
        }
        catch (Exception ex)
        {
            _log.Warn($"Kunde inte läsa nuvarande tid för {ticket}: {ex.Message}");
            return 0;
        }
    }

    public async Task<bool> UpdateCustomFieldAsync(string ticket, int totalSeconds)
    {
        var hours = totalSeconds / 3600.0;
        var payload = new Dictionary<string, object>
        {
            ["fields"] = new Dictionary<string, object> { [_cfg.CustomFieldId] = hours }
        };
        return await PutIssueAsync(ticket, payload, $"customfield {_cfg.CustomFieldId} = {hours:0.##}h");
    }

    public async Task<bool> UpdateTimeSpentAsync(string ticket, int totalSeconds)
    {
        var payload = new Dictionary<string, object>
        {
            ["fields"] = new Dictionary<string, object>
            {
                ["timetracking"] = new Dictionary<string, object> { ["timeSpent"] = SecondsToJira(totalSeconds) }
            }
        };
        return await PutIssueAsync(ticket, payload, $"timeSpent = {SecondsToJira(totalSeconds)}");
    }

    public async Task<bool> LogWorkAsync(string ticket, int seconds, string comment, DateOnly date)
    {
        try
        {
            var started = date.ToDateTime(new TimeOnly(12, 0)).ToString("yyyy-MM-ddTHH:mm:ss.fff+0000");
            var payload = new { timeSpentSeconds = seconds, comment, started };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{await GetApiBaseAsync()}/rest/api/2/issue/{ticket}/worklog")
            {
                Content = JsonContent(payload)
            };
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (res.IsSuccessStatusCode) return true;
            _log.Error($"Worklog misslyckades för {ticket}: HTTP {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            return false;
        }
        catch (Exception ex)
        {
            _log.Error($"Undantag vid worklog {ticket}: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> AddCommentAsync(string ticket, string comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return true;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{await GetApiBaseAsync()}/rest/api/2/issue/{ticket}/comment")
            {
                Content = JsonContent(new { body = comment })
            };
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (res.IsSuccessStatusCode) return true;
            _log.Error($"Kommentar misslyckades för {ticket}: HTTP {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            return false;
        }
        catch (Exception ex)
        {
            _log.Error($"Undantag vid kommentar {ticket}: {ex.Message}");
            return false;
        }
    }

    // --- Metadata & ärendehantering (skapa/sök) -----------------------------

    /// <summary>Mitt eget accountId (för förvald assignee). Tom sträng vid fel.</summary>
    public async Task<string> GetMyAccountIdAsync()
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{await GetApiBaseAsync()}/rest/api/3/myself");
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) return "";
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            return doc.RootElement.TryGetProperty("accountId", out var a) ? a.GetString() ?? "" : "";
        }
        catch (Exception ex) { _log.Warn($"Kunde inte läsa myself: {ex.Message}"); return ""; }
    }

    /// <summary>Projekt användaren får skapa ärenden i, med deras ärendetyper.</summary>
    public async Task<List<JiraProject>> GetCreatableProjectsAsync()
    {
        var list = new List<JiraProject>();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{await GetApiBaseAsync()}/rest/api/3/project/search?action=create&expand=issueTypes&maxResults=50&orderBy=key");
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode)
            {
                _log.Error($"Hämtning av projekt misslyckades: HTTP {(int)res.StatusCode}");
                return list;
            }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var p in values.EnumerateArray())
            {
                var proj = new JiraProject
                {
                    Key = p.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "",
                    Name = p.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "",
                };
                if (p.TryGetProperty("issueTypes", out var its) && its.ValueKind == JsonValueKind.Array)
                    foreach (var it in its.EnumerateArray())
                        proj.IssueTypes.Add(new JiraIssueType
                        {
                            Id = it.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
                            Name = it.TryGetProperty("name", out var inm) ? inm.GetString() ?? "" : "",
                            Subtask = it.TryGetProperty("subtask", out var st) && st.ValueKind == JsonValueKind.True,
                            HierarchyLevel = it.TryGetProperty("hierarchyLevel", out var hl) && hl.ValueKind == JsonValueKind.Number ? hl.GetInt32() : 0,
                        });
                if (!string.IsNullOrEmpty(proj.Key)) list.Add(proj);
            }
        }
        catch (Exception ex) { _log.Error($"Undantag vid projekt-hämtning: {ex.Message}"); }
        return list;
    }

    /// <summary>Användare som kan tilldelas ärenden i ett projekt.</summary>
    public async Task<List<JiraUser>> GetAssignableUsersAsync(string projectKey)
    {
        var list = new List<JiraUser>();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"{await GetApiBaseAsync()}/rest/api/2/user/assignable/search?project={Uri.EscapeDataString(projectKey)}&maxResults=50");
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode) { _log.Warn($"Assignable users misslyckades: HTTP {(int)res.StatusCode}"); return list; }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            foreach (var u in doc.RootElement.EnumerateArray())
                list.Add(new JiraUser
                {
                    AccountId = u.TryGetProperty("accountId", out var a) ? a.GetString() ?? "" : "",
                    DisplayName = u.TryGetProperty("displayName", out var d) ? d.GetString() ?? "" : "",
                });
        }
        catch (Exception ex) { _log.Error($"Undantag vid assignable users: {ex.Message}"); }
        return list.Where(u => !string.IsNullOrEmpty(u.AccountId)).ToList();
    }

    /// <summary>
    /// Söker ärenden med JQL (fält: summary, status, assignee). Använder nya
    /// /rest/api/3/search/jql (gamla /search togs bort av Atlassian, CHANGE-2046).
    /// </summary>
    public async Task<List<JiraIssueRef>> SearchIssuesAsync(string jql, int max = 30)
    {
        var list = new List<JiraIssueRef>();
        try
        {
            var url = $"{await GetApiBaseAsync()}/rest/api/3/search/jql?jql={Uri.EscapeDataString(jql)}"
                      + $"&fields=summary,status,assignee&maxResults={max}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (!res.IsSuccessStatusCode)
            {
                _log.Warn($"Sökning misslyckades: HTTP {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
                return list;
            }
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("issues", out var issues) || issues.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var i in issues.EnumerateArray())
            {
                var f = i.TryGetProperty("fields", out var ff) ? ff : default;
                list.Add(new JiraIssueRef
                {
                    Key = i.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "",
                    Summary = f.ValueKind == JsonValueKind.Object && f.TryGetProperty("summary", out var s) ? s.GetString() ?? "" : "",
                    Status = f.ValueKind == JsonValueKind.Object && f.TryGetProperty("status", out var st) && st.TryGetProperty("name", out var sn) ? sn.GetString() ?? "" : "",
                    Assignee = f.ValueKind == JsonValueKind.Object && f.TryGetProperty("assignee", out var asg) && asg.ValueKind == JsonValueKind.Object && asg.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? "" : "",
                });
            }
        }
        catch (Exception ex) { _log.Error($"Undantag vid sökning: {ex.Message}"); }
        return list;
    }

    /// <summary>Skapar ett Jira-ärende. Returnerar (ok, ärendenyckel, meddelande).</summary>
    public async Task<(bool ok, string key, string message)> CreateIssueAsync(
        string projectKey, string issueTypeId, string summary, string? description,
        string? assigneeAccountId, string? parentKey)
    {
        try
        {
            var fields = new Dictionary<string, object>
            {
                ["project"] = new Dictionary<string, object> { ["key"] = projectKey },
                ["issuetype"] = new Dictionary<string, object> { ["id"] = issueTypeId },
                ["summary"] = summary,
            };
            if (!string.IsNullOrWhiteSpace(description))
                fields["description"] = description;            // /rest/api/2 = ren text
            if (!string.IsNullOrWhiteSpace(assigneeAccountId))
                fields["assignee"] = new Dictionary<string, object> { ["accountId"] = assigneeAccountId! };
            if (!string.IsNullOrWhiteSpace(parentKey))
                fields["parent"] = new Dictionary<string, object> { ["key"] = parentKey! };

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{await GetApiBaseAsync()}/rest/api/2/issue")
            {
                Content = JsonContent(new Dictionary<string, object> { ["fields"] = fields })
            };
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            var body = await res.Content.ReadAsStringAsync();
            if (res.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(body);
                var key = doc.RootElement.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "";
                _log.Info($"Skapade Jira-ärende {key} i {projectKey} ({summary})");
                return (true, key, $"Skapade {key}");
            }
            _log.Error($"Skapa ärende misslyckades: HTTP {(int)res.StatusCode} {body}");
            var snippet = body.Length > 300 ? body[..300] : body;
            return (false, "", $"HTTP {(int)res.StatusCode}: {snippet}");
        }
        catch (Exception ex)
        {
            _log.Error($"Undantag vid skapande av ärende: {ex.Message}");
            return (false, "", ex.Message);
        }
    }

    private async Task<bool> PutIssueAsync(string ticket, object payload, string what)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Put, $"{await GetApiBaseAsync()}/rest/api/2/issue/{ticket}")
            {
                Content = JsonContent(payload)
            };
            AddAuth(req);
            using var res = await _http.SendAsync(req);
            if (res.IsSuccessStatusCode) return true;
            _log.Error($"Uppdatering ({what}) misslyckades för {ticket}: HTTP {(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
            return false;
        }
        catch (Exception ex)
        {
            _log.Error($"Undantag vid uppdatering ({what}) {ticket}: {ex.Message}");
            return false;
        }
    }

    private static StringContent JsonContent(object o)
        => new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");

    private static string SecondsToJira(int totalSeconds)
    {
        var h = totalSeconds / 3600;
        var m = (totalSeconds % 3600) / 60;
        if (h > 0 && m > 0) return $"{h}h {m}m";
        if (h > 0) return $"{h}h";
        if (m > 0) return $"{m}m";
        return "0m";
    }
}
