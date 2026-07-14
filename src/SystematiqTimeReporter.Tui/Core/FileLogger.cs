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
        lock (_lock)
        {
            File.AppendAllText(CurrentFile, line + Environment.NewLine);
        }
        OnLine?.Invoke(line);
    }

    public void Dispose() { }
}
