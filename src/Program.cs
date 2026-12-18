using System.Security.Cryptography;
using System.Text;
using Prostir.App;
using Prostir.Core;

namespace Prostir;

/// <summary>Command line switches. Everything is optional; the defaults are the normal desktop mode.</summary>
public sealed record AppOptions(string DataRoot, bool Windowed, bool Safe, string Command = "", bool Quiet = false)
{
    public static string DefaultDataRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Prostir");

    public static AppOptions Parse(string[] args)
    {
        string root = DefaultDataRoot;
        bool windowed = false, safe = false, quiet = false;
        string command = "";
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--data" when i + 1 < args.Length:
                    root = Path.GetFullPath(args[++i]);
                    break;
                case "--windowed":
                    windowed = true;
                    break;
                case "--safe":
                    safe = true;
                    break;
                case "--exit": // closes the running instance (installer)
                    command = "exit";
                    break;
                case "--uninstall":
                    command = "uninstall";
                    break;
                case "--quiet":
                    quiet = true;
                    break;
            }
        }
        return new AppOptions(root, windowed, safe, command, quiet);
    }
}

internal static class Program
{
    public static string InstanceKey(string dataRoot) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataRoot.ToLowerInvariant())))[..16];

    [STAThread]
    private static void Main(string[] args)
    {
        var options = AppOptions.Parse(args);

        // Not tied to the program that started us: see JobEscape.
        // (Skipped for DevTools test runs: a restart through Explorer would drop their environment.)
        if (options.Command == "" && Environment.GetEnvironmentVariable("PROSTIR_DEVTOOLS") != "1"
            && JobEscape.RelaunchedOutsideJob(args)) return;

        // One instance per data folder, so an isolated test profile can run next to the real one.
        string key = InstanceKey(options.DataRoot);
        if (options.Command == "exit")
        {
            SingleInstance.StopRunning(key, TimeSpan.FromSeconds(10));
            return;
        }
        if (options.Command == "uninstall")
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Uninstaller.Run(options, key);
            return;
        }
        using var mutex = new Mutex(true, $"Prostir.{key}", out bool first);
        if (!first)
        {
            SingleInstance.Signal(key);
            return;
        }

        Directory.CreateDirectory(options.DataRoot);
        Log.Init(options.DataRoot);
        if (JobEscape.Note != "") Log.Info(JobEscape.Note);
        if (string.Equals(options.DataRoot, AppOptions.DefaultDataRoot, StringComparison.OrdinalIgnoreCase))
            NameMigration.Run(options.DataRoot);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += (_, e) => Log.Error("UI thread", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("Unhandled", e.ExceptionObject as Exception);
        // So a run that ends without "Exit" in the log shows whether .NET saw the process end at all:
        // no line means it was killed from outside (Task Manager, another program) or died natively.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Log.Info("Process exit");

        // A marker that only a clean exit removes: if it is still there, the last run crashed (or the
        // PC lost power), and this start offers safe mode — plain colour backgrounds, nothing heavy.
        string marker = Path.Combine(options.DataRoot, "running.marker");
        if (File.Exists(marker) && !options.Safe && !options.Windowed)
        {
            string last = "";
            try { last = File.ReadAllText(marker).Trim(); } catch { }
            Log.Info($"Previous run (pid {last}) did not exit cleanly");
            var answer = MessageBox.Show(
                "Минулого разу Prostir+ завершився неочікувано.\n\nЗапустити в безпечному режимі? Фони-зображення й відео буде вимкнено, файли й налаштування не зміняться.\n\n" +
                "Prostir+ did not close properly last time. Start in safe mode?",
                "Prostir+", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1);
            if (answer == DialogResult.Yes) options = options with { Safe = true };
        }
        try { File.WriteAllText(marker, Environment.ProcessId.ToString()); } catch { }

        ProstirApp app;
        try
        {
            app = new ProstirApp(options, key);
        }
        catch (StateLoadException ex)
        {
            Log.Error("Startup refused", ex);
            MessageBox.Show(ex.Message, "Prostir+", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            try { File.Delete(marker); } catch { }
            return;
        }
        Application.Run(app);
        try { File.Delete(marker); } catch { }
    }
}
