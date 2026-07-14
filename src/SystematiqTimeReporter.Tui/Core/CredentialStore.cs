using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SystematiqTimeReporter.Core;

/// <summary>
/// Hanterar Jira-API-token (hemlighet). Prioritetsordning vid läsning:
///   1. Windows Credential Manager (target = settings.credentialTarget)
///   2. secrets.json bredvid exe-filen  { "jiraApiToken": "..." }
///   3. Miljövariabel JIRA_API_TOKEN
/// Skrivning sker i första hand till Windows Credential Manager; om det inte går
/// (icke-Windows eller fel) skrivs token till secrets.json som fallback.
/// </summary>
public class CredentialStore
{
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

    public enum Source { None, CredentialManager, SecretsFile, Environment }

    public (string? token, Source source) GetToken()
    {
        if (OperatingSystem.IsWindows() && WinCred.TryRead(_target, out var winToken) && !string.IsNullOrEmpty(winToken))
            return (winToken, Source.CredentialManager);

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
