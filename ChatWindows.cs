using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;
using static AdAstra.Native;

namespace AdAstra;

internal sealed class ChatWindows : IDisposable
{
    private const int OpeningMs = 1500, SettleMs = 400;
    private const string MainId = "Main", ViewerId = "ImageViewer";

    private sealed class TrackedWindow
    {
        internal long? FirstVisibleAt;
        internal string? Id;
        internal long Due;
        internal bool Opening = true;
        internal bool Moving, MovedByUser;
        internal Size LastSize;
    }

    private readonly ChatHistory history = new();
    private readonly Dictionary<nint, TrackedWindow> windows = [];
    private int mainExtension;
    private readonly System.Windows.Forms.Timer settle = new();
    private long wakeAt;
    private readonly WinEventProc events;
    private nint main, windowHook, moveHook;
    private uint pid, thread;
    private bool identifying;

    internal ChatWindows()
    {
        events = OnEvent;
        settle.Tick += (_, _) => CheckPending();
    }

    internal bool Enabled
    {
        get => history.Enabled;
        set
        {
            history.SetEnabled(value);
            if (!value) return;
            // Recheck already-open chats when position recovery is turned back on.
            foreach (var window in windows.Values)
            {
                if (window.Id is null or MainId or ViewerId || window.Moving) continue;
                window.FirstVisibleAt = null;
                window.Opening = true;
                window.MovedByUser = false;
                Schedule(window, 0);
            }
        }
    }

    internal void Watch(nint knownMain, int extension)
    {
        // Size memory is independent of the optional corner-position correction.
        mainExtension = extension;
        if (main == knownMain && main != 0 &&
            GetWindowThreadProcessId(main, out uint current) == thread && current == pid) return;
        if (main != 0) Detach();
        if (knownMain == 0) return;

        thread = GetWindowThreadProcessId(knownMain, out pid);
        if (thread == 0) return;
        main = knownMain;
        windowHook = SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_NAMECHANGE, 0, events, pid, thread, 0);
        moveHook = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, 0, events, pid, thread, 0);
        EnumThreadWindows(thread, (hwnd, _) =>
        {
            if (IsWindowVisible(hwnd)) Track(hwnd);
            return true;
        }, 0);
    }

    private void OnEvent(nint hook, uint type, nint hwnd, int objectId, int childId, uint tid, uint time)
    {
        if (objectId != 0 || childId != 0 || hwnd == 0 || tid != thread) return;
        if (type == EVENT_OBJECT_SHOW)
        {
            Track(hwnd);
            return;
        }
        if (type is EVENT_OBJECT_HIDE or EVENT_OBJECT_DESTROY)
        {
            windows.Remove(hwnd);
            return;
        }
        if (!windows.TryGetValue(hwnd, out var window)) return;
        if (type == EVENT_SYSTEM_MOVESIZESTART)
        {
            window.Moving = true;
            window.Opening = false; // A deliberate drag wins, even during the initial Qt layout.
        }
        else if (type == EVENT_SYSTEM_MOVESIZEEND)
        {
            window.Moving = false;
            window.MovedByUser = true;
            window.Opening = false;
            Schedule(window, 0);
        }
        else if (!window.Moving && (type == EVENT_OBJECT_LOCATIONCHANGE ||
            (type == EVENT_OBJECT_NAMECHANGE && window.Id == null)))
        {
            Schedule(window, 100);
        }
    }

    private void Track(nint hwnd)
    {
        if (GetWindow(hwnd, GW_OWNER) != 0 ||
            (GetWindowLong(hwnd, GWL_STYLE) & WS_CHILD) != 0 ||
            !ClassName(hwnd).EndsWith("QWindowIcon", StringComparison.Ordinal)) return;

        if (!windows.TryGetValue(hwnd, out var window))
        {
            window = new TrackedWindow();
            windows.Add(hwnd, window);
        }
        Schedule(window, 60);
    }

    private async void Identify(nint hwnd, TrackedWindow window)
    {
        // Serialize requests to Qt's accessibility provider, off the tray thread.
        // A hide/show can reuse the same HWND while the request is outstanding.
        identifying = true;
        try
        {
            var (ready, id) = await Task.Run(() => WindowId(hwnd));
            if (windows.GetValueOrDefault(hwnd) != window) return;
            // If Qt hasn't published the window yet, wait for a show, title or layout event.
            if (!ready) return;
            if (id == null || (id == MainId) != (hwnd == main))
            {
                windows.Remove(hwnd);
                return;
            }
            window.Id = id;
            Observe(hwnd, window);
        }
        finally
        {
            identifying = false;
            if (windows.Count > 0) CheckPending();
        }
    }

    private static (bool Ready, string? Id) WindowId(nint hwnd)
    {
        try
        {
            // Before Qt publishes its QML root, UIA can expose just the generic native class.
            // Read only the root and never traverse the message list.
            var root = AutomationElement.FromHandle(hwnd).Current;
            string name = root.ClassName;
            if (name.Length == 0 || name.EndsWith("QWindowIcon", StringComparison.Ordinal)) return (false, null);
            int suffix = name.IndexOf("_QML", StringComparison.Ordinal);
            var type = name.AsSpan(0, suffix < 0 ? name.Length : suffix);
            if (type.SequenceEqual("MainWindow")) return (true, MainId);
            if (type.SequenceEqual("ChatMediaCollectionView")) return (true, ViewerId);
            if (!type.EndsWith("ChatWindow", StringComparison.Ordinal) &&
                !type.EndsWith("ChatRoomWindow", StringComparison.Ordinal)) return (true, null);
            string title = root.Name;
            if (string.IsNullOrWhiteSpace(title)) return (false, null);
            return (true, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(title))));
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or TimeoutException)
        {
            return (false, null);
        }
    }

    private void Schedule(TrackedWindow window, int delay)
    {
        window.Due = Environment.TickCount64 + delay;
        WakeAt(window.Due);
    }

    // One wake-up for the earliest pending window event, never an idle scan.
    private void WakeAt(long due)
    {
        if (settle.Enabled && wakeAt <= due) return;
        wakeAt = due;
        settle.Interval = (int)Math.Max(1, due - Environment.TickCount64);
        settle.Start();
    }

    private void CheckPending()
    {
        settle.Stop();
        long now = Environment.TickCount64;
        foreach (var (hwnd, window) in windows)
        {
            if (window.Due == 0 || (window.Id == null && identifying)) continue;
            if (window.Due > now)
            {
                WakeAt(window.Due);
                continue;
            }
            window.Due = 0;
            if (window.Id == null) Identify(hwnd, window);
            else Observe(hwnd, window);
        }
    }

    private void Observe(nint hwnd, TrackedWindow window)
    {
        if (window.Moving || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsZoomed(hwnd) ||
            GetWindowThreadProcessId(hwnd, out uint current) != thread || current != pid ||
            !GetBounds(hwnd, out var rect, out var client) || client.Width <= 0 || client.Height <= 0) return;

        string id = window.Id!;
        int dpi = (int)GetDpiForWindow(hwnd);
        if (dpi == 0) return;
        var frame = rect.Bounds;
        var screen = Screen.FromRectangle(frame);
        var work = screen.WorkingArea;
        long now = Environment.TickCount64;
        bool first = !window.FirstVisibleAt.HasValue;
        window.FirstVisibleAt ??= now;
        long age = now - window.FirstVisibleAt.Value;
        bool settling = window.Opening && age < SettleMs;
        if (settling) Schedule(window, (int)(SettleMs - age));

        // Persist the normal frame, never the extra height used to hide the banner.
        int extra = hwnd == main ? mainExtension : 0;
        var size = new Size(frame.Width, frame.Height - extra);
        if (size.Height <= 0) return;
        if (window.Opening && window.LastSize.IsEmpty && (first || !settling) &&
            history.FindSize(id, dpi) is Size saved)
        {
            // Apply once on show and once after Qt has finished its initial layout.
            if (saved != size)
            {
                var fitted = ChatPlacement.FitSize(frame, client.Bounds, saved, work, extra);
                if (fitted != frame && Place(hwnd, fitted) && GetWindowRect(hwnd, out rect))
                {
                    frame = rect.Bounds;
                    size = new Size(frame.Width, frame.Height - extra);
                }
            }
            if (!settling) window.LastSize = size;
        }
        if (!settling && size != window.LastSize && frame.IntersectsWith(work))
        {
            history.RememberSize(id, size, dpi);
            window.LastSize = size;
        }

        if (!Enabled || id is MainId or ViewerId) return;
        int border = dpi * 12 / 96;
        bool corner = ChatPlacement.AtCorner(frame.Location, screen.Bounds, work, border);
        if (corner && !window.MovedByUser)
        {
            if (!window.Opening || age > OpeningMs) return;
            var savedPosition = Fit(history.Find(id), frame.Size, border) ?? Fit(history.LastNormal, frame.Size, border);
            if (!savedPosition.HasValue && GetWindowRect(main, out var owner))
                savedPosition = ChatPlacement.NextToMain(owner.Bounds, frame.Size, Screen.FromHandle(main).WorkingArea);
            if (savedPosition is Point position && position != frame.Location) Move(hwnd, position);
            return;
        }

        if (!settling && frame.IntersectsWith(work)) history.Remember(id, frame.Location, corner);
        window.MovedByUser = false;
    }

    private static Point? Fit(Point? saved, Size size, int border)
    {
        if (saved is not Point point) return null;
        var screen = Screen.FromRectangle(new Rectangle(point, size));
        return ChatPlacement.Fit(point, size, screen.WorkingArea, border);
    }

    private void Detach()
    {
        if (windowHook != 0) UnhookWinEvent(windowHook);
        if (moveHook != 0) UnhookWinEvent(moveHook);
        windowHook = moveHook = main = 0;
        thread = 0;
        settle.Stop();
        windows.Clear();
    }

    public void Dispose()
    {
        Detach();
        settle.Dispose();
        GC.KeepAlive(events);
    }
}
