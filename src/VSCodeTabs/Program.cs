using VSCodeTabs.UI;

namespace VSCodeTabs;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, @"Local\VSCodeTabs.SingleInstance", out bool isFirstInstance);
        if (!isFirstInstance) return;

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

        var form = new MainForm();

        // Filet de securite: une fenetre enfant meurt avec son parent. Quoi qu'il arrive,
        // on rend les fenetres VSCode au bureau avant de disparaitre.
        void Rescue()
        {
            try { form.RestoreAllWindows(); }
            catch { /* dernier recours, on ne peut rien faire de plus */ }
        }

        AppDomain.CurrentDomain.UnhandledException += (_, _) => Rescue();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Rescue();

        Application.ThreadException += (_, e) =>
        {
            Rescue();
            MessageBox.Show(
                $"Erreur inattendue, les fenetres ont ete rendues au bureau.\r\n\r\n{e.Exception}",
                "VSCode Tabs", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Application.Exit();
        };

        Application.Run(form);
    }
}
