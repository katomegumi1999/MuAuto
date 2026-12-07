using System;
using System.IO;

namespace MuAuto.Services;

public class LoggerService : ILoggerService
{
    private readonly string _logDirectory;
    private readonly object _lock = new();

    public LoggerService()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _logDirectory = Path.Combine(localAppData, "MuAuto", "Logs");
        Directory.CreateDirectory(_logDirectory);
    }

    public void Info(string message) => Log("INFO", message);
    public void Warn(string message) => Log("WARN", message);
    public void Error(string message, Exception? ex = null)
    {
        string fullMessage = ex != null ? $"{message} | Exception: {ex}" : message;
        Log("ERROR", fullMessage);
    }

    private void Log(string level, string message)
    {
        try
        {
            string dateStr = DateTime.Now.ToString("yyyy-MM-dd");
            string logFile = Path.Combine(_logDirectory, $"{dateStr}.log");
            string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] [{level}] {message}{Environment.NewLine}";

            lock (_lock)
            {
                File.AppendAllText(logFile, line);
            }
        }
        catch
        {
            // Silently ignore logging failures to never crash app
        }
    }
}
