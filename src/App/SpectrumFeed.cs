using Prostir.Desktop;

namespace Prostir.App;

/// <summary>
/// Sends the music's spectrum (see AudioSpectrum) to the desktops whose scene moves with the
/// sound. A desktop asks while such a scene is on screen and moving, and stops asking when the
/// scene rests (an app has the focus, a full-screen window covers it) or changes; with nobody
/// asking, the sound is not listened to at all.
/// </summary>
internal sealed class SpectrumFeed : IDisposable
{
    private readonly HashSet<DesktopWindow> wanting = new();
    private readonly AudioSpectrum spectrum = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 33 };
    private bool silentSent;

    public SpectrumFeed()
    {
        timer.Tick += (_, _) => Push();
    }

    public void Subscribe(DesktopWindow window, bool on)
    {
        if (on) wanting.Add(window); else wanting.Remove(window);
        Apply();
    }

    public void Forget(DesktopWindow window)
    {
        wanting.Remove(window);
        Apply();
    }

    /// <summary>Power saver: 15 updates a second instead of 30.</summary>
    public void SetSaver(bool on) => timer.Interval = on ? 66 : 33;

    private void Apply()
    {
        if (wanting.Count > 0 && !timer.Enabled)
        {
            spectrum.Start();
            Prostir.Core.Log.Info("Listening to the PC's sound for a scene");
            silentSent = false;
            timer.Start();
        }
        else if (wanting.Count == 0 && timer.Enabled)
        {
            timer.Stop();
            spectrum.Stop();
            Prostir.Core.Log.Info("Stopped listening to the PC's sound");
        }
    }

    private void Push()
    {
        var bands = spectrum.Read();
        bool silent = bands.All(b => b == 0);
        if (silent && silentSent) return; // one quiet frame is enough: the lines settle by themselves
        silentSent = silent;
        var message = new { type = "spectrum", bands = bands.Select(b => (int)b).ToArray() };
        foreach (var w in wanting.ToList()) w.Push(message);
    }

    public void Dispose()
    {
        timer.Dispose();
        spectrum.Dispose();
    }
}
