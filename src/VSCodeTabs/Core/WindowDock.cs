using VSCodeTabs.Native;

namespace VSCodeTabs.Core;

public enum DockMode
{
    /// <summary>
    /// La fenetre reste top-level mais devient une fenetre "possedee" par l'hote:
    /// elle flotte toujours au-dessus de lui, sans bouton dans la barre des taches.
    ///
    /// C'est le mode par defaut car Chromium (donc Electron, donc VSCode) construit ses
    /// fenetres sans cadre en gardant WS_CAPTION et WS_THICKFRAME puis en annulant le cadre
    /// dans WM_NCCALCSIZE. Lui retirer ces styles ou en faire une fenetre enfant casse son
    /// modele de cadre et sa composition DirectComposition: les menus et overlays finissent
    /// derriere le contenu.
    /// </summary>
    Owned,

    /// <summary>
    /// La fenetre devient un vrai enfant du conteneur (SetParent). Suivi parfait au pixel
    /// pendant les deplacements et clipping automatique, mais casse le rendu des menus
    /// des applications Chromium. Conserve pour les applications Win32 classiques.
    /// </summary>
    Child,
}

/// <summary>
/// Coeur de l'application: prend une fenetre top-level d'un autre processus, l'amarre a
/// notre conteneur, et sait faire le chemin inverse a l'identique.
/// </summary>
public static class WindowDock
{
    // Styles retires uniquement en mode Child, ou la fenetre ne peut plus avoir de cadre.
    private const long ChildFrameStyles =
        Win32.WS_POPUP | Win32.WS_CAPTION | Win32.WS_THICKFRAME | Win32.WS_BORDER |
        Win32.WS_DLGFRAME | Win32.WS_MINIMIZEBOX | Win32.WS_MAXIMIZEBOX | Win32.WS_SYSMENU;

    private const long ChildFrameExStyles =
        Win32.WS_EX_APPWINDOW | Win32.WS_EX_WINDOWEDGE | Win32.WS_EX_CLIENTEDGE |
        Win32.WS_EX_DLGMODALFRAME | Win32.WS_EX_STATICEDGE;

    /// <summary>
    /// Amarre la fenetre a l'hote. Sauvegarde tout ce qu'il faut pour la rendre intacte.
    /// </summary>
    public static bool Attach(TrackedWindow window, IntPtr host, DockMode mode)
    {
        if (window.IsDocked || !window.IsAlive) return false;

        var placement = Win32.WINDOWPLACEMENT.Create();
        Win32.GetWindowPlacement(window.Handle, ref placement);

        window.OriginalPlacement = placement;
        window.OriginalParent = Win32.GetParent(window.Handle);
        window.OriginalOwner = Win32.GetStyle(window.Handle, Win32.GWLP_HWNDPARENT);
        window.OriginalStyle = Win32.GetStyle(window.Handle, Win32.GWL_STYLE);
        window.OriginalExStyle = Win32.GetStyle(window.Handle, Win32.GWL_EXSTYLE);
        window.Container = host;
        window.Mode = mode;

        // Une fenetre maximisee ou reduite s'amarre tres mal: on la remet a plat d'abord.
        if (Win32.IsZoomed(window.Handle) || Win32.IsIconic(window.Handle))
            Win32.ShowWindow(window.Handle, Win32.SW_RESTORE);

        Win32.ShowWindow(window.Handle, Win32.SW_HIDE);

        bool ok = mode == DockMode.Child
            ? AttachAsChild(window, host)
            : AttachAsOwned(window, host);

        if (!ok)
        {
            Restore(window);
            Win32.ShowWindow(window.Handle, Win32.SW_SHOW);
            return false;
        }

        window.IsDocked = true;
        return true;
    }

    private static bool AttachAsOwned(TrackedWindow window, IntPtr host)
    {
        // On ne touche a aucun style de cadre: Chromium en a besoin. Seul WS_EX_APPWINDOW
        // saute, pour que la fenetre disparaisse de la barre des taches et d'Alt+Tab.
        long exStyle = window.OriginalExStyle & ~Win32.WS_EX_APPWINDOW;
        Win32.SetStyle(window.Handle, Win32.GWL_EXSTYLE, exStyle);

        // Le proprietaire force la fenetre a rester au-dessus de l'hote et a le suivre
        // dans les reductions, sans en faire un enfant.
        Win32.SetStyle(window.Handle, Win32.GWLP_HWNDPARENT, host.ToInt64());

        Win32.SetWindowPos(window.Handle, IntPtr.Zero, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER |
            Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);

        return Win32.GetStyle(window.Handle, Win32.GWLP_HWNDPARENT) == host.ToInt64();
    }

    private static bool AttachAsChild(TrackedWindow window, IntPtr host)
    {
        long style = window.OriginalStyle;
        style &= ~ChildFrameStyles; // WS_POPUP et WS_CHILD sont mutuellement exclusifs
        style |= Win32.WS_CHILD | Win32.WS_CLIPSIBLINGS | Win32.WS_CLIPCHILDREN;
        Win32.SetStyle(window.Handle, Win32.GWL_STYLE, style);

        long exStyle = window.OriginalExStyle & ~ChildFrameExStyles;
        Win32.SetStyle(window.Handle, Win32.GWL_EXSTYLE, exStyle);

        Win32.SetParent(window.Handle, host);

        if (Win32.GetParent(window.Handle) != host) return false;

        // FRAMECHANGED force le recalcul de la zone non cliente apres le changement de styles.
        Win32.SetWindowPos(window.Handle, IntPtr.Zero, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER |
            Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);

        return true;
    }

    /// <summary>Rend la fenetre au bureau, avec ses styles et sa position d'avant capture.</summary>
    public static void Detach(TrackedWindow window)
    {
        if (!window.IsDocked) return;
        window.IsDocked = false;

        if (!window.IsAlive) return;

        Win32.ShowWindow(window.Handle, Win32.SW_HIDE);
        Restore(window);

        var placement = window.OriginalPlacement;
        if (placement.length > 0)
        {
            // On ne restaure jamais un etat reduit, ce serait une fenetre perdue pour l'utilisateur.
            if (placement.showCmd == 2 /* SW_SHOWMINIMIZED */) placement.showCmd = Win32.SW_SHOWNORMAL;
            Win32.SetWindowPlacement(window.Handle, ref placement);
        }
        else
        {
            Win32.ShowWindow(window.Handle, Win32.SW_SHOWNORMAL);
        }
    }

    private static void Restore(TrackedWindow window)
    {
        if (window.Mode == DockMode.Child) Win32.SetParent(window.Handle, window.OriginalParent);
        else Win32.SetStyle(window.Handle, Win32.GWLP_HWNDPARENT, window.OriginalOwner);

        Win32.SetStyle(window.Handle, Win32.GWL_STYLE, window.OriginalStyle);
        Win32.SetStyle(window.Handle, Win32.GWL_EXSTYLE, window.OriginalExStyle);

        Win32.SetWindowPos(window.Handle, IntPtr.Zero, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER |
            Win32.SWP_NOACTIVATE | Win32.SWP_FRAMECHANGED);
    }

    /// <summary>Position voulue, exprimee en coordonnees ecran.</summary>
    public static void SetBounds(TrackedWindow window, Rectangle screenBounds)
    {
        if (!window.IsDocked || !window.IsAlive) return;

        var target = ToLocal(window, screenBounds);
        Win32.SetWindowPos(window.Handle, IntPtr.Zero,
            target.X, target.Y, target.Width, target.Height,
            Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_NOOWNERZORDER);
    }

    public static void Show(TrackedWindow window, Rectangle screenBounds)
    {
        if (!window.IsDocked || !window.IsAlive) return;

        var target = ToLocal(window, screenBounds);
        Win32.SetWindowPos(window.Handle, IntPtr.Zero,
            target.X, target.Y, target.Width, target.Height,
            Win32.SWP_NOZORDER | Win32.SWP_NOACTIVATE | Win32.SWP_SHOWWINDOW);
    }

    public static void Hide(TrackedWindow window)
    {
        if (!window.IsDocked || !window.IsAlive) return;

        Win32.SetWindowPos(window.Handle, IntPtr.Zero, 0, 0, 0, 0,
            Win32.SWP_NOMOVE | Win32.SWP_NOSIZE | Win32.SWP_NOZORDER |
            Win32.SWP_NOACTIVATE | Win32.SWP_HIDEWINDOW);
    }

    /// <summary>Vrai si la fenetre a derive de la position voulue (deplacement par l'utilisateur).</summary>
    public static bool NeedsReposition(TrackedWindow window, Rectangle screenBounds, int tolerance = 2)
    {
        if (!window.IsDocked || !window.IsAlive) return false;
        if (!Win32.IsWindowVisible(window.Handle)) return false;
        if (!Win32.GetWindowRect(window.Handle, out var rect)) return false;

        var actual = rect.ToRectangle();
        return Math.Abs(actual.X - screenBounds.X) > tolerance
               || Math.Abs(actual.Y - screenBounds.Y) > tolerance
               || Math.Abs(actual.Width - screenBounds.Width) > tolerance
               || Math.Abs(actual.Height - screenBounds.Height) > tolerance;
    }

    /// <summary>Une fenetre enfant se positionne dans le repere du conteneur, pas de l'ecran.</summary>
    private static Rectangle ToLocal(TrackedWindow window, Rectangle screenBounds)
    {
        if (window.Mode != DockMode.Child) return screenBounds;

        var origin = new Win32.POINT { X = screenBounds.X, Y = screenBounds.Y };
        Win32.ScreenToClient(window.Container, ref origin);
        return new Rectangle(origin.X, origin.Y, screenBounds.Width, screenBounds.Height);
    }

    /// <summary>
    /// Donne le focus clavier a une fenetre appartenant a un autre processus.
    /// Sans AttachThreadInput, SetFocus est ignore entre threads distincts.
    /// </summary>
    public static void FocusChild(IntPtr child)
    {
        if (child == IntPtr.Zero || !Win32.IsWindow(child)) return;

        uint targetThread = Win32.GetWindowThreadProcessId(child, out _);
        uint currentThread = Win32.GetCurrentThreadId();

        if (targetThread == currentThread)
        {
            Win32.SetFocus(child);
            return;
        }

        if (Win32.AttachThreadInput(currentThread, targetThread, true))
        {
            Win32.SetFocus(child);
            Win32.AttachThreadInput(currentThread, targetThread, false);
        }
        else
        {
            Win32.SetFocus(child);
        }
    }

    /// <summary>Demande la fermeture de la fenetre (VSCode peut afficher sa confirmation).</summary>
    public static void RequestClose(TrackedWindow window)
    {
        if (!window.IsAlive) return;
        Win32.PostMessageW(window.Handle, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }
}
