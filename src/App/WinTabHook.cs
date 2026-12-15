using System.Diagnostics;
using System.Runtime.InteropServices;
using Prostir.Core;

namespace Prostir.App;

/// <summary>
/// Win+Tab opens the Prostir+ overview instead of Windows Task View. Windows reserves Win+Tab, so
/// it cannot be registered as a hotkey: a low-level keyboard hook takes the Tab while a Win key is
/// held. Only plain Win+Tab is taken (with Ctrl, Alt or Shift it goes to Windows as usual), and
/// key presses that Prostir+ itself sends pass through, so Task View can still be opened from the
/// overview. Removing the hook (setting off, pause, exit) gives Win+Tab straight back to Windows.
/// Like Alt+Tab: while Win stays down, every further Tab (Shift+Tab backwards) moves the choice,
/// and releasing Win reports it so the overview can switch to the chosen space.
/// </summary>
internal sealed class WinTabHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
    private const int VK_TAB = 0x09, VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const uint LLKHF_INJECTED = 0x10;
    /// <summary>An unassigned key code, pressed once so that releasing Win does not open Start.</summary>
    private const ushort VK_MASK = 0xE8;

    private readonly Action<int> onTab;
    private readonly Action onWinReleased;
    private readonly HookProc proc; // kept alive: the hook calls it from native code
    private IntPtr hook;
    private bool tabTaken; // the Tab of a Win+Tab we took: its key-up is taken as well
    private bool session;  // Win has stayed down since a Tab we took

    /// <param name="onTab">+1 for Win+Tab, -1 for Win+Shift+Tab during a session. Called on the hook thread: post, return fast.</param>
    /// <param name="onWinReleased">Win went up after a Tab we took.</param>
    public WinTabHook(Action<int> onTab, Action onWinReleased)
    {
        this.onTab = onTab;
        this.onWinReleased = onWinReleased;
        proc = Callback;
    }

    public bool Enabled => hook != IntPtr.Zero;

    public bool Enable()
    {
        if (hook != IntPtr.Zero) return true;
        using var module = Process.GetCurrentProcess().MainModule;
        hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(module?.ModuleName), 0);
        if (hook == IntPtr.Zero) Log.Info($"Win+Tab hook failed: {Marshal.GetLastWin32Error()}");
        else Log.Info("Win+Tab opens the Prostir+ overview");
        return hook != IntPtr.Zero;
    }

    public void Disable()
    {
        if (hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(hook);
        hook = IntPtr.Zero;
        tabTaken = false;
        session = false;
        Log.Info("Win+Tab returned to Windows");
    }

    public void Dispose() => Disable();

    private IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var key = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            int msg = wParam.ToInt32();
            bool down = msg is WM_KEYDOWN or WM_SYSKEYDOWN, up = msg is WM_KEYUP or WM_SYSKEYUP;
            if (up && key.vkCode is VK_LWIN or VK_RWIN && session && !Held(key.vkCode == VK_LWIN ? VK_RWIN : VK_LWIN))
            {
                session = false;
                onWinReleased(); // the key-up itself goes on to Windows
            }
            if (key.vkCode == VK_TAB && (key.flags & LLKHF_INJECTED) == 0)
            {
                if (up && tabTaken) { tabTaken = false; return 1; }
                bool win = Held(VK_LWIN) | Held(VK_RWIN);
                if (down && win && !Held(VK_CONTROL) && !Held(VK_MENU) && (session || !Held(VK_SHIFT)))
                {
                    // Held Tab repeats, like Alt+Tab.
                    if (!session) MaskStart();
                    tabTaken = true;
                    session = true;
                    onTab(Held(VK_SHIFT) ? -1 : 1); // posts to the UI thread; the hook must return quickly
                    return 1;
                }
                if (down && tabTaken) return 1;
            }
        }
        return CallNextHookEx(hook, code, wParam, lParam);
    }

    private static bool Held(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>Windows opens Start when Win is released with nothing pressed in between; this is that something.</summary>
    private static void MaskStart()
    {
        var inputs = new[]
        {
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_MASK } },
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_MASK, dwFlags = 2 /* KEYEVENTF_KEYUP */ } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    /// <summary>Opens Windows Task View (Win+Tab as Windows sees it); the hook lets these keys through.</summary>
    public static void OpenTaskView()
    {
        var inputs = new[]
        {
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_LWIN } },
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_TAB } },
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_TAB, dwFlags = 2 } },
            new INPUT { type = 1, ki = new KEYBDINPUT { wVk = VK_LWIN, dwFlags = 2 } },
        };
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    // INPUT is a union; the mouse member is the largest, so the keyboard member is padded to its size.
    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KEYBDINPUT ki;
        [FieldOffset(8)] private MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
}
