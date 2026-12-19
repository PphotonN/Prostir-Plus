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
            // A second start from the user opens the running copy's settings; one from the sign-in
            // task (Prostir+ already running, e.g. started another way) just ends quietly.
            if (!args.Contains(App.Autostart.Flag, StringComparer.OrdinalIgnoreCase)) SingleInstance.Signal(key);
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

        // A marker that only a clean exit removes: if it is still there, the last run did not close
        // properly (a crash, a power cut, or Windows ending it at shutdown). Prostir+ is the desktop, so
        // it never stops at start to ask: a question box at sign-in can sit unseen behind everything
        // and leave the screen empty. Only a run that died within two minutes of its own start (likely
        // a crash at start, which would repeat) makes this start go to safe mode; the tray says so.
        string marker = Path.Combine(options.DataRoot, "running.marker");
        if (File.Exists(marker) && !options.Safe && !options.Windowed)
        {
            string last = "";
            try { last = File.ReadAllText(marker).Trim(); } catch { }
            var started = File.GetLastWriteTimeUtc(marker);
            bool quickCrash = DateTime.UtcNow - started < TimeSpan.FromMinutes(2);
            Log.Info($"Previous run (pid {last}, started {started.ToLocalTime():yyyy-MM-dd HH:mm:ss}) did not exit cleanly" +
                (quickCrash ? "; it ended soon after its start, so this run is in safe mode" : ""));
            if (quickCrash) options = options with { Safe = true };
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
