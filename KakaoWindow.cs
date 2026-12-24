using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using static AdAstra.Native;

namespace AdAstra;

internal enum LayoutState { Waiting, Filled, Cropped, Unavailable }

internal sealed class KakaoWindow : IDisposable
{
    private const string UiHost = "KakaoTalkUI";
    private readonly nint main, banner;
    private readonly uint processId;
    private WindowClip clip;
    private readonly System.Windows.Forms.Timer settle = new() { Interval = 300 };
    private int? savedCorners;
    private bool restoreFrame;
    private int extension;
    private bool restoreBanner, normalSizeAdjusted;

    private KakaoWindow(nint main, nint banner, uint pid)
    {
        this.main = main;
        this.banner = banner;
        processId = pid;
        settle.Tick += (_, _) =>
        {
            settle.Stop();
            // A maximize/restore animation can repaint the entire HWND even
            // though GetWindowRgnBox still reports the correct clipped bounds.
            if (Exists && !IsIconic(main) && IsWindowVisible(main) && clip.Matches(main))
                clip.Apply(main);
        };
    }

    internal nint MainHandle => main;
    internal int Extension => extension;
    internal uint ProcessId => processId;
    internal bool Owns(nint hwnd) => hwnd == main || hwnd == banner;

    internal static bool IsKakaoTalk(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.ProcessName.Equals(UiHost, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false; // The window may have closed during discovery.
        }
    }

    internal static KakaoWindow? Find()
    {
        nint banner = 0;
        while ((banner = FindWindowEx(0, banner, null, UiHost)) != 0)
        {
            nint main = GetWindow(banner, GW_OWNER);
            if (main == 0 || !IsWindowVisible(main) || IsIconic(main) ||
                (GetWindowLong(banner, GWL_EXSTYLE) & WS_EX_NOACTIVATE) == 0) continue;

            uint thread = GetWindowThreadProcessId(main, out uint pid);
            if (thread == 0 || thread != GetWindowThreadProcessId(banner, out uint other) || pid != other ||
                !GetBounds(main, out var frame, out var client) || !GetWindowRect(banner, out var ad) ||
                !IsBannerHeight(main, frame, ad) || !(Aligned(client, ad) || Aligned(frame, ad))) continue;

            string qt = ClassName(main);
            if (!qt.StartsWith("Qt", StringComparison.Ordinal) || !qt.EndsWith("QWindowIcon", StringComparison.Ordinal) ||
                ClassName(banner) != qt || !IsKakaoTalk(pid)) continue;
            nint host = FindWindowEx(banner, 0, qt, null);
            if (host == 0 || FindWindowEx(host, 0, "Chrome_WidgetWin_0", null) == 0) continue;

            var target = new KakaoWindow(main, banner, pid);
            // Adopt an existing clip without enlarging the window a second time.
            bool maximized = IsZoomed(main);
            var visible = target.VisibleClip(frame, client, ad.Height, maximized);
            if (visible.Matches(main))
            {
                target.clip = visible;
                target.normalSizeAdjusted = !maximized;
                target.extension = target.normalSizeAdjusted ? ad.Height : 0;
                target.restoreBanner = true;
            }
            return target;
        }
        return null;
    }

    private static bool Aligned(Rect area, Rect banner) =>
        Math.Abs(area.Left - banner.Left) <= 2 && Math.Abs(area.Right - banner.Right) <= 2 &&
        Math.Abs(area.Bottom - banner.Bottom) <= 2;

    private WindowClip VisibleClip(Rect frame, Rect client, int footerHeight, bool maximized)
    {
        // A title-bar drag and a resize share the same WinEvent. Only the
        // actual client bounds should move the one-pixel resize edges.
        int left = Math.Max(0, client.Left - frame.Left - 1);
        int right = Math.Min(frame.Width, client.Right - frame.Left + 1);
        var bounds = Rectangle.FromLTRB(left, 0, right, client.Bottom - frame.Top - footerHeight);

        // Round the cropped surface, not the full HWND containing the hidden footer.
        if (maximized || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return new(bounds, 0);
        int diameter = savedCorners == DWMWCP_ROUNDSMALL ? 8 : 16;
        return new(bounds, (diameter * (int)GetDpiForWindow(main) + 48) / 96);
    }

    private bool SuppressFrame()
    {
        // A forced rounded outline is composed around the full HWND, outside
        // the window region. This preference is only available on Windows 11.
        if (GetDwmAttribute(main, DWMWA_WINDOW_CORNER_PREFERENCE, out int corners) &&
            corners != DWMWCP_DONOTROUND)
        {
            if (!SetDwmAttribute(main, DWMWA_WINDOW_CORNER_PREFERENCE, DWMWCP_DONOTROUND)) return false;
            savedCorners = corners;
        }

        if (!GetDwmAttribute(main, DWMWA_NCRENDERING_ENABLED, out int enabled)) return false;
        if (enabled == 0) return true;
        restoreFrame = SetDwmAttribute(main, DWMWA_NCRENDERING_POLICY, DWMNCRP_DISABLED);
        return restoreFrame;
    }

    private void RestoreFrame()
    {
        if (restoreFrame)
        {
            SetDwmAttribute(main, DWMWA_NCRENDERING_POLICY, DWMNCRP_USEWINDOWSTYLE);
            restoreFrame = false;
        }
        if (savedCorners is int corners)
        {
            SetDwmAttribute(main, DWMWA_WINDOW_CORNER_PREFERENCE, corners);
            savedCorners = null;
        }
    }

    private static bool IsBannerHeight(nint main, Rect frame, Rect ad)
    {
        uint dpi = GetDpiForWindow(main);
        return ad.Height * 3 < frame.Height && ad.Height * 96 >= 48 * dpi && ad.Height * 96 <= 160 * dpi;
    }

    private bool MainExists => GetWindowThreadProcessId(main, out uint pid) != 0 && pid == processId;
    internal bool Exists => MainExists && GetWindow(banner, GW_OWNER) == main &&
        GetWindowThreadProcessId(banner, out uint pid) != 0 && pid == processId;

    private void SnapToBottom(Rect frame)
    {
        // The hidden footer still counts toward the HWND's height. Use the
        // cropped surface both to select the monitor and to align its edge.
        var visible = clip.Bounds;
        visible.Offset(frame.Left, frame.Top);
        var work = Screen.FromRectangle(visible).WorkingArea;
        int delta = work.Bottom - visible.Bottom;
        if (delta == 0 || Math.Abs(delta) > 12 * GetDpiForWindow(main) / 96 ||
            visible.Height > work.Height) return;
        Move(main, new Point(frame.Left, frame.Top + delta));
    }

    internal LayoutState Update(Rectangle dragOrigin)
    {
        if (IsHungAppWindow(main) || IsIconic(main)) return LayoutState.Waiting;
        if (!IsWindowVisible(main))
        {
            RestoreSize();
            return LayoutState.Waiting;
        }
        if (!GetBounds(main, out var frame, out var client) || !GetWindowRect(banner, out var ad) ||
            !IsBannerHeight(main, frame, ad)) return LayoutState.Waiting;

        if (clip.IsEmpty && GetWindowRgnBox(main, out _) != 0)
            return LayoutState.Unavailable; // Don't replace an unrelated window region.

        if (IsWindowVisible(banner))
        {
            if (!SetVisible(banner, false)) return LayoutState.Unavailable;
            restoreBanner = true;
        }

        if (clip.IsEmpty && (!SuppressFrame() || !GetBounds(main, out frame, out client)))
            return UndoFailedChange();

        // At login Qt can reserve the footer before showing the WebView. Reclaim
        // that space even when there was no visible banner for us to hide.
        bool maximized = IsZoomed(main);
        if (!normalSizeAdjusted && !maximized)
        {
            var original = frame;
            var initial = VisibleClip(frame, client, 0, maximized);
            if (!initial.Apply(main)) return UndoFailedChange();
            clip = initial;
            if (!Resize(main, original.Width, original.Height + ad.Height) || !GetBounds(main, out frame, out client))
                return UndoFailedChange();
            extension = Math.Max(0, frame.Height - original.Height);
            normalSizeAdjusted = true;
        }

        var visible = VisibleClip(frame, client, ad.Height, maximized);
        if (visible != clip || !visible.Matches(main))
        {
            if (!visible.Apply(main) || !visible.Matches(main)) return UndoFailedChange();
            settle.Stop();
            clip = visible;
            settle.Start();
        }
        // Moving and resizing share the same notifications. Never pull a
        // resize, maximize or programmatic position change toward the taskbar.
        if (!maximized && !dragOrigin.IsEmpty && frame.Bounds.Size == dragOrigin.Size &&
            frame.Bounds.Location != dragOrigin.Location)
            SnapToBottom(frame);
        return extension > 0 && !maximized ? LayoutState.Filled : LayoutState.Cropped;
    }

    private LayoutState UndoFailedChange()
    {
        Restore();
        return LayoutState.Unavailable;
    }

    private void RestoreSize()
    {
        settle.Stop();
        if (!clip.IsEmpty && clip.Matches(main)) SetWindowRgn(main, 0, true);
        clip = default;
        RestoreFrame();
        normalSizeAdjusted = false;
        if (extension == 0) return;

        // Keep any user resizing. A minimized window's screen rectangle is not its restore size.
        if (IsIconic(main) || IsZoomed(main))
        {
            var placement = new Placement { Length = Marshal.SizeOf<Placement>() };
            if (GetWindowPlacement(main, ref placement) && placement.Normal.Height > extension)
            {
                placement.Normal.Bottom -= extension;
                SetWindowPlacement(main, ref placement);
            }
        }
        else if (GetWindowRect(main, out var frame) && frame.Height > extension)
        {
            Resize(main, frame.Width, frame.Height - extension);
        }
        extension = 0;
    }

    private void Restore()
    {
        if (!MainExists) return;
        RestoreSize();
        if (restoreBanner && Exists && IsWindowVisible(main) && !IsIconic(main)) SetVisible(banner, true);
        restoreBanner = false;
    }

    public void Dispose()
    {
        Restore();
        settle.Dispose();
    }
}
