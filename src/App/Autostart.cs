using System.Diagnostics;
using System.Security;
using System.Text;
using Microsoft.Win32;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// Start with Windows. Prostir+ is the desktop, so it should be there the moment the user signs in.
/// The per-user Run key is processed late (Explorer starts those programs one by one, after a delay:
/// on a busy PC some 20-30 s after sign-in), so Prostir+ registers a sign-in task in Task Scheduler
/// for the current user instead: it starts at sign-in, at normal priority, with no delay, and needs no
/// administrator rights. Where the task cannot be made, the Run key is used as before.
/// </summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Prostir+";
    /// <summary>Marks a start by the sign-in task (see JobEscape: it waits for Explorer before restarting through it).</summary>
    public const string Flag = "--autostart";

    /// <summary>One task per Windows user: task names are shared by all users of the PC.</summary>
    public static string TaskName => $"Prostir+ ({Environment.UserName})";

    private static string Exe => Environment.ProcessPath ?? "";

    private static string Arguments(AppOptions options)
    {
        string args = Flag;
        if (!string.Equals(options.DataRoot, AppOptions.DefaultDataRoot, StringComparison.OrdinalIgnoreCase))
            args += $" --data \"{options.DataRoot}\"";
        return args;
    }

    private static string RunCommand(AppOptions options)
    {
        string command = $"\"{Exe}\"";
        if (!string.Equals(options.DataRoot, AppOptions.DefaultDataRoot, StringComparison.OrdinalIgnoreCase))
            command += $" --data \"{options.DataRoot}\"";
        return command;
    }

    /// <summary>This copy starts with Windows (through the task, or through the Run key where the task could not be made).</summary>
    public static bool IsEnabled(AppOptions options) => UsesTask(options) || RunKeyMatches(options);

    /// <summary>The sign-in task exists and starts this copy with these options.</summary>
    public static bool UsesTask(AppOptions options)
    {
        string? xml = QueryTask();
        if (xml == null) return false;
        return xml.Contains($"<Command>{SecurityElement.Escape(Exe)}</Command>", StringComparison.OrdinalIgnoreCase)
            && xml.Contains($"<Arguments>{SecurityElement.Escape(Arguments(options))}</Arguments>", StringComparison.OrdinalIgnoreCase);
    }

    private static bool RunKeyMatches(AppOptions options)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string value && string.Equals(value, RunCommand(options), StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(AppOptions options, bool enabled)
    {
        if (enabled)
        {
            string? error = CreateTask(options);
            if (error == null)
            {
                RemoveRunKey();
                Log.Info("Start with Windows: on (sign-in task)");
            }
            else
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                key.SetValue(ValueName, RunCommand(options));
                Log.Info($"Start with Windows: on (Run key; the sign-in task could not be made: {error})");
            }
        }
        else
        {
            if (QueryTask() != null) Schtasks($"/Delete /TN \"{TaskName}\" /F", out _);
            RemoveRunKey();
            Log.Info("Start with Windows: off");
        }
    }

    private static void RemoveRunKey()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key?.GetValue(ValueName) != null) key.DeleteValue(ValueName);
    }

    /// <summary>The task's definition, or null when there is none.</summary>
    private static string? QueryTask() => Schtasks($"/Query /TN \"{TaskName}\" /XML ONE", out string output) == 0 ? output : null;

    /// <summary>Makes (or replaces) the sign-in task. Null on success, else the reason.</summary>
    private static string? CreateTask(AppOptions options)
    {
        string user = $"{Environment.UserDomainName}\\{Environment.UserName}";
        string esc(string s) => SecurityElement.Escape(s) ?? "";
        // Priority 4 is a normal-priority start (Task Scheduler's default, 7, is below normal).
        // No time limit, not stopped on battery, one instance; it runs only in the user's own session.
        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Author>Prostir+</Author>
                <Description>Starts Prostir+ (the desktop) as soon as you sign in. Turn it off in Prostir+ settings.</Description>
              </RegistrationInfo>
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{esc(user)}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{esc(user)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>LeastPrivilege</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>true</AllowHardTerminate>
                <StartWhenAvailable>false</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <IdleSettings>
                  <StopOnIdleEnd>false</StopOnIdleEnd>
                  <RestartOnIdle>false</RestartOnIdle>
                </IdleSettings>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <RunOnlyIfIdle>false</RunOnlyIfIdle>
                <WakeToRun>false</WakeToRun>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>4</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{esc(Exe)}</Command>
                  <Arguments>{esc(Arguments(options))}</Arguments>
                  <WorkingDirectory>{esc(Path.GetDirectoryName(Exe) ?? "")}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;
        string file = Path.Combine(Path.GetTempPath(), $"prostir-task-{Environment.ProcessId}.xml");
        try
        {
            File.WriteAllText(file, xml, Encoding.Unicode);
            return Schtasks($"/Create /TN \"{TaskName}\" /XML \"{file}\" /F", out string output) == 0 ? null : output.Trim();
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    private static int Schtasks(string arguments, out string output)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), arguments)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } output = "schtasks did not answer"; return -1; }
            output = stdout.Result + stderr.Result;
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            output = ex.Message;
            return -1;
        }
    }
}
