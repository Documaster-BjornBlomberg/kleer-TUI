namespace SystematiqTimeReporter.Core;

/// <summary>
/// Enkel daglig fil-logg: logg/log-YYYY-MM-DD.txt bredvid exe-filen.
/// Skickar även varje rad vidare till en valfri callback (för live-visning i TUI/CLI).
/// </summary>
public class FileLogger : IDisposable
{
    private readonly string _logDir;
    private readonly object _lock = new();
    public Action<string>? OnLine { get; set; }

    public FileLogger(AppSettings settings)
    {
        _logDir = AppPaths.LogDir(settings);
        Directory.CreateDirectory(_logDir);
    }

    private string CurrentFile => Path.Combine(_logDir, $"log-{DateTime.Now:yyyy-MM-dd}.txt");

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";
        // Loggning får ALDRIG kasta vidare till anroparen: vid start skriver flera trådar/
        // logger-instanser samtidigt till samma fil. Öppna delat (FileShare.ReadWrite) och
        // försök igen vid tillfällig låsning; släpp hellre en loggrad än att fälla ett
        // Jira-/Kleer-anrop (det var det som gav "K:?" i dag-listan).
        lock (_lock)
        {
            for (int attempt = 0; attempt < 6; attempt++)
            {
                try
                {
                    using var fs = new FileStream(CurrentFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    using var sw = new StreamWriter(fs);
                    sw.Write(line + Environment.NewLine);
                    break;
                }
                catch (IOException) { Thread.Sleep(15); }   // annan skrivning pågår – försök strax igen
                catch { break; }                            // aldrig kasta vidare
            }
        }
        OnLine?.Invoke(line);
    }

    public void Dispose() { }
}
