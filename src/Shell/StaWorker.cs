using System.Collections.Concurrent;

namespace Prostir.Shell;

/// <summary>
/// A background single-threaded-apartment thread. Shell COM objects (icons, thumbnails) want STA,
/// and doing that work here keeps the UI thread free.
/// </summary>
internal sealed class StaWorker : IDisposable
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread thread;

    public StaWorker(string name)
    {
        thread = new Thread(Run) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public Task<T> Run<T>(Func<T> work)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add(() =>
        {
            try { tcs.SetResult(work()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task;
    }

    private void Run()
    {
        foreach (var action in queue.GetConsumingEnumerable())
            action();
    }

    public void Dispose() => queue.CompleteAdding();
}
