namespace Prostir.Shell;

/// <summary>
/// Notices changes made to a space's folder by Explorer, archivers or any program, and reports
/// them once things settle (debounced), on the UI thread. Renames are reported separately so
/// the item keeps its position and container. If Windows drops events (buffer overflow), a
/// full rescan is requested instead of guessing.
/// </summary>
internal sealed class FolderWatcher : IDisposable
{
    private readonly FileSystemWatcher watcher;
    private readonly System.Windows.Forms.Timer debounce = new() { Interval = 200 };
    private readonly SynchronizationContext ui;

    public event Action? Changed;
    public event Action<string, string>? Renamed; // old name, new name

    public FolderWatcher(string folder)
    {
        ui = SynchronizationContext.Current ?? throw new InvalidOperationException("Create on the UI thread.");
        watcher = new FileSystemWatcher(folder)
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite |
                           NotifyFilters.Size | NotifyFilters.Attributes,
            InternalBufferSize = 64 * 1024,
        };
        watcher.Created += (_, _) => Poke();
        watcher.Deleted += (_, _) => Poke();
        watcher.Changed += (_, _) => Poke();
        watcher.Renamed += (_, e) => ui.Post(_ => { Renamed?.Invoke(e.OldName ?? "", e.Name ?? ""); Poke(); }, null);
        watcher.Error += (_, e) => { Core.Log.Error("Folder watcher", e.GetException()); Poke(); };
        debounce.Tick += (_, _) => { debounce.Stop(); Changed?.Invoke(); };
        watcher.EnableRaisingEvents = true;
    }

    private void Poke() => ui.Post(_ => { debounce.Stop(); debounce.Start(); }, null);

    public void Dispose()
    {
        watcher.EnableRaisingEvents = false;
        watcher.Dispose();
        debounce.Dispose();
    }
}
