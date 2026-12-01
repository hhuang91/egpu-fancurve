using System.Diagnostics;

namespace EgpuFanCurve.Core;

/// <summary>Minimal append-only log with a single rollover file.</summary>
public static class Log
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    /// <summary>Log file path; null disables file logging.</summary>
    public static string? FilePath { get; set; }

    /// <summary>Optional extra sink (e.g. the console in the CLI).</summary>
    public static Action<string>? Sink { get; set; }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {message}";
        Debug.WriteLine(line);
        Sink?.Invoke(line);
        if (FilePath is null) return;
        lock (Gate)
        {
            try
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes) File.Move(FilePath, FilePath + ".old", overwrite: true);
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
            catch
            {
                // Logging must never take the controller down.
            }
        }
    }
}
