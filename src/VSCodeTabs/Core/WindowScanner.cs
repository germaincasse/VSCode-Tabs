using System.Diagnostics;
using VSCodeTabs.Native;

namespace VSCodeTabs.Core;

/// <summary>
/// Detection des fenetres principales d'editeur. Chromium cree beaucoup de fenetres
/// techniques, il faut filtrer serieusement pour ne garder que les vraies fenetres projet.
/// </summary>
public sealed class WindowScanner(AppSettings settings)
{
    private readonly Dictionary<uint, string> _processNameCache = new();
    private readonly uint _selfPid = (uint)Environment.ProcessId;

    public List<IntPtr> FindAll()
    {
        var found = new List<IntPtr>();
        Win32.EnumWindows((hwnd, _) =>
        {
            if (IsCandidate(hwnd)) found.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public bool IsCandidate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Win32.IsWindow(hwnd)) return false;
        if (!Win32.IsWindowVisible(hwnd)) return false;

        // Une fenetre principale n'a pas de proprietaire (les dialogues en ont un).
        if (Win32.GetWindow(hwnd, Win32.GW_OWNER) != IntPtr.Zero) return false;

        long style = Win32.GetStyle(hwnd, Win32.GWL_STYLE);
        if ((style & Win32.WS_CHILD) != 0) return false; // deja embarquee quelque part

        long exStyle = Win32.GetStyle(hwnd, Win32.GWL_EXSTYLE);
        if ((exStyle & Win32.WS_EX_TOOLWINDOW) != 0) return false;

        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0 || pid == _selfPid) return false;

        // Toutes les fenetres Electron/Chromium utilisent la classe Chrome_WidgetWin.
        string className = Win32.GetClassNameOf(hwnd);
        if (!settings.WindowClassPrefixes.Any(p => className.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            return false;

        if (Win32.GetWindowTextOf(hwnd).Length == 0) return false;

        // Les fenetres utilitaires invisibles de Chromium font 0x0 ou quelques pixels.
        if (!Win32.GetWindowRect(hwnd, out var rect)) return false;
        if (rect.Width < 200 || rect.Height < 150) return false;

        string processName = GetProcessName(pid);
        return settings.ProcessNames.Any(n => string.Equals(n, processName, StringComparison.OrdinalIgnoreCase));
    }

    public TrackedWindow? Describe(IntPtr hwnd)
    {
        if (!IsCandidate(hwnd)) return null;

        Win32.GetWindowThreadProcessId(hwnd, out uint pid);
        string title = Win32.GetWindowTextOf(hwnd);

        return new TrackedWindow
        {
            Handle = hwnd,
            ProcessId = pid,
            ProcessName = GetProcessName(pid),
            Title = title,
            Label = TrackedWindow.BuildLabel(title, settings.TitleSuffixes),
        };
    }

    public string GetProcessName(uint pid)
    {
        if (_processNameCache.TryGetValue(pid, out string? cached)) return cached;

        string name = string.Empty;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
        }
        catch
        {
            // Processus disparu ou acces refuse: on met en cache le vide pour ne pas reessayer en boucle.
        }

        _processNameCache[pid] = name;
        return name;
    }

    public void ForgetProcess(uint pid) => _processNameCache.Remove(pid);
}
