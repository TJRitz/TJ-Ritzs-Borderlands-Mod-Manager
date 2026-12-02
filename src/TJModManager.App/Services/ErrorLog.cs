using System.IO;
using TJModManager.Core.State;

namespace TJModManager.App.Services;

/// <summary>Simple append-only error log in the app data folder.</summary>
public static class ErrorLog
{
    private static readonly object Gate = new();
    private static string? _logFile;

    public static void Initialize(AppPaths paths)
    {
        paths.EnsureCreated();
        _logFile = Path.Combine(paths.LogsDirectory, "error-log.txt");
    }

    public static string LogFilePath => _logFile ?? "(not initialized)";

    public static void Log(string context, Exception? ex = null)
    {
        try
        {
            lock (Gate)
            {
                var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {context}";
                if (ex is not null)
                    line += $"\n  {Innermost(ex).GetType().Name}: {Innermost(ex).Message}\n  {ex}";
                if (_logFile is not null)
                    File.AppendAllText(_logFile, line + "\n");
                Entries.Add(line);
            }
        }
        catch { /* logging must never break the app */ }
    }

    public static List<string> Entries { get; } = new();

    /// <summary>Unwraps to the innermost exception (editor error-card rule).</summary>
    public static Exception Innermost(Exception ex)
    {
        while (ex.InnerException is not null)
            ex = ex.InnerException;
        return ex;
    }
}
