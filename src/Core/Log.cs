namespace Prostir.Core;

/// <summary>Small append-only diagnostic log in the data folder. Never throws.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? file;
    private const long MaxBytes = 1024 * 1024;

    public static void Init(string root)
    {
        file = Path.Combine(root, "prostir.log");
        try
        {
            if (File.Exists(file) && new FileInfo(file).Length > MaxBytes)
                File.Move(file, file + ".old", overwrite: true);
        }
        catch { /* logging must not stop startup */ }
        Info($"Start {Application.ProductVersion}");
    }

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string context, Exception? ex) => Write("ERROR", $"{context}: {ex}");

    private static void Write(string level, string message)
    {
        if (file == null) return;
        lock (Gate)
        {
            try { File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}"); }
            catch { /* ignore */ }
        }
    }
}
