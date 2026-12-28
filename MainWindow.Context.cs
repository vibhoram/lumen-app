// D-Island (personal fork) - context awareness: step aside in full-screen games and video, stay quiet in calls.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using DIsland.Interop;
using DIsland.Services;

namespace DIsland;

public partial class MainWindow
{
    private enum NotificationState
    {
        NotPresent = 0, Busy = 1, RunningD3DFullScreen = 2, PresentationMode = 3, AcceptsNotifications = 4, QuietTime = 5, App = 6,
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out NotificationState state);

    private readonly DispatcherTimer _contextTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _autoHidden;
    private int _fullscreenTicks;

    private void WireContext()
    {
        _contextTimer.Tick += (_, _) => CheckFullscreen();
        _contextTimer.Start();
    }

    /// <summary>
    /// Full-screen games, video and presentations: the island hides itself, then comes back.
    /// Our own windows (Settings is borderless) must never count — Windows often reports them as
    /// "full screen", which made the pill vanish whenever Settings was open.
    /// </summary>
    private void CheckFullscreen()
    {
        if (!_settings.HideInFullscreen)
        {
            if (_autoHidden) { _autoHidden = false; SetIslandHidden(false); }
            return;
        }

        // Lumen Settings / What's New / etc. in the foreground → never auto-hide.
        if (ForegroundIsOurs())
        {
            _fullscreenTicks = 0;
            if (_autoHidden)
            {
                _autoHidden = false;
                SetIslandHidden(false);
            }
            return;
        }

        if (SHQueryUserNotificationState(out var state) != 0) return;
        var fullscreen = state is NotificationState.RunningD3DFullScreen or NotificationState.PresentationMode;
        // Win+Shift+S / Print Screen overlays also report as "full screen". Need a long debounce so a
        // normal snip doesn't hide the island; real games/video stay fullscreen for many seconds.
        _fullscreenTicks = fullscreen ? _fullscreenTicks + 1 : 0;
        if (fullscreen && !IslandHidden && _fullscreenTicks >= 8)
        {
            _autoHidden = true;
            SetIslandHidden(true);
        }
        else if (!fullscreen && _autoHidden)
        {
            _autoHidden = false;
            SetIslandHidden(false); // only undo our own hiding, never one the user asked for
        }
    }

    /// <summary>True when the foreground HWND belongs to this process (Settings, What's New, …).</summary>
    private static bool ForegroundIsOurs()
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        NativeMethods.GetWindowThreadProcessId(fg, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>Settings is on screen (even if not focused) — used to avoid Magic-Shake hiding mid-edit.</summary>
    private static bool SettingsIsVisible()
    {
        foreach (Window w in Application.Current.Windows)
            if (w is SettingsWindow { IsVisible: true }) return true;
        return false;
    }

    /// <summary>True while the cursor is over the Settings window (scrolling in there must not count as a shake).</summary>
    private static bool CursorOverSettings()
    {
        if (!NativeMethods.GetCursorPos(out var c)) return false;
        foreach (Window w in Application.Current.Windows)
        {
            if (w is not SettingsWindow { IsVisible: true }) continue;
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (NativeMethods.GetWindowRect(h, out var rc) && c.X >= rc.Left && c.X <= rc.Right && c.Y >= rc.Top && c.Y <= rc.Bottom) return true;
        }
        return false;
    }
}
