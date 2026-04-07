using System.IO;

namespace ClaudeMonitor;

public static class AppLog
{
    private static readonly string _logPath;
    private static readonly object _lock = new();

    private const long MaxBytes  = 512 * 1024; // 512 KB max
    private const long KeepBytes = 256 * 1024; // keep last 256 KB

    static AppLog()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClaudeMonitor");
        Directory.CreateDirectory(dir);
        _logPath = Path.Combine(dir, "process.log");
        TrimIfNeeded();
    }

    private static void TrimIfNeeded()
    {
        try
        {
            var fi = new FileInfo(_logPath);
            if (!fi.Exists || fi.Length <= MaxBytes) return;

            // Keep only the last KeepBytes of the file
            using var fs = new FileStream(_logPath, FileMode.Open, FileAccess.ReadWrite);
            fs.Seek(-KeepBytes, SeekOrigin.End);
            // Skip to next newline so we don't cut mid-line
            int b;
            while ((b = fs.ReadByte()) != -1 && b != '\n') { }
            long dataStart = fs.Position;
            long dataLen   = fs.Length - dataStart;

            byte[] tail = new byte[dataLen];
            fs.Read(tail, 0, (int)dataLen);
            fs.SetLength(0);
            fs.Write(tail, 0, tail.Length);
        }
        catch { }
    }

    public static string LogPath => _logPath;

    public static void Write(string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
        lock (_lock)
        {
            try { File.AppendAllText(_logPath, line + Environment.NewLine); }
            catch { }
        }
    }
}
