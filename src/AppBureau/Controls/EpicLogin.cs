using AppBureau.Games;
using AppBureau.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AppBureau.Controls;

/// <summary>
/// Connexion Epic : la page de connexion d'Epic s'ouvre dans une fenêtre de l'app (le mot de passe est tapé chez Epic).
/// Une fois connecté, Epic affiche un petit JSON avec un code d'autorisation : on le lit et la fenêtre se ferme.
/// Utilisée par la page Jeux (Fortnite) et la page Paramètres.
/// </summary>
public static class EpicLogin
{
    /// <summary>Code d'autorisation Epic, ou null si la fenêtre est fermée avant la connexion.</summary>
    public static async Task<string?> ShowAsync(XamlRoot root)
    {
        var view = new WebView2 { Width = 500, Height = 640 };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = Loc.T("Connexion à Epic Games"),
            Content = view,
            CloseButtonText = Loc.T("Annuler"),
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 640.0;
        dialog.Resources["ContentDialogMaxHeight"] = 860.0;

        string? code = null;
        view.Loaded += async (_, _) =>
        {
            try
            {
                await view.EnsureCoreWebView2Async(await ShowcasePlayer.EnvironmentAsync());
                var core = view.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                // Connexion Google / Apple / Xbox… : la fenêtre surgissante s'ouvre au même endroit.
                core.NewWindowRequested += (_, a) =>
                {
                    a.Handled = true;
                    core.Navigate(a.Uri);
                };
                core.NavigationCompleted += async (_, _) =>
                {
                    if (code is not null || !core.Source.StartsWith("https://www.epicgames.com/id/api/redirect", StringComparison.OrdinalIgnoreCase))
                        return;
                    var json = await core.ExecuteScriptAsync("document.body.innerText");
                    var text = System.Text.Json.JsonSerializer.Deserialize<string>(json) ?? "";
                    code = EpicAccountService.CodeFromRedirect(text);
                    if (code is not null)
                        dialog.Hide();
                };
                // Déjà connecté dans ce WebView ? La redirection donne le code tout de suite ; sinon Epic montre la connexion.
                core.Navigate(EpicAccountService.LoginUrl);
            }
            catch (Exception ex)
            {
                dialog.Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap };
            }
        };

        await dialog.ShowAsync();
        view.Close();
        return code;
    }
}
