using System.Runtime.InteropServices;
using AppBureau.Shell;
using Microsoft.UI.Xaml;

namespace AppBureau;

public partial class App : Application
{
    private Window? _window;
    private Mutex? _singleInstance;

    public App()
    {
        // Apparence choisie par l'utilisateur (sombre / claire) : fixée avant toute fenêtre,
        // pour que menus, info-bulles et dialogues la suivent aussi. Le changement à chaud
        // passe ensuite par RequestedTheme de la racine de la fenêtre (MainWindow).
        RequestedTheme = AppTheme.StartupTheme;
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Mode assistant : désabonnement Workshop dans un processus à part, sans fenêtre.
        var cli = Environment.GetCommandLineArgs();
        if (cli.Contains(Wallpaper.SteamUgc.HelperFlag))
        {
            Wallpaper.SteamUgc.RunHelper(cli);
            Exit();
            return;
        }
        // Mode assistant : comptage des FPS en administrateur (ETW), sans fenêtre.
        if (cli.Contains(Optimization.FpsOverlay.HelperFlag))
        {
            try
            {
                Optimization.FpsOverlay.RunHelper(cli);
            }
            catch (Exception) { } // Pas de fenêtre pour l'afficher : le compteur reste simplement vide.
            Exit();
            return;
        }

        // Une seule instance : relancer l'app ramène la fenêtre existante (souvent cachée dans la zone de notification).
        _singleInstance = new Mutex(true, "AppBureau.SingleInstance", out var isFirst);
        if (!isFirst)
        {
            var existing = FindWindow(TrayIcon.WindowClass, null);
            if (existing != IntPtr.Zero)
            {
                AllowSetForegroundWindow(-1);
                PostMessage(existing, TrayIcon.ShowRequestMessage, IntPtr.Zero, IntPtr.Zero);
            }
            Exit();
            return;
        }

        // Couleurs du thème choisi, avant la fenêtre (les ressources de l'app ne sont pas prêtes dans le constructeur).
        AppPalettes.Apply();

        var page = Array.IndexOf(cli, "--page") is var i and >= 0 && i + 1 < cli.Length ? cli[i + 1] : null;
        _window = new MainWindow(page);
        _window.Activate();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string className, string? windowName);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
}
