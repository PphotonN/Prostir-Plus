using System.Runtime.InteropServices;
using Prostir.Core;
using Prostir.Interop;
using Prostir.Shell;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using IDropTarget = Prostir.Interop.IDropTarget;

namespace Prostir.Desktop;

/// <summary>What is under a point of the desktop page.</summary>
internal readonly record struct DropRegion(string Kind, string? Name, string? ContainerId)
{
    public static readonly DropRegion Background = new("background", null, null);
    /// <summary>The zone or desktop around an icon that does not accept drops.</summary>
    public DropRegion Around => ContainerId != null ? new("container", null, ContainerId) : Background;
    public string Key => $"{Kind}|{Name}|{ContainerId}";
}

/// <summary>
/// Accepts drags from Explorer and other apps. The actual work is done by the Shell's own drop
/// target for the space folder (or for a folder/program icon under the cursor), so copy, move,
/// link, ZIP contents, conflict dialogs and undo behave exactly as on the Windows desktop.
/// Prostir+ only decides where the new icons appear.
/// </summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class DesktopDropTarget : IDropTarget, IDisposable
{
    private readonly DesktopWindow window;
    private readonly IDropTargetHelper? helper;
    private bool registered;

    private ComDataObject? data;
    private string[]? sourcePaths;
    private bool sameFolder;           // dragged from this space folder: just reposition
    private uint allowed;
    private IDropTarget? shellTarget;
    private string? targetKey;
    private bool shellEntered;
    private DropRegion region = DropRegion.Background;
    private readonly HashSet<string> rejected = new(); // icons that refused this drag
    // Some programs hand over files the Shell's target turns down while the mouse is still held:
    // 7-Zip offers paths in a temporary folder that it fills only when the button is released,
    // and some archivers offer only file contents. Prostir+ then accepts the drop itself and copies
    // (or writes) the files once they are there.
    private bool fallback;
    private bool everAccepted;
    private string formats = "";
    private uint lastEffect;

    /// <summary>A drag from another program is over this desktop now.</summary>
    public bool InDrag => data != null;

    public DesktopDropTarget(DesktopWindow window)
    {
        this.window = window;
        try { helper = (IDropTargetHelper)new DragDropHelper(); }
        catch (Exception ex) { Log.Error("Drag image helper", ex); }
    }

    public void Register(IntPtr hwnd)
    {
        if (registered) return;
        Ole.RevokeDragDrop(hwnd);
        int hr = Ole.RegisterDragDrop(hwnd, this);
        registered = hr >= 0;
        if (!registered) Log.Info($"RegisterDragDrop failed 0x{hr:X8}");
    }

    public void Revoke(IntPtr hwnd)
    {
        if (registered) Ole.RevokeDragDrop(hwnd);
        registered = false;
    }

    // ---- IDropTarget ---------------------------------------------------------------------------

    public int DragEnter(ComDataObject dataObject, uint keys, POINTL point, ref uint effect)
    {
        try
        {
            data = dataObject;
            allowed = effect;
            sourcePaths = Ole.Paths(dataObject);
            formats = string.Join(", ", Ole.Formats(dataObject));
            everAccepted = false;
            Log.Info($"Drag enter on display {window.Display.Number}: allowed={allowed} paths={sourcePaths?.Length.ToString() ?? "none"}"
                + (sourcePaths is { Length: > 0 } ? $" first={sourcePaths[0]}" : "") + $" formats=[{formats}]");
            sameFolder = sourcePaths is { Length: > 0 } && sourcePaths.All(p =>
                string.Equals(Path.GetDirectoryName(p)?.TrimEnd('\\'), window.Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
            var screen = new Point(point.X, point.Y);
            helper?.DragEnter(window.Handle, dataObject, ref screen, effect);
            effect = Update(keys, point);
            helper?.DragOver(ref screen, effect);
        }
        catch (Exception ex)
        {
            Log.Error("DragEnter", ex);
            effect = Ole.DROPEFFECT_NONE;
        }
        return 0;
    }

    public int DragOver(uint keys, POINTL point, ref uint effect)
    {
        try
        {
            allowed = effect;
            effect = Update(keys, point);
            var screen = new Point(point.X, point.Y);
            helper?.DragOver(ref screen, effect);
        }
        catch (Exception ex)
        {
            Log.Error("DragOver", ex);
            effect = Ole.DROPEFFECT_NONE;
        }
        return 0;
    }

    public int DragLeave()
    {
        try
        {
            Log.Info($"Drag left (or cancelled by the source): last effect={lastEffect}, ever accepted={everAccepted}");
            helper?.DragLeave();
            ReleaseTarget(leave: true);
            window.DropHover(null, 0);
        }
        finally { Reset(); window.DropEnded(); }
        return 0;
    }

    public int Drop(ComDataObject dataObject, uint keys, POINTL point, ref uint effect)
    {
        try
        {
            allowed = effect;
            uint chosen = Update(keys, point);
            var screen = new Point(point.X, point.Y);
            helper?.Drop(dataObject, ref screen, chosen);
            window.DropHover(null, 0);
            var css = window.ToCss(screen);

            if (chosen == Ole.DROPEFFECT_NONE)
            {
                Log.Info($"Drop refused on {region.Kind}: allowed={allowed} paths={sourcePaths?.Length.ToString() ?? "none"} formats=[{formats}]");
                ReleaseTarget(leave: true);
                effect = Ole.DROPEFFECT_NONE;
                return 0;
            }

            if (sameFolder && region.Kind != "item")
            {
                // Icons of this very space came back (drag-out and back, or from another window of
                // the same space): nothing to copy, only place them.
                ReleaseTarget(leave: true);
                window.DropArrived(css, region.ContainerId, sourcePaths!.Select(Path.GetFileName).OfType<string>().ToArray());
                effect = Ole.DROPEFFECT_NONE; // the source must not delete anything
                return 0;
            }

            if (fallback && region.Kind != "item")
            {
                ReleaseTarget(leave: true);
                effect = DropOurselves(dataObject, chosen, css);
                return 0;
            }

            if (shellTarget == null) { effect = Ole.DROPEFFECT_NONE; return 0; }
            if (region.Kind != "item") window.DropArrived(css, region.ContainerId, null);
            uint result = allowed;
            var target = shellTarget;
            shellTarget = null; // Drop consumes the target's drag session
            int hr = target.Drop(dataObject, keys, point, ref result);
            Marshal.ReleaseComObject(target);
            effect = hr >= 0 ? result : Ole.DROPEFFECT_NONE;
            Log.Info($"Drop into {region.Kind} {region.Name}: effect={effect} hr=0x{hr:X8} files={sourcePaths?.Length.ToString() ?? "virtual"}");
        }
        catch (Exception ex)
        {
            Log.Error("Drop", ex);
            effect = Ole.DROPEFFECT_NONE;
            window.Notify(ex.Message);
        }
        finally
        {
            ReleaseTarget(leave: false);
            Reset();
            window.DropEnded();
        }
        return 0;
    }

    // ---- target selection ----------------------------------------------------------------------

    /// <summary>Picks the target under the point, forwards the drag to it and returns its effect.</summary>
    private uint Update(uint keys, POINTL point)
    {
        var screen = new Point(point.X, point.Y);
        var hit = window.HitTest(window.ToCss(screen), sameFolder ? sourcePaths : null);
        if (hit.Kind == "item" && rejected.Contains(hit.Key)) hit = hit.Around;

        uint effect = Ole.DROPEFFECT_NONE;
        if (hit.Kind == "item")
        {
            effect = Forward(hit, keys, point);
            if (effect == Ole.DROPEFFECT_NONE)
            {
                // Not every file accepts drops (a text file doesn't): then it lands around the icon.
                rejected.Add(hit.Key);
                hit = hit.Around;
            }
        }
        if (hit.Kind != "item")
        {
            if (sameFolder)
            {
                // Icons of this space itself: nothing to copy, they are only placed.
                ReleaseTarget(leave: true);
                effect = (allowed & Ole.DROPEFFECT_MOVE) != 0 ? Ole.DROPEFFECT_MOVE : allowed & Ole.DROPEFFECT_COPY;
            }
            else
            {
                effect = Forward(hit, keys, point);
                fallback = false;
                if (effect == Ole.DROPEFFECT_NONE && data != null && (sourcePaths is { Length: > 0 } || Ole.VirtualFiles(data) is { Count: > 0 }))
                {
                    fallback = true;
                    effect = (keys & Ole.MK_SHIFT) != 0 && (allowed & Ole.DROPEFFECT_MOVE) != 0 ? Ole.DROPEFFECT_MOVE
                        : (allowed & Ole.DROPEFFECT_COPY) != 0 ? Ole.DROPEFFECT_COPY
                        : allowed & Ole.DROPEFFECT_MOVE;
                }
            }
        }
        if (effect != Ole.DROPEFFECT_NONE) everAccepted = true;
        lastEffect = effect;
        region = hit;
        window.DropHover(hit, effect);
        return effect;
    }

    private uint Forward(DropRegion hit, uint keys, POINTL point)
    {
        string key = hit.Kind == "item" ? hit.Key : "folder"; // zones and the background share the space folder
        if (key != targetKey)
        {
            ReleaseTarget(leave: true);
            targetKey = key;
            shellTarget = CreateTarget(hit);
        }
        if (shellTarget == null || data == null) return Ole.DROPEFFECT_NONE;

        uint effect = allowed;
        int hr = shellEntered ? shellTarget.DragOver(keys, point, ref effect) : shellTarget.DragEnter(data, keys, point, ref effect);
        shellEntered = true;
        return hr >= 0 ? effect : Ole.DROPEFFECT_NONE;
    }

    private IDropTarget? CreateTarget(DropRegion hit)
    {
        try
        {
            using var binding = ShellBinding.Open(window.Folder);
            if (hit.Kind == "item" && hit.Name != null)
            {
                var child = binding.Children([ShellItems.PathOf(window.Folder, hit.Name)]);
                return binding.UIObject<IDropTarget>(window.Handle, child);
            }
            return binding.ViewObject<IDropTarget>(window.Handle);
        }
        catch (Exception ex)
        {
            Log.Error($"Drop target for {hit.Kind} {hit.Name}", ex);
            return null;
        }
    }

    private void ReleaseTarget(bool leave)
    {
        if (shellTarget != null)
        {
            try { if (leave && shellEntered) shellTarget.DragLeave(); }
            catch { /* the Shell target may already be gone */ }
            Marshal.ReleaseComObject(shellTarget);
        }
        shellTarget = null;
        targetKey = null;
        shellEntered = false;
    }

    /// <summary>The Shell turned the drop down: copy the files (or write the offered contents) ourselves.</summary>
    private uint DropOurselves(ComDataObject dataObject, uint chosen, PointF css)
    {
        string folder = window.Folder;
        var paths = Ole.Paths(dataObject); // asked again: some sources create the files only now
        if (paths is { Length: > 0 } && paths.All(p => File.Exists(p) || Directory.Exists(p)))
        {
            bool move = chosen == Ole.DROPEFFECT_MOVE;
            window.DropArrived(css, region.ContainerId, null);
            bool ok = ShellOps.Transfer(paths, folder, move, window.Handle);
            Log.Info($"Drop (by Prostir+) of {paths.Length} file(s): move={move} ok={ok}");
            // A source must not delete what it gave when we copied: report a move only if it was one.
            return ok ? chosen : Ole.DROPEFFECT_NONE;
        }
        var files = Ole.VirtualFiles(dataObject);
        if (files is { Count: > 0 })
        {
            var names = Ole.SaveVirtualFiles(dataObject, files, folder);
            Log.Info($"Drop (by Prostir+) of {files.Count} virtual item(s) → {names.Count}");
            window.DropArrived(css, region.ContainerId, names.ToArray());
            return Ole.DROPEFFECT_COPY;
        }
        Log.Info($"Drop (by Prostir+) found nothing to copy: paths={paths?.Length.ToString() ?? "none"} formats=[{formats}]");
        window.Notify(window.UiText("dropNothing"));
        return Ole.DROPEFFECT_NONE;
    }

    private void Reset()
    {
        fallback = false;
        data = null;
        sourcePaths = null;
        sameFolder = false;
        region = DropRegion.Background;
        rejected.Clear();
    }

    public void Dispose()
    {
        ReleaseTarget(leave: false);
        if (helper != null) Marshal.ReleaseComObject(helper);
    }
}
