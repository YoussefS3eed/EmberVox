namespace EmberVox.Core;

/// <summary>
/// Lightweight operational diagnostic logger writing to %LOCALAPPDATA%\EmberVox\logs\app.log.
/// Strict privacy rule: NEVER log API keys, secrets, audio samples, or user transcripts.
/// </summary>
public static class AppLogger
{
    private static readonly object WriteLock = new();
    public static string LogFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "EmberVox",
        "logs",
        "app.log");

    public static void Info(string category, string message) => Write("INFO", category, message);
    public static void Warn(string category, string message) => Write("WARN", category, message);
    public static void Error(string category, string message, Exception? ex = null)
    {
        var detail = ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}";
        Write("ERROR", category, detail);
    }

    private static void Write(string level, string category, string message)
    {
        try
        {
            var dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{category}] {message}{Environment.NewLine}";
            lock (WriteLock)
            {
                // Rotate if > 2 MB
                if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 2 * 1024 * 1024)
                {
                    var old = LogFilePath + ".old";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(LogFilePath, old);
                }
                File.AppendAllText(LogFilePath, line);
            }
        }
        catch
        {
            // Logging must never crash the app
        }
    }
}
