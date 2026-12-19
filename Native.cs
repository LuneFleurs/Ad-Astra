using System.Runtime.InteropServices;
using System.Text;

namespace AdAstra;

internal static class Native
{
    internal const int GW_OWNER = 4, GWL_EXSTYLE = -20, WS_EX_NOACTIVATE = 0x08000000;
    internal const int GWL_STYLE = -16, WS_CHILD = 0x40000000;
    internal const uint EVENT_SYSTEM_MOVESIZESTART = 0x000A, EVENT_SYSTEM_MOVESIZEEND = 0x000B;
    internal const uint EVENT_OBJECT_CREATE = 0x8000, EVENT_OBJECT_DESTROY = 0x8001,
        EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003,
        EVENT_OBJECT_LOCATIONCHANGE = 0x800B, EVENT_OBJECT_NAMECHANGE = 0x800C,
        EVENT_OBJECT_PARENTCHANGE = 0x800F;
    internal const uint WINEVENT_SKIPOWNPROCESS = 2;
    internal const int SIMPLEREGION = 2;
    private const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOZORDER = 4, SWP_NOACTIVATE = 0x10,
        SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80, SWP_NOOWNERZORDER = 0x200;
    private const uint KeepPosition = SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly int Width => Right - Left;
        internal readonly int Height => Bottom - Top;
        internal readonly Size Size => new(Width, Height);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Placement
    {
        internal int Length, Flags, ShowCmd;
        internal Point MinPosition, MaxPosition;
        internal Rect Normal;
    }

    internal delegate void WinEventProc(nint hook, uint type, nint hwnd, int objectId,
        int childId, uint thread, uint time);
    internal delegate bool EnumWindowProc(nint hwnd, nint data);

    [DllImport("user32.dll")]
    internal static extern bool EnumThreadWindows(uint thread, EnumWindowProc callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern nint FindWindowEx(nint parent, nint after, string? className, string? title);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder buffer, int capacity);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")]
    internal static extern nint GetWindow(nint hwnd, int command);
    [DllImport("user32.dll")]
    internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")]
    internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")]
    internal static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")]
    internal static extern bool IsHungAppWindow(nint hwnd);
    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    internal static extern bool GetWindowPlacement(nint hwnd, ref Placement placement);
    [DllImport("user32.dll")]
    internal static extern bool SetWindowPlacement(nint hwnd, ref Placement placement);
    [DllImport("user32.dll")]
    internal static extern int GetWindowRgnBox(nint hwnd, out Rect bounds);
    [DllImport("user32.dll")]
    internal static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("gdi32.dll")]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint obj);
    [DllImport("user32.dll")]
    internal static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback,
        uint process, uint thread, uint flags);
    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(nint hook);

    internal static string ClassName(nint hwnd)
    {
        var buffer = new StringBuilder(128);
        GetClassName(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    internal static bool SetVisible(nint hwnd, bool visible) =>
        SetWindowPos(hwnd, 0, 0, 0, 0, 0, KeepPosition | SWP_NOSIZE | (visible ? SWP_SHOWWINDOW : SWP_HIDEWINDOW));

    internal static bool Resize(nint hwnd, int width, int height) =>
        SetWindowPos(hwnd, 0, 0, 0, width, height, KeepPosition);

    internal static bool Move(nint hwnd, Point position) =>
        SetWindowPos(hwnd, 0, position.X, position.Y, 0, 0,
            SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);

    internal static bool Clip(nint hwnd, Size size)
    {
        nint region = CreateRectRgn(0, 0, size.Width, size.Height);
        if (region == 0) return false;
        if (SetWindowRgn(hwnd, region, true) != 0) return true; // Windows owns the region on success.
        DeleteObject(region);
        return false;
    }
}
