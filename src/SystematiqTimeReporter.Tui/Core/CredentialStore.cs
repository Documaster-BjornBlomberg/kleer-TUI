using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Hanterar Jira-API-token (hemlighet). Prioritetsordning vid läsning:
///   1. Windows Credential Manager (target = settings.credentialTarget)
///   2. Secret Service på Linux (secret-tool; attribut service=SystematiqTimeReporter, key=target)
///   3. KDE Wallet på Linux (kwallet-query; nyckel = target, mapp = "SystematiqTimeReporter")
///   4. secrets.json bredvid exe-filen  { "jiraApiToken": "..." }
///   5. Miljövariabel JIRA_API_TOKEN
/// Skrivning sker i första hand till OS-nyckelvalvet. Varje valv-skrivning verifieras
/// med en återläsning (kwallet-query kan rapportera OK utan att något sparats, t.ex.
/// när både kwalletd5 och kwalletd6 kör). Går det inte skrivs token till secrets.json
/// som fallback; vid lyckad valv-skrivning rensas i stället eventuella inaktuella
/// token-kopior ur secrets.json så att de inte skuggar valvet.
/// </summary>
public class CredentialStore
{
    /// <summary>Mapp i KDE Wallet där appens hemligheter samlas.</summary>
    private const string WalletFolder = "SystematiqTimeReporter";

    private readonly string _target;
    private readonly string _secretsPath;
    private readonly string _secretsKey;
    private readonly string _secretsUserKey;
    private readonly string _envVar;

    /// <param name="target">Mål i Windows Credential Manager.</param>
    /// <param name="secretsKey">Nyckel för hemligheten i secrets.json (fallback).</param>
    /// <param name="envVar">Miljövariabel som läses som sista fallback.</param>
    /// <param name="secretsUserKey">Nyckel för användarnamnet i secrets.json (fallback).</param>
    public CredentialStore(
        string target,
        string secretsKey = "jiraApiToken",
        string envVar = "JIRA_API_TOKEN",
        string secretsUserKey = "jiraUsername")
    {
        _target = target;
        _secretsKey = secretsKey;
        _envVar = envVar;
        _secretsUserKey = secretsUserKey;
        _secretsPath = Path.Combine(AppPaths.BaseDir, "secrets.json");
    }

    public enum Source { None, CredentialManager, SecretService, KWallet, SecretsFile, Environment }

    public (string? token, Source source) GetToken()
    {
        if (OperatingSystem.IsWindows() && WinCred.TryRead(_target, out var winToken) && !string.IsNullOrEmpty(winToken))
            return (winToken, Source.CredentialManager);

        if (OperatingSystem.IsLinux())
        {
            if (SecretTool.TryRead(_target, out var stToken) && !string.IsNullOrEmpty(stToken))
                return (stToken, Source.SecretService);

            if (KdeWallet.TryRead(WalletFolder, _target, out var kwToken) && !string.IsNullOrEmpty(kwToken))
                return (kwToken, Source.KWallet);
        }

        if (File.Exists(_secretsPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_secretsPath));
                if (doc.RootElement.TryGetProperty(_secretsKey, out var t))
                {
                    var val = t.GetString();
                    if (!string.IsNullOrEmpty(val)) return (val, Source.SecretsFile);
                }
            }
            catch { /* ignorera trasig secrets.json, fall vidare */ }
        }

        var env = Environment.GetEnvironmentVariable(_envVar);
        if (!string.IsNullOrEmpty(env)) return (env, Source.Environment);

        return (null, Source.None);
    }

    /// <summary>Sparar token. Returnerar vart den hamnade.</summary>
    public Source SaveToken(string username, string token)
    {
        if (OperatingSystem.IsWindows() && WinCred.TryWrite(_target, username, token))
            return Source.CredentialManager;

        // Linux: endast token lagras i valvet; användarnamnet ligger kvar i
        // settings.json (jira.username / kleer.email), precis som på Windows.
        if (OperatingSystem.IsLinux())
        {
            if (SecretTool.TryWrite(_target, token)
                && SecretTool.TryRead(_target, out var st) && st == token)
            {
                ScrubSecretsFile();
                return Source.SecretService;
            }

            if (KdeWallet.TryWrite(WalletFolder, _target, token)
                && KdeWallet.TryRead(WalletFolder, _target, out var kw) && kw == token)
            {
                ScrubSecretsFile();
                return Source.KWallet;
            }
        }

        // Fallback: secrets.json (läggs i .gitignore). Bevara övriga nycklar i filen.
        var payload = new Dictionary<string, string>();
        if (File.Exists(_secretsPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(_secretsPath));
                foreach (var p in doc.RootElement.EnumerateObject())
                    payload[p.Name] = p.Value.GetString() ?? "";
            }
            catch { /* trasig fil – skriv ny */ }
        }
        payload[_secretsKey] = token;
        payload[_secretsUserKey] = username;
        File.WriteAllText(_secretsPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return Source.SecretsFile;
    }

    public bool HasToken() => GetToken().token is not null;

    /// <summary>Tar bort token-nycklarna ur secrets.json så att en inaktuell kopia inte skuggar valvet.</summary>
    private void ScrubSecretsFile()
    {
        if (!File.Exists(_secretsPath)) return;
        try
        {
            var payload = new Dictionary<string, string>();
            using (var doc = JsonDocument.Parse(File.ReadAllText(_secretsPath)))
                foreach (var p in doc.RootElement.EnumerateObject())
                    payload[p.Name] = p.Value.GetString() ?? "";

            var removedToken = payload.Remove(_secretsKey);
            var removedUser = payload.Remove(_secretsUserKey);
            if (!removedToken && !removedUser) return;

            if (payload.Count == 0) File.Delete(_secretsPath);
            else File.WriteAllText(_secretsPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* bästa försök – valvet läses ändå före filen */ }
    }
}

/// <summary>
/// Tunn wrapper mot Secret Service-API:t (org.freedesktop.secrets) via CLI-verktyget
/// <c>secret-tool</c> (paketet libsecret). Fungerar med KWallet 6, GNOME Keyring och
/// KeePassXC. Hemligheten skickas via stdin (ingen trunkering, inget klartext-argv)
/// och identifieras med attributen service=SystematiqTimeReporter, key=&lt;target&gt;.
/// Saknas verktyget eller daemonen returnerar metoderna false så att anroparen
/// faller vidare till nästa lagringsalternativ.
/// </summary>
internal static class SecretTool
{
    private const string Service = "SystematiqTimeReporter";

    public static bool TryRead(string key, out string? value)
    {
        value = null;
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("lookup");
            psi.ArgumentList.Add("service");
            psi.ArgumentList.Add(Service);
            psi.ArgumentList.Add("key");
            psi.ArgumentList.Add(key);

            using var p = Process.Start(psi);
            if (p is null) return false;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) return false;

            var trimmed = output.TrimEnd('\r', '\n');
            if (string.IsNullOrEmpty(trimmed)) return false;
            value = trimmed;
            return true;
        }
        catch
        {
            return false; // secret-tool saknas eller ingen Secret Service-daemon
        }
    }

    public static bool TryWrite(string key, string value)
    {
        try
        {
            var psi = new ProcessStartInfo("secret-tool")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("store");
            psi.ArgumentList.Add("--label");
            psi.ArgumentList.Add($"{Service}: {key}");
            psi.ArgumentList.Add("service");
            psi.ArgumentList.Add(Service);
            psi.ArgumentList.Add("key");
            psi.ArgumentList.Add(key);

            using var p = Process.Start(psi);
            if (p is null) return false;
            p.StandardInput.Write(value);
            p.StandardInput.Close();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>Tunn P/Invoke-wrapper mot advapi32 (Windows Credential Manager).</summary>
internal static class WinCred
{
    private const int CRED_TYPE_GENERIC = 1;
    private const int CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CREDENTIAL
    {
        public int Flags;
        public int Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CredReadW")]
    private static extern bool CredRead(string target, int type, int reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "CredWriteW")]
    private static extern bool CredWrite(ref CREDENTIAL credential, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr cred);

    public static bool TryRead(string target, out string? token)
    {
        token = null;
        if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var ptr))
            return false;
        try
        {
            var cred = Marshal.PtrToStructure<CREDENTIAL>(ptr);
            if (cred.CredentialBlobSize > 0 && cred.CredentialBlob != IntPtr.Zero)
            {
                var bytes = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, bytes, 0, cred.CredentialBlobSize);
                token = Encoding.Unicode.GetString(bytes);
                return true;
            }
            return false;
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public static bool TryWrite(string target, string username, string token)
    {
        var blob = Encoding.Unicode.GetBytes(token);
        var blobPtr = Marshal.AllocHGlobal(blob.Length);
        var targetPtr = Marshal.StringToCoTaskMemUni(target);
        var userPtr = Marshal.StringToCoTaskMemUni(username);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var cred = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC,
                TargetName = targetPtr,
                CredentialBlobSize = blob.Length,
                CredentialBlob = blobPtr,
                Persist = CRED_PERSIST_LOCAL_MACHINE,
                UserName = userPtr,
            };
            return CredWrite(ref cred, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(blobPtr);
            Marshal.FreeCoTaskMem(targetPtr);
            Marshal.FreeCoTaskMem(userPtr);
        }
    }
}

/// <summary>
/// Tunn wrapper mot KDE Wallet via CLI-verktyget <c>kwallet-query</c> (paketet
/// <c>kwallet</c>). Kräver en aktiv KDE/Plasma-session (D-Bus). Saknas verktyget
/// eller sessionen returnerar metoderna false så att anroparen faller tillbaka
/// till secrets.json. Valvnamnet kan sättas via miljövariabeln
/// <c>KWALLET_NAME</c> (standard: <c>kdewallet</c>, Plasmas standardvalv).
/// </summary>
internal static class KdeWallet
{
    private static string WalletName =>
        Environment.GetEnvironmentVariable("KWALLET_NAME") is { Length: > 0 } n ? n : "kdewallet";

    public static bool TryRead(string folder, string key, out string? value)
    {
        value = null;
        try
        {
            var psi = new ProcessStartInfo("kwallet-query")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("--read-password");
            psi.ArgumentList.Add(key);
            psi.ArgumentList.Add("--folder");
            psi.ArgumentList.Add(folder);
            psi.ArgumentList.Add(WalletName);

            using var p = Process.Start(psi);
            if (p is null) return false;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) return false;

            // kwallet-query avslutar utskriften med radbrytning; saknad post => tom rad.
            var trimmed = output.TrimEnd('\r', '\n');
            if (string.IsNullOrEmpty(trimmed)) return false;
            value = trimmed;
            return true;
        }
        catch
        {
            return false; // kwallet-query saknas eller ingen D-Bus-session
        }
    }

    public static bool TryWrite(string folder, string key, string value)
    {
        try
        {
            var psi = new ProcessStartInfo("kwallet-query")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("--write-password");
            psi.ArgumentList.Add(key);
            psi.ArgumentList.Add("--folder");
            psi.ArgumentList.Add(folder);
            psi.ArgumentList.Add(WalletName);

            using var p = Process.Start(psi);
            if (p is null) return false;
            // kwallet-query läser hemligheten från stdin (ingen trunkering, inget klartext-argv).
            p.StandardInput.Write(value);
            p.StandardInput.Close();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}
