// Prostir+ Setup. Built by installer\build-installer.ps1 with the C# compiler that ships with
// Windows (.NET Framework 4.x, C# 5), so it runs on every Windows 10/11 without anything else.
// The program itself (self-contained .NET 8) is embedded as payload.zip.
//
// Per user, no administrator rights:
//   program        %LOCALAPPDATA%\Programs\Prostir (or the folder chosen)
//   Apps entry     HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Prostir → "Prostir.exe --uninstall"
//   Start menu     %APPDATA%\Microsoft\Windows\Start Menu\Programs\Prostir+.lnk
//   autostart      HKCU\...\Run "Prostir+" (if chosen; Prostir+ moves it to its sign-in task)
//
// Command line: /S silent with defaults · /D=<folder> · /NOLAUNCH · /NOAUTOSTART
//               /STAGEONLY extracts into /D and touches nothing else (for tests)

using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Prostir+ Setup")]
[assembly: AssemblyProduct("Prostir+")]
[assembly: AssemblyCompany("PphotonN")]
[assembly: AssemblyCopyright("Copyright © PphotonN · GPL-3.0")]

namespace ProstirSetup
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var o = new Options(args);
            if (o.Silent || o.StageOnly)
            {
                try
                {
                    Installer.Install(o, null);
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    return 1;
                }
            }
            try { SetProcessDpiAwareness(2); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm(o));
            return 0;
        }

        [DllImport("shcore.dll")]
        private static extern int SetProcessDpiAwareness(int value);
    }

    internal sealed class Options
    {
        public bool Silent, StageOnly, Launch = true, Autostart = true, StartMenu = true;
        public string Folder;

        public Options(string[] args)
        {
            string existing = Installer.ExistingFolder();
            Folder = existing ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Prostir");
            // An update keeps the user's choice: no autostart forced back on.
            if (existing != null) Autostart = Installer.AutostartEnabled();
            foreach (string a in args)
            {
                string u = a.ToUpperInvariant();
                if (u == "/S") Silent = true;
                else if (u == "/STAGEONLY") StageOnly = true;
                else if (u == "/NOLAUNCH") Launch = false;
                else if (u == "/NOAUTOSTART") Autostart = false;
                else if (u.StartsWith("/D=")) Folder = Path.GetFullPath(a.Substring(3).Trim('"'));
            }
        }
    }

    internal static class L
    {
        public static readonly bool Uk = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "uk";
        public static string T(string uk, string en) { return Uk ? uk : en; }
    }

    internal static class Installer
    {
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Prostir";
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "Prostir+";
        public const string Exe = "Prostir.exe";

        public static string Version
        {
            get
            {
                using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("version.txt"))
                using (var r = new StreamReader(s)) return r.ReadToEnd().Trim();
            }
        }

        /// <summary>Prostir+ 1.1.1+ starts through a sign-in task (made by Prostir+ itself); older ones through the Run key.</summary>
        public static string TaskName { get { return "Prostir+ (" + Environment.UserName + ")"; } }

        public static bool AutostartEnabled()
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                if (run != null && run.GetValue(RunValue) != null) return true;
            return Schtasks("/Query /TN \"" + TaskName + "\"") == 0;
        }

        public static int Schtasks(string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments);
                psi.UseShellExecute = false; psi.CreateNoWindow = true; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000)) return -1;
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }

        public static string ExistingFolder()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
            {
                var v = key == null ? null : key.GetValue("InstallLocation") as string;
                return string.IsNullOrEmpty(v) ? null : v;
            }
        }

        public static string ExistingVersion()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(UninstallKey))
                return key == null ? null : key.GetValue("DisplayVersion") as string;
        }

        /// <summary>The Evergreen WebView2 Runtime, per machine or per user.</summary>
        public static bool HasWebView2()
        {
            const string client = @"Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
            foreach (var path in new[] { @"SOFTWARE\WOW6432Node\" + client, @"SOFTWARE\" + client })
            {
                foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
                {
                    using (var key = hive.OpenSubKey(path))
                    {
                        var pv = key == null ? null : key.GetValue("pv") as string;
                        if (!string.IsNullOrEmpty(pv) && pv != "0.0.0.0") return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Runs every step; progress (0..1, text) goes to report when there is a window.</summary>
        public static void Install(Options o, Action<double, string> report)
        {
            if (report == null) report = delegate { };
            string target = o.Folder.TrimEnd('\\');
            string stage = target + ".new";
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            Directory.CreateDirectory(stage);

            report(0, L.T("Розпаковування…", "Extracting…"));
            using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
            using (var zip = new ZipArchive(payload, ZipArchiveMode.Read))
            {
                int done = 0, count = zip.Entries.Count;
                foreach (var entry in zip.Entries)
                {
                    string path = Path.GetFullPath(Path.Combine(stage, entry.FullName));
                    if (!path.StartsWith(stage + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\")) { Directory.CreateDirectory(path); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    entry.ExtractToFile(path, true);
                    if (++done % 8 == 0) report(0.85 * done / count, L.T("Розпаковування…", "Extracting…"));
                }
            }
            File.WriteAllText(Path.Combine(stage, "install.json"),
                "{ \"version\": \"" + Version + "\", \"installed\": \"" + DateTime.UtcNow.ToString("o") + "\" }", new UTF8Encoding(false));

            if (o.StageOnly)
            {
                Replace(stage, target);
                report(1, "");
                return;
            }

            report(0.88, L.T("Закриваємо Prostir+, якщо він працює…", "Closing Prostir+ if it is running…"));
            StopRunning(stage, target);

            report(0.92, L.T("Встановлення…", "Installing…"));
            Replace(stage, target);
            string exe = Path.Combine(target, Exe);

            report(0.96, L.T("Реєстрація…", "Registering…"));
            Register(target, exe);
            if (o.StartMenu) Shortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Prostir+.lnk"), exe, target);
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                // With autostart on, the Run key is a first step: Prostir+ moves it to its sign-in task
                // (faster at sign-in) on its first start. An existing sign-in task is kept as it is.
                bool task = Schtasks("/Query /TN \"" + TaskName + "\"") == 0;
                if (o.Autostart && !task) run.SetValue(RunValue, "\"" + exe + "\"");
                else if (run.GetValue(RunValue) != null) run.DeleteValue(RunValue);
                if (!o.Autostart && task) Schtasks("/Delete /TN \"" + TaskName + "\" /F");
            }

            report(1, L.T("Готово", "Done"));
            if (o.Launch) Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = target, UseShellExecute = true });
        }

        /// <summary>
        /// Asks the running Prostir+ (any copy using the usual data folder) to exit, with the new
        /// program's own --exit, and waits. A copy that does not answer in the folder being
        /// replaced is ended.
        /// </summary>
        private static void StopRunning(string stage, string target)
        {
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(Path.Combine(stage, Exe), "--exit") { UseShellExecute = false, CreateNoWindow = true }))
                    p.WaitForExit(15000);
            }
            catch { }
            foreach (var p in Process.GetProcessesByName("Prostir"))
            {
                try
                {
                    string file = p.MainModule.FileName;
                    if (string.Equals(Path.GetDirectoryName(file), target, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); }
                }
                catch { }
            }
        }

        /// <summary>The new folder takes the old one's place; the old one is removed (or left for the next run if locked).</summary>
        private static void Replace(string stage, string target)
        {
            string old = null;
            if (Directory.Exists(target))
            {
                old = target + ".old-" + DateTime.Now.Ticks.ToString("x");
                for (int i = 0; ; i++)
                {
                    try { Directory.Move(target, old); break; }
                    catch (IOException)
                    {
                        if (i >= 20) throw new IOException(L.T("Папку програми зайнято іншою програмою: ", "The program folder is in use: ") + target);
                        Thread.Sleep(500);
                    }
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            Directory.Move(stage, target);
            if (old != null) { try { Directory.Delete(old, true); } catch { } }
            // Leftovers of earlier updates that were locked at the time.
            try
            {
                foreach (var dir in Directory.GetDirectories(Path.GetDirectoryName(target), Path.GetFileName(target) + ".old-*"))
                {
                    try { Directory.Delete(dir, true); } catch { }
                }
            }
            catch { }
        }

        private static void Register(string target, string exe)
        {
            long size = 0;
            foreach (var f in Directory.GetFiles(target, "*", SearchOption.AllDirectories)) size += new FileInfo(f).Length;
            using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", "Prostir+");
                key.SetValue("DisplayVersion", Version);
                key.SetValue("Publisher", "PphotonN");
                key.SetValue("DisplayIcon", exe + ",0");
                key.SetValue("InstallLocation", target);
                key.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                key.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet");
                key.SetValue("URLInfoAbout", "https://github.com/PphotonN/Prostir-Plus");
                key.SetValue("EstimatedSize", (int)(size / 1024), RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }
        }

        /// <summary>A .lnk through the Windows Script Host shell object (present on every Windows).</summary>
        private static void Shortcut(string lnk, string exe, string workDir)
        {
            Type type = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(type);
            try
            {
                object link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                Type lt = link.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { exe });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { workDir });
                lt.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { exe + ",0" });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { L.T("Окремий робочий стіл для кожного дисплея", "A desktop of its own for every display") });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                Marshal.FinalReleaseComObject(link);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }

    /// <summary>One window, laid out like a Windows 11 dialog; light or dark with the system.</summary>
    internal sealed class SetupForm : Form
    {
        private readonly Options options;
        private readonly bool dark;
        private readonly Color back, card, text, sub, accent, accentText, stroke;
        private readonly TextBox folder = new TextBox();
        private readonly CheckBox autostart = new CheckBox(), startMenu = new CheckBox(), launch = new CheckBox();
        private readonly Button install = new Button(), cancel = new Button(), browse = new Button();
        private readonly ProgressBar progress = new ProgressBar();
        private readonly Label status = new Label();
        private readonly Panel optionsPanel = new Panel();
        private bool working, finished;
        private float k = 1; // display scale: every size below is in 96-dpi pixels

        private int N(int v) { return (int)Math.Round(v * k); }
        private Rectangle R(int x, int y, int w, int h) { return new Rectangle(N(x), N(y), N(w), N(h)); }
        private Point P(int x, int y) { return new Point(N(x), N(y)); }
        private Size Z(int w, int h) { return new Size(N(w), N(h)); }

        public SetupForm(Options o)
        {
            options = o;
            dark = IsDark();
            back = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
            card = dark ? Color.FromArgb(43, 43, 43) : Color.White;
            text = dark ? Color.White : Color.FromArgb(27, 27, 27);
            sub = dark ? Color.FromArgb(200, 200, 200) : Color.FromArgb(96, 96, 96);
            accent = dark ? Color.FromArgb(76, 194, 255) : Color.FromArgb(0, 95, 184);
            accentText = dark ? Color.Black : Color.White;
            stroke = dark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(229, 229, 229);

            string existing = Installer.ExistingVersion();
            Text = Text_("Prostir+ — встановлення", "Prostir+ Setup");
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Font = new Font("Segoe UI", 9.75f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = back;
            ForeColor = text;
            AutoScaleMode = AutoScaleMode.None;
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            ClientSize = Z(560, 430);

            var logo = new PictureBox { Image = new Icon(Icon, 64, 64).ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom, Bounds = R(28, 26, 56, 56) };
            var title = new Label { Text = "Prostir+", Font = new Font("Segoe UI Variable Display", 20f, FontStyle.Bold), AutoSize = true, Location = P(95, 20), ForeColor = text };
            var subtitle = new Label
            {
                Text = Text_("Окремий робочий стіл для кожного дисплея", "A desktop of its own for every display"),
                AutoSize = true, Location = P(99, 64), ForeColor = sub,
            };
            var version = new Label
            {
                Text = Text_("Версія ", "Version ") + Installer.Version
                    + (existing != null ? Text_(" · зараз встановлено " + existing, " · installed now: " + existing) : ""),
                AutoSize = true, Location = P(99, 84), ForeColor = sub,
            };
            Controls.AddRange(new Control[] { logo, title, subtitle, version });

            optionsPanel.Bounds = R(24, 118, 512, 226);
            optionsPanel.BackColor = card;
            optionsPanel.Paint += (s, e) => { using (var pen = new Pen(stroke)) e.Graphics.DrawRectangle(pen, 0, 0, optionsPanel.Width - 1, optionsPanel.Height - 1); };
            Controls.Add(optionsPanel);

            var folderLabel = new Label { Text = Text_("Папка програми", "Program folder"), AutoSize = true, Location = P(18, 16), ForeColor = text, BackColor = card };
            folder.Text = o.Folder;
            folder.Bounds = R(20, 42, 370, 28);
            folder.BorderStyle = BorderStyle.FixedSingle;
            folder.BackColor = dark ? Color.FromArgb(55, 55, 55) : Color.FromArgb(251, 251, 251);
            folder.ForeColor = text;
            Style(browse, false);
            browse.Text = Text_("Змінити…", "Change…");
            browse.Bounds = R(398, 40, 96, 30);
            browse.Click += delegate { Browse(); };
            optionsPanel.Controls.AddRange(new Control[] { folderLabel, folder, browse });

            Check(autostart, Text_("Запускати разом з Windows", "Start with Windows"), o.Autostart, 86);
            Check(startMenu, Text_("Ярлик у меню «Пуск»", "Shortcut in the Start menu"), o.StartMenu, 116);
            Check(launch, Text_("Запустити Prostir+ після встановлення", "Start Prostir+ when done"), o.Launch, 146);

            if (!Installer.HasWebView2())
            {
                var warn = new LinkLabel
                {
                    Text = Text_("Потрібен Microsoft Edge WebView2 Runtime — завантажити", "Microsoft Edge WebView2 Runtime is needed — download"),
                    AutoSize = true, Location = P(18, 186), BackColor = card, LinkColor = accent, ActiveLinkColor = accent,
                };
                warn.LinkClicked += delegate { Process.Start("https://go.microsoft.com/fwlink/p/?LinkId=2124703"); };
                optionsPanel.Controls.Add(warn);
            }
            else
            {
                optionsPanel.Controls.Add(new Label
                {
                    Text = Text_("Без прав адміністратора · лише для вашого облікового запису", "No administrator rights · for your account only"),
                    AutoSize = true, Location = P(18, 190), ForeColor = sub, BackColor = card,
                });
            }

            progress.Bounds = R(24, 358, 512, 6);
            progress.Visible = false;
            status.Bounds = R(24, 372, 296, 48);
            status.ForeColor = sub;
            Controls.AddRange(new Control[] { progress, status });

            Style(install, true);
            install.Text = existing != null ? Text_("Оновити", "Update") : Text_("Встановити", "Install");
            install.Bounds = R(316, 378, 120, 34);
            install.Click += delegate { if (finished) Close(); else Start(); };
            Style(cancel, false);
            cancel.Text = Text_("Скасувати", "Cancel");
            cancel.Bounds = R(444, 378, 92, 34);
            cancel.Click += delegate { Close(); };
            Controls.AddRange(new Control[] { install, cancel });
            AcceptButton = install;
            ActiveControl = install;
            CancelButton = cancel;
        }

        private static string Text_(string uk, string en) { return L.T(uk, en); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = dark ? 1 : 0;
            try { DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { } // dark title bar
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (working) e.Cancel = true; // never half-installed
            base.OnFormClosing(e);
        }

        private void Check(CheckBox box, string label, bool value, int y)
        {
            box.Text = label;
            box.Checked = value;
            box.AutoSize = true;
            box.Location = P(20, y);
            box.ForeColor = text;
            box.BackColor = card;
            box.FlatStyle = FlatStyle.Standard; // System would draw the text black on the dark card
            optionsPanel.Controls.Add(box);
        }

        private void Style(Button b, bool primary)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = primary ? accent : stroke;
            b.FlatAppearance.BorderSize = 1;
            b.BackColor = primary ? accent : (dark ? Color.FromArgb(55, 55, 55) : Color.FromArgb(251, 251, 251));
            b.ForeColor = primary ? accentText : text;
            b.UseVisualStyleBackColor = false;
            b.Cursor = Cursors.Default;
        }

        private void Browse()
        {
            using (var d = new FolderBrowserDialog { Description = Text_("Куди встановити Prostir+", "Where to install Prostir+"), SelectedPath = folder.Text })
            {
                if (d.ShowDialog(this) == DialogResult.OK)
                    folder.Text = Path.GetFileName(d.SelectedPath).Equals("Prostir", StringComparison.OrdinalIgnoreCase) ? d.SelectedPath : Path.Combine(d.SelectedPath, "Prostir");
            }
        }

        private void Start()
        {
            options.Folder = folder.Text.Trim();
            options.Autostart = autostart.Checked;
            options.StartMenu = startMenu.Checked;
            options.Launch = launch.Checked;
            try { options.Folder = Path.GetFullPath(options.Folder); }
            catch { MessageBox.Show(this, Text_("Папку вказано неправильно.", "The folder is not valid."), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            working = true;
            optionsPanel.Enabled = install.Enabled = cancel.Enabled = false;
            progress.Visible = true;
            var worker = new Thread(delegate ()
            {
                string error = null;
                try { Installer.Install(options, (p, s) => BeginInvoke(new Action(delegate { progress.Value = (int)(p * 100); status.Text = s; }))); }
                catch (Exception ex) { error = ex.Message; }
                BeginInvoke(new Action(delegate { Done(error); }));
            });
            worker.IsBackground = true;
            worker.Start();
        }

        private void Done(string error)
        {
            working = false;
            if (error != null)
            {
                progress.Visible = false;
                status.Text = "";
                optionsPanel.Enabled = install.Enabled = cancel.Enabled = true;
                MessageBox.Show(this, Text_("Не вдалося встановити Prostir+.\n\n", "Prostir+ could not be installed.\n\n") + error, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finished = true;
            progress.Value = 100;
            status.Text = Text_("Prostir+ встановлено. Видалити його можна в Параметри → Програми.", "Prostir+ is installed. Remove it in Settings → Apps.");
            status.Width = N(300);
            install.Text = Text_("Готово", "Done");
            install.Enabled = true;
            cancel.Visible = false;
        }

        private static bool IsDark()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            {
                object v = key == null ? null : key.GetValue("AppsUseLightTheme");
                return v is int && (int)v == 0;
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
