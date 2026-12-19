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
    private Size clip;
    private int extension;
    private bool restoreBanner, normalSizeAdjusted;

    private KakaoWindow(nint main, nint banner, uint pid)
    {
        this.main = main;
        this.banner = banner;
        processId = pid;
    }

    internal nint MainHandle => main;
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
                !GetWindowRect(main, out var frame) || !GetWindowRect(banner, out var ad) ||
                Math.Abs(frame.Left - ad.Left) > 2 || Math.Abs(frame.Right - ad.Right) > 2 ||
                Math.Abs(frame.Bottom - ad.Bottom) > 2 || !IsBannerHeight(main, frame, ad)) continue;

            string qt = ClassName(main);
            if (!qt.StartsWith("Qt", StringComparison.Ordinal) || !qt.EndsWith("QWindowIcon", StringComparison.Ordinal) ||
                ClassName(banner) != qt || !IsKakaoTalk(pid)) continue;
            nint host = FindWindowEx(banner, 0, qt, null);
            if (host == 0 || FindWindowEx(host, 0, "Chrome_WidgetWin_0", null) == 0) continue;

            var target = new KakaoWindow(main, banner, pid);
            // Adopt an existing clip without enlarging the window a second time.
            var visible = new Size(frame.Width, frame.Height - ad.Height);
            if (MatchesClip(main, visible))
            {
                target.clip = visible;
                target.normalSizeAdjusted = !IsZoomed(main);
                target.extension = target.normalSizeAdjusted ? ad.Height : 0;
                target.restoreBanner = true;
            }
            return target;
        }
        return null;
    }

    private static bool IsBannerHeight(nint main, Rect frame, Rect ad)
    {
        uint dpi = GetDpiForWindow(main);
        return ad.Height * 3 < frame.Height && ad.Height * 96 >= 48 * dpi && ad.Height * 96 <= 160 * dpi;
    }

    private bool MainExists => GetWindowThreadProcessId(main, out uint pid) != 0 && pid == processId;
    internal bool Exists => MainExists && GetWindow(banner, GW_OWNER) == main &&
        GetWindowThreadProcessId(banner, out uint pid) != 0 && pid == processId;

    private static bool MatchesClip(nint hwnd, Size size) =>
        GetWindowRgnBox(hwnd, out var box) == SIMPLEREGION && box.Left == 0 && box.Top == 0 && box.Size == size;

    internal LayoutState Update()
    {
        if (IsHungAppWindow(main) || IsIconic(main)) return LayoutState.Waiting;
        if (!IsWindowVisible(main))
        {
            RestoreSize();
            return LayoutState.Waiting;
        }
        if (!GetWindowRect(main, out var frame) || !GetWindowRect(banner, out var ad) ||
            !IsBannerHeight(main, frame, ad)) return LayoutState.Waiting;

        if (clip.IsEmpty && GetWindowRgnBox(main, out _) != 0)
            return LayoutState.Unavailable; // Don't replace an unrelated window region.

        if (IsWindowVisible(banner))
        {
            if (!SetVisible(banner, false)) return LayoutState.Unavailable;
            restoreBanner = true;
        }

        // At login Qt can reserve the footer before showing the WebView. Reclaim
        // that space even when there was no visible banner for us to hide.
        bool maximized = IsZoomed(main);
        if (!normalSizeAdjusted && !maximized)
        {
            var original = frame;
            if (!Clip(main, original.Size)) return UndoFailedChange();
            clip = original.Size;
            if (!Resize(main, original.Width, original.Height + ad.Height) || !GetWindowRect(main, out frame))
                return UndoFailedChange();
            extension = Math.Max(0, frame.Height - original.Height);
            normalSizeAdjusted = true;
        }

        var visible = new Size(frame.Width, frame.Height - ad.Height);
        if (!MatchesClip(main, visible))
        {
            if (!Clip(main, visible)) return UndoFailedChange();
            clip = visible;
        }
        return extension > 0 && !maximized ? LayoutState.Filled : LayoutState.Cropped;
    }

    private LayoutState UndoFailedChange()
    {
        Restore();
        return LayoutState.Unavailable;
    }

    private void RestoreSize()
    {
        if (!clip.IsEmpty && MatchesClip(main, clip)) SetWindowRgn(main, 0, true);
        clip = Size.Empty;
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

    public void Dispose() => Restore();
}
