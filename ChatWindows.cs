using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Automation;
using static AdAstra.Native;

namespace AdAstra;

internal sealed class ChatWindows : IDisposable
{
    private const int OpeningMs = 1500;

    private sealed class Room
    {
        internal long? FirstVisibleAt;
        internal string? Id;
        internal long Due;
        internal bool Opening = true;
        internal bool Moving, MovedByUser;
    }

    private readonly ChatHistory history = new();
    private readonly Dictionary<nint, Room> rooms = [];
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
            if (!value) Detach();
        }
    }

    internal void Watch(nint knownMain)
    {
        if (!Enabled) return;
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
        if (objectId != 0 || childId != 0 || hwnd == 0 || hwnd == main || tid != thread) return;
        if (type == EVENT_OBJECT_SHOW)
        {
            Track(hwnd);
            return;
        }
        if (type is EVENT_OBJECT_HIDE or EVENT_OBJECT_DESTROY)
        {
            rooms.Remove(hwnd);
            return;
        }
        if (!rooms.TryGetValue(hwnd, out var room)) return;
        if (type == EVENT_SYSTEM_MOVESIZESTART)
        {
            room.Moving = true;
            room.Opening = false; // A deliberate drag wins, even during the initial Qt layout.
        }
        else if (type == EVENT_SYSTEM_MOVESIZEEND)
        {
            room.Moving = false;
            room.MovedByUser = true;
            room.Opening = false;
            Schedule(room, 0);
        }
        else if (!room.Moving && (type == EVENT_OBJECT_LOCATIONCHANGE ||
            (type == EVENT_OBJECT_NAMECHANGE && room.Id == null)))
        {
            Schedule(room, 100);
        }
    }

    private void Track(nint hwnd)
    {
        if (hwnd == main || GetWindow(hwnd, GW_OWNER) != 0 ||
            (GetWindowLong(hwnd, GWL_STYLE) & WS_CHILD) != 0 ||
            !ClassName(hwnd).EndsWith("QWindowIcon", StringComparison.Ordinal)) return;

        if (!rooms.TryGetValue(hwnd, out var room))
        {
            room = new Room();
            rooms.Add(hwnd, room);
        }
        Schedule(room, 60);
    }

    private async void Identify(nint hwnd, Room room)
    {
        // Serialize requests to Qt's accessibility provider, off the tray thread.
        // A hide/show can reuse the same HWND while the request is outstanding.
        identifying = true;
        try
        {
            var (ready, id) = await Task.Run(() => RoomId(hwnd));
            if (rooms.GetValueOrDefault(hwnd) != room) return;
            // If Qt hasn't published the room yet, wait for a show, title or layout event.
            if (!ready) return;
            if (id == null)
            {
                rooms.Remove(hwnd);
                return;
            }
            room.Id = id;
            Observe(hwnd, room);
        }
        finally
        {
            identifying = false;
            if (rooms.Count > 0) CheckPending();
        }
    }

    private static (bool Ready, string? Id) RoomId(nint hwnd)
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

    private void Schedule(Room room, int delay)
    {
        room.Due = Environment.TickCount64 + delay;
        WakeAt(room.Due);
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
        foreach (var (hwnd, room) in rooms)
        {
            if (room.Due == 0 || (room.Id == null && identifying)) continue;
            if (room.Due > now)
            {
                WakeAt(room.Due);
                continue;
            }
            room.Due = 0;
            if (room.Id == null) Identify(hwnd, room);
            else Observe(hwnd, room);
        }
    }

    private void Observe(nint hwnd, Room room)
    {
        if (room.Moving || !IsWindowVisible(hwnd) || IsIconic(hwnd) || IsZoomed(hwnd) ||
            GetWindowThreadProcessId(hwnd, out uint current) != thread || current != pid ||
            !GetWindowRect(hwnd, out var rect) || rect.Width <= 0 || rect.Height <= 0) return;

        var frame = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        var screen = Screen.FromRectangle(frame);
        int border = (int)GetDpiForWindow(hwnd) * 12 / 96;
        bool corner = ChatPlacement.AtCorner(frame.Location, screen.Bounds, screen.WorkingArea, border);
        // Already-open chats may wait for other UIA queries or be minimized at login.
        // Start the correction window only once we have a usable position.
        long now = Environment.TickCount64;
        room.FirstVisibleAt ??= now;
        long age = now - room.FirstVisibleAt.Value;
        if (corner && !room.MovedByUser)
        {
            if (!room.Opening || age > OpeningMs) return;
            var saved = Fit(history.Find(room.Id!), frame.Size, border) ?? Fit(history.LastNormal, frame.Size, border);
            if (!saved.HasValue && GetWindowRect(main, out var owner))
                saved = ChatPlacement.NextToMain(Rectangle.FromLTRB(owner.Left, owner.Top, owner.Right, owner.Bottom),
                    frame.Size, Screen.FromHandle(main).WorkingArea);
            if (saved is Point position && position != frame.Location) Move(hwnd, position);
            return;
        }

        // Don't overwrite a good position with a transient startup rectangle.
        if (room.Opening && age < 400)
        {
            Schedule(room, (int)(400 - age));
            return;
        }
        if (frame.IntersectsWith(screen.WorkingArea)) history.Remember(room.Id!, frame.Location, corner);
        room.MovedByUser = false;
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
        rooms.Clear();
    }

    public void Dispose()
    {
        Detach();
        settle.Dispose();
        GC.KeepAlive(events);
    }
}
