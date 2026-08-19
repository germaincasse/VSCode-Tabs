namespace VSCodeTabs.Native;

/// <summary>
/// Ecoute les evenements systeme de fenetres (creation, destruction, changement de titre)
/// pour capturer les nouvelles instances sans polling agressif.
/// </summary>
internal sealed class WinEventHook : IDisposable
{
    private readonly List<IntPtr> _hooks = new();
    private readonly Win32.WinEventProc _proc; // garde une reference forte, sinon le GC tue le callback

    public event Action<uint, IntPtr>? WindowEvent;

    public WinEventHook()
    {
        _proc = OnWinEvent;

        Hook(Win32.EVENT_OBJECT_CREATE, Win32.EVENT_OBJECT_DESTROY);
        Hook(Win32.EVENT_OBJECT_SHOW, Win32.EVENT_OBJECT_SHOW);
        Hook(Win32.EVENT_OBJECT_NAMECHANGE, Win32.EVENT_OBJECT_NAMECHANGE);
        Hook(Win32.EVENT_SYSTEM_FOREGROUND, Win32.EVENT_SYSTEM_FOREGROUND);
    }

    private void Hook(uint min, uint max)
    {
        IntPtr h = Win32.SetWinEventHook(min, max, IntPtr.Zero, _proc, 0, 0,
            Win32.WINEVENT_OUTOFCONTEXT | Win32.WINEVENT_SKIPOWNPROCESS);
        if (h != IntPtr.Zero) _hooks.Add(h);
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd,
        int idObject, int idChild, uint thread, uint time)
    {
        // On ne veut que les evenements de fenetres, pas ceux des sous-elements accessibilite.
        if (idObject != Win32.OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        WindowEvent?.Invoke(eventType, hwnd);
    }

    public void Dispose()
    {
        foreach (var h in _hooks) Win32.UnhookWinEvent(h);
        _hooks.Clear();
    }
}
