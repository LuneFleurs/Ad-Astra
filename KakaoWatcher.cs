using static AdAstra.Native;

namespace AdAstra;

internal sealed class KakaoWatcher : IDisposable
{
    private readonly WinEventProc onEvent;
    private nint hook, moveHook;
    private Rectangle dragOrigin;
    private bool dragging;
    private uint processId;
    private KakaoWindow? target;
    private bool unavailable;

    internal nint MainHandle { get; private set; }
    internal int MainExtension => target?.Extension ?? 0;

    internal KakaoWatcher(Action invalidate)
    {
        onEvent = (source, type, hwnd, objectId, childId, _, _) =>
        {
            if (source == moveHook && hwnd == MainHandle && target != null)
            {
                dragging = type == EVENT_SYSTEM_MOVESIZESTART;
                if (dragging)
                    dragOrigin = GetWindowRect(hwnd, out var frame) ? frame.Bounds : default;
                else if (!dragOrigin.IsEmpty)
                    invalidate(); // Include the final position committed on mouse-up.
                return;
            }
            if (source != hook || hwnd == 0 || objectId != 0 || childId != 0) return;
            if (processId == 0)
            {
                // Until the main window exists, only consider new or newly shown Qt windows.
                if (type == EVENT_OBJECT_DESTROY || (GetWindowLong(hwnd, GWL_STYLE) & WS_CHILD) != 0 ||
                    !ClassName(hwnd).EndsWith("QWindowIcon", StringComparison.Ordinal) ||
                    GetWindowThreadProcessId(hwnd, out uint pid) == 0 || !KakaoWindow.IsKakaoTalk(pid)) return;
            }
            else if (target != null)
            {
                if (!target.Owns(hwnd)) return;
                // Don't react to our own rollback after a failed resize.
                if (type != EVENT_OBJECT_DESTROY && (unavailable ||
                    type is not (EVENT_OBJECT_SHOW or EVENT_OBJECT_HIDE or EVENT_OBJECT_LOCATIONCHANGE))) return;
            }
            else if (type is not (EVENT_OBJECT_CREATE or EVENT_OBJECT_SHOW or EVENT_OBJECT_DESTROY or
                EVENT_OBJECT_LOCATIONCHANGE or EVENT_OBJECT_NAMECHANGE or EVENT_OBJECT_PARENTCHANGE)) return;

            invalidate();
        };
    }

    private void Listen(uint pid)
    {
        if (hook != 0 && pid == processId) return;
        // Out-of-context callbacks run on our UI thread, not inside KakaoTalk.
        nint previous = hook;
        hook = SetWinEventHook(EVENT_OBJECT_CREATE, pid == 0 ? EVENT_OBJECT_SHOW : EVENT_OBJECT_PARENTCHANGE,
            0, onEvent, pid, 0, WINEVENT_SKIPOWNPROCESS);
        if (moveHook != 0) UnhookWinEvent(moveHook);
        moveHook = pid == 0 ? 0 : SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND,
            0, onEvent, pid, 0, WINEVENT_SKIPOWNPROCESS);
        processId = pid;
        if (previous != 0) UnhookWinEvent(previous);
    }

    internal LayoutState Refresh()
    {
        if (target?.Exists != true)
        {
            target?.Dispose();
            target = null;
            dragOrigin = default;
            dragging = false;
            if (MainHandle == 0 || GetWindowThreadProcessId(MainHandle, out uint current) == 0 ||
                current != processId)
            {
                // Subscribe before looking so a simultaneous launch cannot slip through.
                Listen(0);
                MainHandle = FindWindowEx(0, 0, null, "카카오톡");
                if (MainHandle != 0 && GetWindowThreadProcessId(MainHandle, out uint pid) != 0 &&
                    KakaoWindow.IsKakaoTalk(pid))
                    Listen(pid);
                else
                    MainHandle = 0;
            }

            // The WebView may be created or reparented after the main window is shown.
            target = KakaoWindow.Find();
            if (target != null) MainHandle = target.MainHandle;
        }

        if (target != null) Listen(target.ProcessId);
        var state = target?.Update(dragOrigin) ?? LayoutState.Waiting;
        if (!dragging) dragOrigin = default;
        unavailable = state == LayoutState.Unavailable;
        return hook != 0 ? state : LayoutState.Unavailable;
    }

    public void Dispose()
    {
        if (hook != 0) UnhookWinEvent(hook);
        if (moveHook != 0) UnhookWinEvent(moveHook);
        target?.Dispose();
        GC.KeepAlive(onEvent);
    }
}
