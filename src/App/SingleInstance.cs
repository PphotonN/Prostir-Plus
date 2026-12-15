namespace Prostir.App;

/// <summary>
/// Lets a second launch talk to the running instance instead of starting twice: "activate" shows
/// Personalize, "exit" closes it properly (used by the installer and the uninstaller).
/// </summary>
internal static class SingleInstance
{
    private static string EventName(string key, string what) => $"Prostir.{key}.{what}";

    /// <summary>True when an instance was listening.</summary>
    public static bool Signal(string key, string what = "activate")
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(EventName(key, what));
            signal.Set();
            return true;
        }
        catch (WaitHandleCannotBeOpenedException) { return false; /* none, or it is still starting */ }
    }

    public static RegisteredWaitHandle Listen(string key, string what, Action onSignal)
    {
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, EventName(key, what));
        return ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => onSignal(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Asks the instance for this data folder to exit and waits until it has (true) or the time is up.</summary>
    public static bool StopRunning(string key, TimeSpan wait)
    {
        if (!Signal(key, "exit")) return !Mutex.TryOpenExisting($"Prostir.{key}", out _);
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until)
        {
            if (!Mutex.TryOpenExisting($"Prostir.{key}", out var m)) return true;
            m.Dispose();
            Thread.Sleep(150);
        }
        return false;
    }
}
